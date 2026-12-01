use serde::Serialize;

use crate::{Error, Result, manifest::validate_key};

pub(crate) const MANIFEST_VERSION: u8 = 5;
pub(crate) const MAX_QUEUES: usize = 100;

/// A server-managed queue targeting one workflow key in this SDK package.
#[derive(Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Queue {
	pub key: String,
	pub workflow: String,
	pub name: String,
	pub enabled: bool,
	pub message_ttl_seconds: u32,
	pub receipt_retention_days: u32,
	pub max_attempts: u32,
	pub retry_delay_seconds: u32,
	pub delivery_delay_seconds: u32,
}

impl Queue {
	/// Start with the server defaults and leave the queue disabled.
	pub fn new(key: impl Into<String>, workflow: impl Into<String>) -> Self {
		let key = key.into();
		Self {
			name: key.clone(),
			key,
			workflow: workflow.into(),
			enabled: false,
			message_ttl_seconds: 86_400,
			receipt_retention_days: 30,
			max_attempts: 3,
			retry_delay_seconds: 3,
			delivery_delay_seconds: 0,
		}
	}

	pub(crate) fn validate(&mut self) -> Result<()> {
		validate_key(&self.key)?;
		validate_key(&self.workflow)?;
		let name = self.name.trim();
		if name.is_empty() || name.encode_utf16().count() > 120 {
			return Err(Error::Invalid(
				"Queue name must contain 1–120 characters".into(),
			));
		}
		for (value, minimum, maximum, setting) in [
			(self.message_ttl_seconds, 1, 604_800, "Message TTL seconds"),
			(
				self.receipt_retention_days,
				1,
				365,
				"Receipt retention days",
			),
			(self.max_attempts, 1, 10, "Maximum attempts"),
			(self.retry_delay_seconds, 1, 86_400, "Retry delay seconds"),
			(
				self.delivery_delay_seconds,
				0,
				604_800,
				"Delivery delay seconds",
			),
		] {
			if !(minimum..=maximum).contains(&value) {
				return Err(Error::Invalid(format!(
					"{setting} must be between {minimum} and {maximum}"
				)));
			}
		}
		self.name = name.into();
		Ok(())
	}
}
