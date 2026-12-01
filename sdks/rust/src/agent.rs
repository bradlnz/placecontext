use std::collections::{BTreeMap, BTreeSet};

use serde::Serialize;
use uuid::Uuid;

use crate::{Error, Result, manifest::validate_key};

pub(crate) const MANIFEST_VERSION: u8 = 7;
pub(crate) const MAX_AGENTS: usize = 32;

#[derive(Clone, Copy, Default, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum WorkflowAccess {
	#[default]
	None,
	Read,
	Run,
	Manage,
}

#[derive(Clone, Copy, Default, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum ReadAccess {
	#[default]
	None,
	Read,
}

#[derive(Clone, Copy, Default, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum SourceAccess {
	#[default]
	None,
	Read,
	Manage,
}

#[derive(Clone, Copy, Eq, Ord, PartialEq, PartialOrd, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum SourceCapability {
	Metadata,
	Search,
	Connect,
	Pipeline,
}

/// A project agent definition, distinct from an agent step in a workflow.
/// A parent relationship never grants tools or data access.
#[derive(Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct AgentProfile {
	pub key: String,
	pub name: String,
	pub instructions: String,
	#[serde(skip)]
	pub parent: Option<String>,
	#[serde(skip)]
	pub children: Vec<String>,
	#[serde(skip_serializing_if = "Option::is_none")]
	pub model_connection_id: Option<Uuid>,
	#[serde(skip_serializing_if = "Option::is_none")]
	pub model: Option<String>,
	pub workflow_access: WorkflowAccess,
	pub table_access: ReadAccess,
	pub source_access: SourceAccess,
	pub artifact_access: ReadAccess,
	pub workflow_keys: Vec<String>,
	pub mcp_connection_ids: Vec<Uuid>,
	pub source_capabilities: Vec<SourceCapability>,
}

impl AgentProfile {
	pub fn new(key: impl Into<String>) -> Self {
		let key = key.into();
		Self {
			name: key.clone(),
			key,
			instructions: String::new(),
			parent: None,
			children: Vec::new(),
			model_connection_id: None,
			model: None,
			workflow_access: WorkflowAccess::None,
			table_access: ReadAccess::None,
			source_access: SourceAccess::None,
			artifact_access: ReadAccess::None,
			workflow_keys: Vec::new(),
			mcp_connection_ids: Vec::new(),
			source_capabilities: Vec::new(),
		}
	}

	pub(crate) fn validate(&self) -> Result<()> {
		validate_key(&self.key)?;
		let name = self.name.trim();
		if name.is_empty()
			|| name.encode_utf16().count() > 60
			|| self.instructions.encode_utf16().count() > 8000
		{
			return Err(Error::Invalid("Agent profiles require a name up to 60 characters and instructions up to 8,000 characters".into()));
		}
		match (self.model_connection_id, self.model.as_deref()) {
			(None, None) => {}
			(Some(id), Some(model))
				if !id.is_nil()
					&& !model.trim().is_empty()
					&& model.encode_utf16().count() <= 200 => {}
			_ => return Err(Error::Invalid(
				"Specify both a model connection and a model of up to 200 characters, or neither"
					.into(),
			)),
		}
		if self.workflow_keys.len() > 200
			|| !unique(&self.workflow_keys)
			|| (!self.workflow_keys.is_empty()
				&& matches!(self.workflow_access, WorkflowAccess::None))
		{
			return Err(Error::Invalid("Agent profiles require explicit workflow access for up to 200 distinct workflow keys".into()));
		}
		if self.mcp_connection_ids.len() > 32
			|| !unique(&self.mcp_connection_ids)
			|| self.mcp_connection_ids.iter().any(Uuid::is_nil)
			|| !unique(&self.source_capabilities)
		{
			return Err(Error::Invalid("Agent profiles require up to 32 distinct nonempty MCP connection IDs and distinct source capabilities".into()));
		}
		Ok(())
	}
}

fn unique<T: Ord>(items: &[T]) -> bool {
	items.iter().collect::<BTreeSet<_>>().len() == items.len()
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct AgentDefinition<'a> {
	#[serde(flatten)]
	profile: &'a AgentProfile,
	#[serde(skip_serializing_if = "Option::is_none")]
	parent_key: Option<&'a str>,
}

pub(crate) fn definitions(
	profiles: &BTreeMap<String, AgentProfile>,
	known_workflow: impl Fn(&str) -> bool,
) -> Result<Vec<AgentDefinition<'_>>> {
	let mut parents = BTreeMap::new();
	let mut names = BTreeSet::new();
	let mut link = |child, parent| {
		if !profiles.contains_key(child) || !profiles.contains_key(parent) {
			return Err(Error::Invalid(
				"Agent relationships must reference profiles declared in this package".into(),
			));
		}
		if parents
			.insert(child, parent)
			.is_some_and(|existing| existing != parent)
		{
			return Err(Error::Invalid(format!(
				"Conflicting parents for agent '{child}'"
			)));
		}
		Ok(())
	};
	for (key, profile) in profiles {
		if !names.insert(profile.name.trim().to_lowercase()) {
			return Err(Error::Invalid("Agent profiles require unique names".into()));
		}
		if profile.workflow_keys.iter().any(|key| !known_workflow(key)) {
			return Err(Error::Invalid(format!(
				"Agent '{key}' references a workflow not declared in this package"
			)));
		}
		if let Some(parent) = profile.parent.as_deref() {
			link(key.as_str(), parent)?;
		}
		for child in &profile.children {
			link(child.as_str(), key.as_str())?;
		}
	}
	for &key in parents.keys() {
		let mut visited = BTreeSet::from([key]);
		let mut ancestor = key;
		while let Some(&parent) = parents.get(ancestor) {
			if !visited.insert(parent) {
				return Err(Error::Invalid(
					"Agent parent relationships cannot contain cycles".into(),
				));
			}
			ancestor = parent;
		}
	}
	Ok(profiles
		.values()
		.map(|profile| AgentDefinition {
			profile,
			parent_key: parents.get(profile.key.as_str()).copied(),
		})
		.collect())
}
