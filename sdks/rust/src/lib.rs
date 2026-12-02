#![doc = include_str!("../README.md")]
#![forbid(unsafe_code)]

use std::{collections::BTreeMap, future::Future, pin::Pin};

use serde::de::DeserializeOwned;

mod agent;
mod manifest;
mod queue;
mod worker;

pub use agent::{AgentProfile, ReadAccess, SourceAccess, SourceCapability, WorkflowAccess};
pub use manifest::{
	AgentProvider, AgentTaskMcp, AgentTaskOptions, AgentTaskProfile, END, InputType, Job,
	Parameter, ResponseType, Step, Workflow,
};
pub use queue::Queue;
pub use worker::{Client, SdkDataQueryResult, SdkInvocationContext, WorkOutcome};

pub type Result<T> = std::result::Result<T, Error>;
pub type JobResult = std::result::Result<serde_json::Value, String>;
type JobFuture<'a> = Pin<Box<dyn Future<Output = JobResult> + Send + 'a>>;
type LocalHandler = dyn Fn(serde_json::Value) -> JobFuture<'static> + Send + Sync;
type ConnectedHandler =
	dyn for<'a> Fn(serde_json::Value, SdkInvocationContext<'a>) -> JobFuture<'a> + Send + Sync;

enum Handler {
	Local(Box<LocalHandler>),
	Connected(Box<ConnectedHandler>),
}

#[derive(Debug, thiserror::Error)]
pub enum Error {
	#[error("{0}")]
	Invalid(String),
	#[error("PlaceContext returned HTTP {0}")]
	Http(reqwest::StatusCode),
	#[error("PlaceContext request failed: {0}")]
	Transport(reqwest::Error),
	#[error("Could not serialize the PlaceContext manifest: {0}")]
	Manifest(#[from] serde_json::Error),
}

/// Typed data passed to a job after applying its defaults and required-input checks.
pub struct PlaceContextEvent<T> {
	pub data: T,
}

impl<T: DeserializeOwned> PlaceContextEvent<T> {
	fn from_input(input: serde_json::Value) -> std::result::Result<Self, String> {
		let data = serde_json::from_value(input)
			.map_err(|_| "Job input could not be decoded as the event data type")?;
		Ok(Self { data })
	}
}

pub struct App {
	package: String,
	jobs: BTreeMap<String, (Job, Handler)>,
	workflows: BTreeMap<String, Workflow>,
	agents: BTreeMap<String, AgentProfile>,
	queues: BTreeMap<String, Queue>,
}

impl App {
	pub fn new(package: impl Into<String>) -> Result<Self> {
		let package = package.into();
		manifest::validate_key(&package)?;
		Ok(Self {
			package,
			jobs: BTreeMap::new(),
			workflows: BTreeMap::new(),
			agents: BTreeMap::new(),
			queues: BTreeMap::new(),
		})
	}

	pub fn register_job<F, Fut>(&mut self, job: Job, handler: F) -> Result<()>
	where
		F: Fn(serde_json::Value) -> Fut + Send + Sync + 'static,
		Fut: Future<Output = JobResult> + Send + 'static,
	{
		self.add_job(
			job,
			Handler::Local(Box::new(move |input| Box::pin(handler(input)))),
		)
	}

	/// Register a job that receives the effective invocation data as a typed event.
	pub fn register_event_job<T, F, Fut>(&mut self, job: Job, handler: F) -> Result<()>
	where
		T: DeserializeOwned,
		F: Fn(PlaceContextEvent<T>) -> Fut + Send + Sync + 'static,
		Fut: Future<Output = JobResult> + Send + 'static,
	{
		self.register_job(job, move |input| {
			let future = PlaceContextEvent::from_input(input).map(&handler);
			async move { future?.await }
		})
	}

	/// Register a job that requires an active worker invocation (local invocation is unavailable).
	pub fn register_job_with_context<F>(&mut self, job: Job, handler: F) -> Result<()>
	where
		F: for<'a> Fn(serde_json::Value, SdkInvocationContext<'a>) -> JobFuture<'a>
			+ Send
			+ Sync
			+ 'static,
	{
		self.add_job(job, Handler::Connected(Box::new(handler)))
	}

