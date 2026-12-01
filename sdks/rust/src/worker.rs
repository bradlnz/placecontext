use std::{
	net::{IpAddr, Ipv4Addr, Ipv6Addr, SocketAddr},
	time::Duration,
};

use reqwest::{StatusCode, Url, redirect::Policy};
use serde::{Deserialize, Serialize, de::DeserializeOwned};
use serde_json::{Map, Value, json};
use uuid::Uuid;

use crate::{App, Error, Result};

const POLL_INTERVAL: Duration = Duration::from_secs(1);
const HEARTBEAT_INTERVAL: Duration = Duration::from_secs(2);
const REQUEST_TIMEOUT: Duration = Duration::from_secs(15);

pub struct Client {
	project_url: Url,
	api_key: String,
	http: reqwest::Client,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum WorkOutcome {
	Idle,
	Completed,
	Failed,
	/// The server revoked the lease, or its deadline elapsed.
	LeaseLost,
}

#[derive(Deserialize)]
struct ClaimResponse {
	work: Option<Invocation>,
}

#[derive(Deserialize)]
struct Invocation {
	#[serde(flatten)]
	lease: Lease,
	function: String,
	input: Value,
}

#[derive(Deserialize, Serialize)]
struct Lease {
	id: Uuid,
	lease: Uuid,
}

/// Data returned by an approved, read-only project query.
#[derive(Debug, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct SdkDataQueryResult {
	pub columns: Vec<String>,
	pub rows: Vec<Vec<Option<String>>>,
	pub truncated: bool,
}

/// Read capability borrowed by a handler for the duration of one connected invocation.
pub struct SdkInvocationContext<'invocation> {
	client: &'invocation Client,
	lease: &'invocation Lease,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct SavedQueryRequest<'a> {
	#[serde(flatten)]
	lease: &'a Lease,
	query_name: &'a str,
	parameters: Option<&'a Map<String, Value>>,
}

impl SdkInvocationContext<'_> {
	/// Read a server-approved saved query in this invocation's project.
	/// The client never accepts SQL, database credentials, or a project override.
	pub async fn query_data(
		&self,
		name: &str,
		parameters: Option<&Map<String, Value>>,
	) -> Result<SdkDataQueryResult> {
		if name.trim().is_empty() || name.encode_utf16().count() > 200 {
			return Err(Error::Invalid(
				"A saved query name of up to 200 characters is required".into(),
			));
		}
		if self.lease.id.is_nil() || self.lease.lease.is_nil() {
			return Err(Error::Invalid(
				"This query requires an active SDK invocation".into(),
			));
		}
		if parameters.is_some_and(|values| {
			values.len() > 32
				|| values
					.values()
					.any(|value| value.is_array() || value.is_object())
		}) {
			return Err(Error::Invalid(
				"Use at most 32 scalar saved query parameters".into(),
			));
		}
		self.client
			.post(
				"sdk/data/query",
				&SavedQueryRequest {
					lease: self.lease,
					query_name: name,
					parameters,
				},
			)
			.await
			.map_err(|error| match error {
				Error::Http(_) => error,
				_ => {
					Error::Invalid("The saved query was unavailable for this SDK invocation".into())
				}
			})
	}
}

impl Client {
	/// Create a client for a project URL. Plain HTTP is limited to loopback.
	pub fn new(endpoint: &str, project_id: Uuid, api_key: impl Into<String>) -> Result<Self> {
		let mut project_url = Url::parse(endpoint)
			.map_err(|_| Error::Invalid("Invalid PlaceContext endpoint".into()))?;
		let api_key = api_key.into();
		let host = project_url
			.host_str()
			.ok_or_else(|| Error::Invalid("A PlaceContext hostname is required".into()))?;
		if !matches!(project_url.scheme(), "http" | "https")
			|| !project_url.username().is_empty()
			|| project_url.password().is_some()
			|| project_url.query().is_some()
			|| project_url.fragment().is_some()
			|| project_id.is_nil()
			|| api_key.trim().is_empty()
		{
			return Err(Error::Invalid(
				"Configure an HTTP(S) endpoint, project ID and API key".into(),
			));
		}
		let mut http = reqwest::Client::builder()
			.redirect(Policy::none())
			.timeout(REQUEST_TIMEOUT);
		if project_url.scheme() == "http" {
			let literal = host
				.strip_prefix('[')
				.and_then(|host| host.strip_suffix(']'))
				.unwrap_or(host);
			if host == "localhost" {
				http = http.resolve_to_addrs(
					"localhost",
					&[
						SocketAddr::from((Ipv4Addr::LOCALHOST, 0)),
						SocketAddr::from((Ipv6Addr::LOCALHOST, 0)),
					],
				);
			} else if !literal.parse::<IpAddr>().is_ok_and(|ip| ip.is_loopback()) {
				return Err(Error::Invalid(
					"HTTPS is required except for localhost or a loopback IP address".into(),
				));
			}
			http = http.no_proxy();
		}
		project_url
			.path_segments_mut()
			.map_err(|_| Error::Invalid("Invalid PlaceContext base URL".into()))?
			.pop_if_empty()
			.extend(["api", "v1", "projects", &project_id.to_string(), ""]);
		let http = http.build().map_err(Error::Transport)?;
		Ok(Self {
			project_url,
			api_key,
			http,
		})
	}

