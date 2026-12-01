use std::collections::BTreeSet;

use serde::Serialize;
use serde_json::{Map, Value};

use crate::{Error, Queue, Result, agent::AgentDefinition};

pub const END: &str = "$end";

#[derive(Clone, Copy, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum InputType {
	Text,
	Integer,
	Number,
	Checkbox,
	Json,
}

#[derive(Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Parameter {
	pub name: String,
	pub required: bool,
	#[serde(rename = "type")]
	pub input_type: InputType,
}

impl Parameter {
	pub fn new(name: impl Into<String>, input_type: InputType, required: bool) -> Self {
		Self {
			name: name.into(),
			required,
			input_type,
		}
	}
}

#[derive(Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Job {
	pub key: String,
	pub name: String,
	pub parameters: Vec<Parameter>,
	pub defaults: Map<String, Value>,
	#[serde(skip_serializing_if = "Option::is_none")]
	pub description: Option<String>,
}

impl Job {
	pub fn new(key: impl Into<String>) -> Self {
		let key = key.into();
		Self {
			name: key.clone(),
			key,
			parameters: Vec::new(),
			defaults: Map::new(),
			description: None,
		}
	}

	pub(crate) fn validate(&self) -> Result<()> {
		validate_key(&self.key)?;
		validate_name(&self.name)?;
		let names: BTreeSet<_> = self.parameters.iter().map(|p| &p.name).collect();
		if self.parameters.len() > 64
			|| names.len() != self.parameters.len()
			|| names.iter().any(|name| name.trim().is_empty())
		{
			return Err(Error::Invalid(
				"Jobs require at most 64 unique, non-empty parameters".into(),
			));
		}
		Ok(())
	}
}

#[derive(Clone, Copy, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum ResponseType {
	Text,
	YesNo,
}

#[derive(Clone, Copy, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum AgentProvider {
	Automatic,
	External,
	Jev,
}

#[derive(Clone, Serialize)]
#[serde(
	tag = "type",
	rename_all = "camelCase",
	rename_all_fields = "camelCase"
)]
enum Action {
	Job {
		job: String,
	},
	HumanInput {
		instructions: String,
		response_field: String,
		response_type: ResponseType,
	},
	AgentInput {
		instructions: String,
		response_field: String,
		agent_provider: AgentProvider,
		#[serde(skip_serializing_if = "Option::is_none")]
		agent_key: Option<String>,
	},
}

#[derive(Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Step {
	key: String,
	next_step: String,
	#[serde(skip_serializing_if = "Option::is_none")]
	else_step: Option<String>,
	#[serde(skip_serializing_if = "Option::is_none")]
	when: Option<String>,
	#[serde(skip_serializing_if = "Option::is_none")]
	delay_seconds: Option<u32>,
	#[serde(flatten)]
	action: Action,
}

impl Step {
	fn new(key: impl Into<String>, action: Action) -> Self {
		Self {
			key: key.into(),
			next_step: END.into(),
			else_step: None,
			when: None,
			delay_seconds: None,
			action,
		}
	}

	pub fn job(key: impl Into<String>, job: impl Into<String>) -> Self {
		Self::new(key, Action::Job { job: job.into() })
	}

	pub fn human(
		key: impl Into<String>,
		instructions: impl Into<String>,
		response_field: impl Into<String>,
		response_type: ResponseType,
	) -> Self {
		Self::new(
			key,
			Action::HumanInput {
				instructions: instructions.into(),
				response_field: response_field.into(),
				response_type,
			},
		)
	}

	/// Configure an agent review run by PlaceContext, not by this worker.
	pub fn agent(
		key: impl Into<String>,
		instructions: impl Into<String>,
		response_field: impl Into<String>,
		provider: AgentProvider,
	) -> Self {
		Self::new(
			key,
			Action::AgentInput {
				instructions: instructions.into(),
				response_field: response_field.into(),
				agent_provider: provider,
				agent_key: None,
			},
		)
	}

	/// Use an automatic agent profile declared in this package for an agent review.
	pub fn agent_profile(
		key: impl Into<String>,
		instructions: impl Into<String>,
		response_field: impl Into<String>,
		agent_key: impl Into<String>,
	) -> Self {
		Self::new(
			key,
			Action::AgentInput {
				instructions: instructions.into(),
				response_field: response_field.into(),
				agent_provider: AgentProvider::Automatic,
				agent_key: Some(agent_key.into()),
			},
		)
	}

