#![doc = include_str!("../README.md")]
#![forbid(unsafe_code)]

use std::{collections::BTreeMap, future::Future, pin::Pin};

mod agent;
mod manifest;
mod worker;

pub use agent::{AgentProfile, ReadAccess, SourceAccess, SourceCapability, WorkflowAccess};
pub use manifest::{AgentProvider, END, InputType, Job, Parameter, ResponseType, Step, Workflow};
pub use worker::{Client, WorkOutcome};

pub type Result<T> = std::result::Result<T, Error>;
pub type JobResult = std::result::Result<serde_json::Value, String>;
type Handler =
	Box<dyn Fn(serde_json::Value) -> Pin<Box<dyn Future<Output = JobResult> + Send>> + Send + Sync>;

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

pub struct App {
	package: String,
	jobs: BTreeMap<String, (Job, Handler)>,
	workflows: BTreeMap<String, Workflow>,
	agents: BTreeMap<String, AgentProfile>,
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
		})
	}

	pub fn register_job<F, Fut>(&mut self, job: Job, handler: F) -> Result<()>
	where
		F: Fn(serde_json::Value) -> Fut + Send + Sync + 'static,
		Fut: Future<Output = JobResult> + Send + 'static,
	{
		job.validate()?;
		if self.jobs.len() >= 200 || self.jobs.contains_key(&job.key) {
			return Err(Error::Invalid(format!(
				"Too many jobs or duplicate job '{}'",
				job.key
			)));
		}
		self.jobs.insert(
			job.key.clone(),
			(job, Box::new(move |input| Box::pin(handler(input)))),
		);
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

	pub fn manifest(&self) -> Result<serde_json::Value> {
		let agents = agent::definitions(&self.agents, |key| self.workflows.contains_key(key))?;
		for key in self.workflows.values().flat_map(Workflow::agent_keys) {
			if !self.agents.contains_key(key) {
				return Err(Error::Invalid(format!("Unknown agent profile '{key}'")));
			}
		}
		let version = if !agents.is_empty() {
			agent::MANIFEST_VERSION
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
		})?)
	}

	/// Invoke locally using the same defaults as a connected invocation.
	pub async fn invoke(&self, key: &str, input: serde_json::Value) -> JobResult {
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
		handler(serde_json::Value::Object(merged)).await
	}
}