	/// Register a typed event job with access to the active worker invocation.
	pub fn register_event_job_with_context<T, F>(&mut self, job: Job, handler: F) -> Result<()>
	where
		T: DeserializeOwned,
		F: for<'a> Fn(PlaceContextEvent<T>, SdkInvocationContext<'a>) -> JobFuture<'a>
			+ Send
			+ Sync
			+ 'static,
	{
		self.register_job_with_context(job, move |input, context| {
			match PlaceContextEvent::from_input(input) {
				Ok(event) => handler(event, context),
				Err(error) => Box::pin(async move { Err(error) }),
			}
		})
	}

	fn add_job(&mut self, job: Job, handler: Handler) -> Result<()> {
		job.validate()?;
		if self.jobs.len() >= 200 || self.jobs.contains_key(&job.key) {
			return Err(Error::Invalid(format!(
				"Too many jobs or duplicate job '{}'",
				job.key
			)));
		}
		self.jobs.insert(job.key.clone(), (job, handler));
		Ok(())
	}

	pub fn register_workflow(&mut self, workflow: Workflow) -> Result<()> {
		workflow.validate(|job| self.jobs.contains_key(job))?;
		if self.workflows.len() >= 100 || self.workflows.contains_key(&workflow.key) {
			return Err(Error::Invalid(format!(
				"Too many workflows or duplicate workflow '{}'",
				workflow.key
			)));
		}
		self.workflows.insert(workflow.key.clone(), workflow);
		Ok(())
	}

	/// Register a project agent. Parent, child and workflow keys can be registered in any order.
	pub fn register_agent_profile(&mut self, profile: AgentProfile) -> Result<()> {
		profile.validate()?;
		if self.agents.len() >= agent::MAX_AGENTS || self.agents.contains_key(&profile.key) {
			return Err(Error::Invalid(format!(
				"Too many agents or duplicate agent '{}'",
				profile.key
			)));
		}
		self.agents.insert(profile.key.clone(), profile);
		Ok(())
	}

	/// Register a queue for a workflow in this package. Workflow references are checked at sync.
	pub fn register_queue(&mut self, mut queue: Queue) -> Result<()> {
		queue.validate()?;
		let name = queue.name.to_lowercase();
		if self.queues.len() >= queue::MAX_QUEUES
			|| self.queues.contains_key(&queue.key)
			|| self
				.queues
				.values()
				.any(|registered| registered.name.to_lowercase() == name)
		{
			return Err(Error::Invalid(format!(
				"Too many queues or duplicate queue key or name '{}'",
				queue.key
			)));
		}
		self.queues.insert(queue.key.clone(), queue);
		Ok(())
	}

	pub fn manifest(&self) -> Result<serde_json::Value> {
		let agents = agent::definitions(&self.agents, |key| self.workflows.contains_key(key))?;
		for key in self.workflows.values().flat_map(Workflow::agent_keys) {
			if !self.agents.contains_key(key) {
				return Err(Error::Invalid(format!("Unknown agent profile '{key}'")));
			}
		}
		for (key, connection_id) in self
			.workflows
			.values()
			.flat_map(Workflow::agent_mcp_restrictions)
		{
			if !self
				.agents
				.get(key)
				.is_some_and(|agent| agent.mcp_connection_ids.contains(&connection_id))
			{
				return Err(Error::Invalid(format!(
					"The restricted MCP connection must be assigned to agent '{key}'"
				)));
			}
		}

		for queue in self.queues.values() {
			if !self.workflows.contains_key(&queue.workflow) {
				return Err(Error::Invalid(format!(
					"Queue '{}' must target a workflow declared in this package",
					queue.key
				)));
			}
		}
		let mut has_nested = false;
		for (key, workflow) in &self.workflows {
			for child in workflow.child_workflows() {
				if child == key || !self.workflows.contains_key(child) {
					return Err(Error::Invalid(
						"A sub-workflow must target a different workflow declared in the same package"
							.into(),
					));
				}
				has_nested = true;
			}
		}
		let version = if has_nested {
			8
		} else if !agents.is_empty() {
			agent::MANIFEST_VERSION
		} else if self.workflows.values().any(Workflow::has_mcp_restriction) {
			6
		} else if !self.queues.is_empty() {
			queue::MANIFEST_VERSION
		} else if self.workflows.values().any(Workflow::has_response_timeout) {
			4
		} else if self.workflows.values().any(Workflow::has_delay) {
			3
		} else if self.workflows.is_empty() {
			1
		} else {
			2
		};
		Ok(serde_json::to_value(manifest::Manifest {
			version,
			package: &self.package,
			jobs: self.jobs.values().map(|(job, _)| job).collect(),
			workflows: self.workflows.values().collect(),
			agents,
			queues: self.queues.values().collect(),
		})?)
	}

	/// Invoke locally using the same defaults as a connected invocation.
	pub async fn invoke(&self, key: &str, input: serde_json::Value) -> JobResult {
		self.invoke_with_context(key, input, None).await
	}

	async fn invoke_with_context(
		&self,
		key: &str,
		input: serde_json::Value,
		context: Option<SdkInvocationContext<'_>>,
	) -> JobResult {
		let input = input.as_object().ok_or("Job input must be a JSON object")?;
		let (job, handler) = self
			.jobs
			.get(key)
			.ok_or_else(|| format!("Unknown job '{key}'"))?;
		let mut merged = job.defaults.clone();
		merged.extend(input.clone());
		for parameter in &job.parameters {
			if parameter.required && !merged.contains_key(&parameter.name) {
				return Err(format!("Missing required input '{}'", parameter.name));
			}
		}
		let input = serde_json::Value::Object(merged);
		match (handler, context) {
			(Handler::Local(handler), _) => handler(input).await,
			(Handler::Connected(handler), Some(context)) => handler(input, context).await,
			(Handler::Connected(_), None) => {
				Err("This job requires a connected SDK invocation".into())
			}
		}
	}
}