	pub fn then(mut self, target: impl Into<String>) -> Self {
		self.next_step = target.into();
		self
	}

	pub fn when(mut self, condition: impl Into<String>, otherwise: impl Into<String>) -> Self {
		self.when = Some(condition.into());
		self.else_step = Some(otherwise.into());
		self
	}

	/// Persist a server-side wait before this step (requires manifest v3).
	pub fn delay_seconds(mut self, seconds: u32) -> Self {
		self.delay_seconds = Some(seconds);
		self
	}
}

#[derive(Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Workflow {
	pub key: String,
	pub name: String,
	pub steps: Vec<Step>,
	#[serde(skip_serializing_if = "Option::is_none")]
	pub description: Option<String>,
}

impl Workflow {
	/// Steps must appear in forward execution order. Each route is explicit.
	pub fn new(key: impl Into<String>, steps: Vec<Step>) -> Self {
		let key = key.into();
		Self {
			name: key.clone(),
			key,
			steps,
			description: None,
		}
	}

	pub(crate) fn has_delay(&self) -> bool {
		self.steps.iter().any(|step| step.delay_seconds.is_some())
	}

	pub(crate) fn agent_keys(&self) -> impl Iterator<Item = &str> {
		self.steps.iter().filter_map(|step| match &step.action {
			Action::AgentInput { agent_key, .. } => agent_key.as_deref(),
			_ => None,
		})
	}

	pub(crate) fn validate(&self, known_job: impl Fn(&str) -> bool) -> Result<()> {
		validate_key(&self.key)?;
		validate_name(&self.name)?;
		let Some(first) = self.steps.first() else {
			return Err(Error::Invalid("Workflows require at least one step".into()));
		};
		if self.steps.len() > 200 {
			return Err(Error::Invalid("Workflows support at most 200 steps".into()));
		}
		let mut keys = BTreeSet::new();
		let mut reachable = BTreeSet::from([first.key.as_str()]);
		for (index, step) in self.steps.iter().enumerate() {
			validate_key(&step.key)?;
			if !keys.insert(&step.key) || !reachable.contains(step.key.as_str()) {
				return Err(Error::Invalid(format!(
					"Duplicate or unreachable step '{}'",
					step.key
				)));
			}
			if let Action::Job { job } = &step.action
				&& !known_job(job)
			{
				return Err(Error::Invalid(format!("Unknown job '{job}'")));
			}
			if step.delay_seconds.is_some_and(|seconds| {
				seconds == 0 || seconds > i32::MAX as u32 || step.when.is_some()
			}) || step
				.when
				.as_ref()
				.is_some_and(|condition| condition.trim().is_empty())
			{
				return Err(Error::Invalid(
					"A step requires a nonempty condition or a positive delay; not both".into(),
				));
			}
			for destination in std::iter::once(&step.next_step).chain(step.else_step.iter()) {
				if destination != END {
					if !self.steps[index + 1..]
						.iter()
						.any(|later| &later.key == destination)
					{
						return Err(Error::Invalid(format!(
							"Route '{destination}' must target a later step or {END}"
						)));
					}
					reachable.insert(destination.as_str());
				}
			}
		}
		Ok(())
	}
}

pub(crate) fn validate_key(key: &str) -> Result<()> {
	let mut chars = key.bytes();
	if key.len() > 120
		|| !chars
			.next()
			.is_some_and(|first| first.is_ascii_alphabetic())
		|| !chars.all(|ch| ch.is_ascii_alphanumeric() || b"_.-".contains(&ch))
	{
		return Err(Error::Invalid("Keys must start with an ASCII letter and contain up to 120 letters, digits, dots, underscores or hyphens".into()));
	}
	Ok(())
}

fn validate_name(name: &str) -> Result<()> {
	if name.trim().is_empty() || name.encode_utf16().count() > 200 {
		return Err(Error::Invalid(
			"Names must contain between 1 and 200 characters".into(),
		));
	}
	Ok(())
}

#[derive(Serialize)]
pub(crate) struct Manifest<'a> {
	pub version: u8,
	pub package: &'a str,
	pub jobs: Vec<&'a Job>,
	pub workflows: Vec<&'a Workflow>,
	#[serde(skip_serializing_if = "Vec::is_empty")]
	pub agents: Vec<AgentDefinition<'a>>,
	#[serde(skip_serializing_if = "Vec::is_empty")]
	pub queues: Vec<&'a Queue>,
}