	/// Sync definitions without overwriting conflicts unless explicitly requested.
	pub async fn sync(&self, app: &App, overwrite: bool) -> Result<Value> {
		let path = if overwrite {
			"code/sync?overwrite=true"
		} else {
			"code/sync"
		};
		self.post(path, &app.manifest()?).await
	}

	/// Start a published workflow or job and return its opaque run reference.
	pub async fn invoke_path(&self, app: &App, path: &str, inputs: Value) -> Result<Value> {
		self.post(
			"code/invoke",
			&json!({"package": app.package, "path": path, "input": inputs}),
		)
		.await
	}

	pub async fn get_run(&self, run: &Value) -> Result<Value> {
		self.post("code/status", run).await
	}

	pub async fn cancel(&self, run: &Value) -> Result<Value> {
		self.post("code/cancel", run).await
	}

	/// Sync definitions, then connect a single sequential worker until it is stopped.
	///
	/// Current servers authenticate both operations with their management API key.
	/// This convenience method does not provision or scope credentials.
	pub async fn serve(&self, app: &App) -> Result<()> {
		self.sync(app, false).await?;
		loop {
			if self.work_once(app).await? == WorkOutcome::Idle {
				tokio::time::sleep(POLL_INTERVAL).await;
			}
		}
	}

	/// Claim at most one invocation. Sync definitions before starting workers.
	pub async fn work_once(&self, app: &App) -> Result<WorkOutcome> {
		let claim: ClaimResponse = self
			.post("sdk/claim", &json!({"package": app.package}))
			.await?;
		let Some(work) = claim.work else {
			return Ok(WorkOutcome::Idle);
		};
		let lease = work.lease;
		let context = SdkInvocationContext {
			client: self,
			lease: &lease,
		};
		let result = tokio::select! {
			biased;
			result = self.heartbeat(&lease) => return match result {
				Err(Error::Http(StatusCode::CONFLICT)) => Ok(WorkOutcome::LeaseLost),
				failure => failure,
			},
			result = app.invoke_with_context(&work.function, work.input, Some(context)) => result,
		};
		let (completion, outcome) = match result {
			Ok(output) => (
				json!({"id": lease.id, "lease": lease.lease, "output": output}),
				WorkOutcome::Completed,
			),
			Err(error) => (
				json!({"id": lease.id, "lease": lease.lease, "error": error.chars().take(2000).collect::<String>()}),
				WorkOutcome::Failed,
			),
		};
		match self.post::<Value>("sdk/complete", &completion).await {
			Ok(_) => Ok(outcome),
			Err(Error::Http(StatusCode::CONFLICT)) => Ok(WorkOutcome::LeaseLost),
			Err(error) => Err(error),
		}
	}

	async fn heartbeat(&self, lease: &Lease) -> Result<WorkOutcome> {
		loop {
			tokio::time::sleep(HEARTBEAT_INTERVAL).await;
			self.post::<Value>("sdk/heartbeat", lease).await?;
		}
	}

	async fn post<T: DeserializeOwned>(&self, path: &str, value: &impl Serialize) -> Result<T> {
		let url = self
			.project_url
			.join(path)
			.map_err(|_| Error::Invalid("Invalid operation URL".into()))?;
		let response = self
			.http
			.post(url)
			.bearer_auth(&self.api_key)
			.json(value)
			.send()
			.await
			.map_err(|err| Error::Transport(err.without_url()))?;
		if !response.status().is_success() {
			return Err(Error::Http(response.status()));
		}
		response
			.json()
			.await
			.map_err(|err| Error::Transport(err.without_url()))
	}
}
