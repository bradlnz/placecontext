use std::{future::pending, time::Duration};

use placecontext_sdk::{
	AgentProfile, AgentProvider, AgentTaskMcp, AgentTaskOptions, AgentTaskProfile, App, Client,
	END, InputType, Job, Parameter, Queue, ReadAccess, SourceAccess, SourceCapability, Step,
	WorkOutcome, Workflow, WorkflowAccess,
};
use serde_json::{Value, json};
use tokio::{
	io::{AsyncReadExt, AsyncWriteExt},
	net::{TcpListener, TcpStream},
};

const PROJECT: &str = "11111111-1111-4111-8111-111111111111";
const ID: &str = "22222222-2222-4222-8222-222222222222";
const LEASE: &str = "33333333-3333-4333-8333-333333333333";

#[tokio::test]
async fn manifests_match_named_routing_and_delay_contracts() {
	let mut app = App::new("orders-rust").unwrap();
	assert_eq!(app.manifest().unwrap()["version"], 1);
	let mut job = Job::new("prepare");
	job.parameters
		.push(Parameter::new("quantity", InputType::Integer, true));
	job.defaults.insert("quantity".into(), json!(2));
	app.register_job(job, |input| async { Ok(input) }).unwrap();
	let whole_flow = vec![
		Step::job("prepare", "prepare")
			.when("eq:approved:true", "review")
			.then("finish"),
		Step::agent("review", "Check order", "review", AgentProvider::Jev).then("finish"),
		Step::job("finish", "prepare"),
	];
	app.register_workflow(Workflow::new("order", whole_flow))
		.unwrap();

	let manifest = app.manifest().unwrap();
	let steps = &manifest["workflows"][0]["steps"];
	assert_eq!(
		manifest,
		json!({
			"version": 2, "package": "orders-rust",
			"jobs": [{
				"key": "prepare", "name": "prepare",
				"parameters": [{"name": "quantity", "type": "integer", "required": true}],
				"defaults": {"quantity": 2}
			}],
			"workflows": [{
				"key": "order", "name": "order",
				"steps": [
					{"type": "job", "job": "prepare", "key": "prepare", "when": "eq:approved:true", "nextStep": "finish", "elseStep": "review"},
					{"type": "agentInput", "agentProvider": "jev", "instructions": "Check order", "responseField": "review", "key": "review", "nextStep": "finish"},
					{"type": "job", "job": "prepare", "key": "finish", "nextStep": "$end"}
				]
			}]
		})
	);
	assert_eq!(steps[2]["nextStep"], END);
	assert_eq!(
		app.invoke("prepare", json!({})).await.unwrap(),
		json!({"quantity": 2})
	);
	assert_eq!(
		app.invoke("prepare", json!({"quantity": 7})).await.unwrap(),
		json!({"quantity": 7})
	);

	app.register_workflow(Workflow::new(
		"delayed",
		vec![Step::job("prepare", "prepare").delay_seconds(15)],
	))
	.unwrap();
	let delayed = app.manifest().unwrap();
	assert_eq!(delayed["version"], 3);
	assert_eq!(delayed["workflows"][0]["steps"][0]["delaySeconds"], 15);
}

#[test]
fn rejects_invalid_routes_and_delay() {
	let mut app = App::new("orders").unwrap();
	app.register_job(Job::new("prepare"), |_| async { Ok(json!(null)) })
		.unwrap();
	for steps in [
		vec![Step::job("prepare", "missing")],
		vec![Step::job("prepare", "prepare").then("prepare")],
		vec![Step::job("prepare", "prepare").then("unknown")],
		vec![
			Step::job("prepare", "prepare"),
			Step::job("unused", "prepare"),
		],
		vec![Step::job("prepare", "prepare").delay_seconds(0)],
		vec![
			Step::job("prepare", "prepare")
				.when("true", END)
				.delay_seconds(1),
		],
	] {
		assert!(
			app.register_workflow(Workflow::new("order", steps))
				.is_err()
		);
	}
}

#[tokio::test]
async fn sync_sends_version_seven_agent_definitions_and_workflow_references() {
	let (server, client) = fixture().await;
	let mut app = App::new("agent-catalog").unwrap();
	let mut lead = AgentProfile::new("lead");
	lead.name = "Lead reviewer".into();
	lead.instructions = "Review the report".into();
	lead.children.push("analyst".into());
	lead.model_connection_id = Some(PROJECT.parse().unwrap());
	lead.model = Some("review-model".into());
	lead.workflow_access = WorkflowAccess::Run;
	lead.workflow_keys.push("review".into());
	lead.mcp_connection_ids.push(ID.parse().unwrap());
	lead.source_access = SourceAccess::Read;
	lead.source_capabilities.push(SourceCapability::Search);
	lead.table_access = ReadAccess::Read;
	lead.artifact_access = ReadAccess::Read;
	app.register_agent_profile(lead).unwrap();
	let mut analyst = AgentProfile::new("analyst");
	analyst.parent = Some("lead".into());
	app.register_agent_profile(analyst).unwrap();
	app.register_workflow(Workflow::new(
		"review",
		vec![Step::agent_profile("review", "Review findings", "result", "lead").delay_seconds(10)],
	))
	.unwrap();
	let server = tokio::spawn(async move {
		let body = respond(&server, "code/sync", 200, json!({})).await;
		assert_eq!(
			body,
			json!({
				"version": 7, "package": "agent-catalog", "jobs": [],
				"agents": [
					{
						"key": "analyst", "name": "analyst", "instructions": "", "parentKey": "lead",
						"workflowAccess": "none", "tableAccess": "none", "sourceAccess": "none",
						"artifactAccess": "none", "workflowKeys": [], "mcpConnectionIds": [], "sourceCapabilities": [],
					},
					{
						"key": "lead", "name": "Lead reviewer", "instructions": "Review the report",
						"modelConnectionId": PROJECT, "model": "review-model", "workflowAccess": "run",
						"tableAccess": "read", "sourceAccess": "read", "artifactAccess": "read",
						"workflowKeys": ["review"], "mcpConnectionIds": [ID], "sourceCapabilities": ["search"],
					},
				],
				"workflows": [{
					"key": "review", "name": "review", "steps": [{
						"type": "agentInput", "agentProvider": "automatic", "instructions": "Review findings",
						"responseField": "result", "agentKey": "lead", "key": "review", "nextStep": "$end", "delaySeconds": 10,
					}],
				}],
			})
		);
	});
	client.sync(&app, false).await.unwrap();
	server.await.unwrap();
}

#[test]
fn rejects_invalid_agent_relationships_and_workflow_references() {
	fn profile(key: &str, parent: Option<&str>, children: &[&str]) -> AgentProfile {
		let mut profile = AgentProfile::new(key);
		profile.parent = parent.map(String::from);
		profile.children = children.iter().copied().map(String::from).collect();
		profile
	}
	for (profiles, expected) in [
		(vec![profile("lead", Some("lead"), &[])], "cycles"),
		(
			vec![
				profile("lead", Some("analyst"), &[]),
				profile("analyst", Some("lead"), &[]),
			],
			"cycles",
		),
		(vec![profile("lead", None, &["missing"])], "declared"),
		(
			vec![
				profile("lead", None, &["analyst"]),
				profile("analyst", Some("other"), &[]),
				profile("other", None, &[]),
			],
			"Conflicting",
		),
		(
			vec![AgentProfile::new("lead"), AgentProfile::new("Lead")],
			"unique names",
		),
	] {
		let mut app = App::new("catalog").unwrap();
		for profile in profiles {
			app.register_agent_profile(profile).unwrap();
		}
		assert!(app.manifest().unwrap_err().to_string().contains(expected));
	}

	let mut app = App::new("catalog").unwrap();
	app.register_workflow(Workflow::new(
		"review",
		vec![Step::agent_profile(
			"review",
			"Review findings",
			"result",
			"lead",
		)],
	))
	.unwrap();
	assert!(
		app.manifest()
			.unwrap_err()
			.to_string()
			.contains("Unknown agent profile")
	);
	let mut lead = AgentProfile::new("lead");
	lead.workflow_keys.push("missing".into());
	assert!(app.register_agent_profile(lead.clone()).is_err());
	lead.workflow_access = WorkflowAccess::Read;
	app.register_agent_profile(lead).unwrap();
	assert!(
		app.manifest()
			.unwrap_err()
			.to_string()
			.contains("references a workflow")
	);
	assert!(
		app.register_agent_profile(AgentProfile::new("lead"))
			.is_err()
	);
	let mut invalid_model = AgentProfile::new("analyst");
	invalid_model.model = Some("review-model".into());
	assert!(app.register_agent_profile(invalid_model).is_err());
}

#[tokio::test]
async fn worker_sends_real_http_contract_and_renews_lease() {
	let (server, client) = fixture().await;
	let server = tokio::spawn(async move {
		let body = respond(&server, "code/sync", 200, json!({"jobs": 1})).await;
		assert_eq!(body["package"], "orders");
		assert_eq!(body["jobs"][0]["key"], "prepare");

		let body = respond(&server, "sdk/claim", 200, claim()).await;
		assert_eq!(body, json!({"package": "orders"}));

		let body = respond(&server, "sdk/heartbeat", 200, json!({"accepted": true})).await;
		assert_eq!(body, json!({"id": ID, "lease": LEASE}));

		let body = respond(&server, "sdk/complete", 200, json!({"accepted": true})).await;
		assert_eq!(
			body,
			json!({"id": ID, "lease": LEASE, "output": {"quantity": 2}})
		);

		let body = respond(&server, "sdk/claim", 200, json!({"work": null})).await;
		assert_eq!(body, json!({"package": "orders"}));
	});
	let mut app = App::new("orders").unwrap();
	app.register_job(Job::new("prepare"), |input| async {
		tokio::time::sleep(Duration::from_millis(2_250)).await;
		Ok(input)
	})
	.unwrap();
	client.sync(&app, false).await.unwrap();
	assert_eq!(
		client.work_once(&app).await.unwrap(),
		WorkOutcome::Completed
	);
	assert_eq!(client.work_once(&app).await.unwrap(), WorkOutcome::Idle);
	server.await.unwrap();
}

#[tokio::test]
async fn rejected_heartbeat_cancels_the_future_without_completing() {
	let (server, client) = fixture().await;
	let server = tokio::spawn(async move {
		respond(&server, "sdk/claim", 200, claim()).await;
		respond(&server, "sdk/heartbeat", 409, json!({"error": "lost"})).await;
		assert!(
			tokio::time::timeout(Duration::from_millis(400), server.accept())
				.await
				.is_err()
		);
	});
	let mut app = App::new("orders").unwrap();
	app.register_job(Job::new("prepare"), |_| pending())
		.unwrap();
	assert_eq!(
		client.work_once(&app).await.unwrap(),
		WorkOutcome::LeaseLost
	);
	server.await.unwrap();
}

#[tokio::test]
async fn handler_failure_is_completed_as_error() {
	let (server, client) = fixture().await;
	let server = tokio::spawn(async move {
		respond(&server, "sdk/claim", 200, claim()).await;
		let body = respond(&server, "sdk/complete", 200, json!({"accepted": true})).await;
		assert_eq!(
			body,
			json!({"id": ID, "lease": LEASE, "error": "invalid input"})
		);
	});
	let mut app = App::new("orders").unwrap();
	app.register_job(Job::new("prepare"), |_| async {
		Err("invalid input".into())
	})
	.unwrap();
	assert_eq!(client.work_once(&app).await.unwrap(), WorkOutcome::Failed);
	server.await.unwrap();
}

#[tokio::test]
async fn connected_job_reads_a_saved_query_using_the_claimed_lease() {
	let (server, client) = fixture().await;
	let mut app = App::new("orders").unwrap();
	let mut job = Job::new("prepare");
	job.defaults.insert("active".into(), json!(true));
	app.register_job_with_context(job, |input, data| {
		Box::pin(async move {
			let parameters = json!({
				"quantity": input["quantity"],
				"active": input["active"],
				"address": "Example",
				"optional": null,
			});
			let result = data
				.query_data("site-address", parameters.as_object())
				.await
				.map_err(|error| error.to_string())?;
			Ok(json!(result))
		})
	})
	.unwrap();

	assert_eq!(app.manifest().unwrap()["version"], 1);
	assert_eq!(app.manifest().unwrap()["jobs"][0]["parameters"], json!([]));
	assert_eq!(
		app.invoke("prepare", json!({})).await.unwrap_err(),
		"This job requires a connected SDK invocation"
	);

	let fixture = tokio::spawn(async move {
		assert_eq!(
			respond(&server, "sdk/claim", 200, claim()).await,
			json!({"package": "orders"})
		);
		let result =
			json!({"columns": ["site", "zone"], "rows": [["Example", null]], "truncated": true});
		assert_eq!(
			respond(&server, "sdk/data/query", 200, result.clone()).await,
			json!({
				"id": ID, "lease": LEASE, "queryName": "site-address",
				"parameters": {"quantity": 2, "active": true, "address": "Example", "optional": null},
			})
		);
		assert_eq!(
			respond(&server, "sdk/complete", 200, json!({})).await,
			json!({"id": ID, "lease": LEASE, "output": result})
		);
	});
	assert_eq!(
		client.work_once(&app).await.unwrap(),
		WorkOutcome::Completed
	);
	fixture.await.unwrap();
}

#[tokio::test]
async fn query_failure_does_not_expose_the_response_body() {
	for (status, expected) in [
		(403, "PlaceContext returned HTTP 403 Forbidden"),
		(
			200,
			"The saved query was unavailable for this SDK invocation",
		),
	] {
		let (server, client) = fixture().await;
		let mut app = App::new("orders").unwrap();
		app.register_job_with_context(Job::new("prepare"), |_, data| {
			Box::pin(async move {
				data.query_data("site-address", None)
					.await
					.map_err(|error| error.to_string())?;
				Ok(json!(null))
			})
		})
		.unwrap();
		let fixture = tokio::spawn(async move {
			respond(&server, "sdk/claim", 200, claim()).await;
			assert_eq!(
				respond(
					&server,
					"sdk/data/query",
					status,
					json!({"columns": "private-fixture"})
				)
				.await,
				json!({"id": ID, "lease": LEASE, "queryName": "site-address", "parameters": null})
			);
			assert_eq!(
				respond(&server, "sdk/complete", 200, json!({})).await,
				json!({"id": ID, "lease": LEASE, "error": expected})
			);
		});
		assert_eq!(client.work_once(&app).await.unwrap(), WorkOutcome::Failed);
		fixture.await.unwrap();
	}
}

#[tokio::test]
async fn lost_lease_cancels_pending_data_read_without_completing() {
	let (server, client) = fixture().await;
	let mut app = App::new("orders").unwrap();
	app.register_job_with_context(Job::new("prepare"), |_, data| {
		Box::pin(async move {
			data.query_data("site-address", None)
				.await
				.map_err(|error| error.to_string())?;
			Ok(json!(null))
		})
	})
	.unwrap();
	let fixture = tokio::spawn(async move {
		respond(&server, "sdk/claim", 200, claim()).await;
		let (mut query, body) = accept_request(&server, "sdk/data/query").await;
		assert_eq!(body["lease"], LEASE);
		assert_eq!(
			respond(&server, "sdk/heartbeat", 409, json!({})).await,
			json!({"id": ID, "lease": LEASE})
		);
		let mut byte = [0];
		assert_eq!(
			tokio::time::timeout(Duration::from_secs(2), query.read(&mut byte))
				.await
				.unwrap()
				.unwrap(),
			0
		);
		assert!(
			tokio::time::timeout(Duration::from_millis(400), server.accept())
				.await
				.is_err()
		);
	});
	assert_eq!(
		client.work_once(&app).await.unwrap(),
		WorkOutcome::LeaseLost
	);
	fixture.await.unwrap();
}

#[tokio::test]
async fn queue_sync_uses_manifest_five_and_composes_with_agents() {
	let (server, client) = fixture().await;
	let mut app = App::new("orders").unwrap();
	app.register_job(Job::new("prepare"), |_| async { Ok(json!({})) })
		.unwrap();
	assert!(app.manifest().unwrap().get("queues").is_none());
	app.register_queue(Queue::new("default", "order")).unwrap();
	assert!(
		app.manifest()
			.unwrap_err()
			.to_string()
			.contains("target a workflow")
	);
	app.register_workflow(Workflow::new(
		"order",
		vec![Step::job("prepare", "prepare").delay_seconds(1)],
	))
	.unwrap();
	let mut scheduled = Queue::new("scheduled", "order");
	scheduled.name = "  Scheduled orders  ".into();
	scheduled.enabled = true;
	scheduled.message_ttl_seconds = 604_800;
	scheduled.receipt_retention_days = 365;
	scheduled.max_attempts = 10;
	scheduled.retry_delay_seconds = 86_400;
	scheduled.delivery_delay_seconds = 604_800;
	app.register_queue(scheduled).unwrap();

	let fixture = tokio::spawn(async move {
		let first = respond(&server, "code/sync", 200, json!({})).await;
		assert_eq!(first["version"], 5);
		assert_eq!(first["workflows"][0]["steps"][0]["delaySeconds"], 1);
		assert_eq!(
			first["queues"],
			json!([
				{
					"key": "default", "workflow": "order", "name": "default", "enabled": false,
					"messageTtlSeconds": 86400, "receiptRetentionDays": 30, "maxAttempts": 3,
					"retryDelaySeconds": 3, "deliveryDelaySeconds": 0,
				},
				{
					"key": "scheduled", "workflow": "order", "name": "Scheduled orders", "enabled": true,
					"messageTtlSeconds": 604800, "receiptRetentionDays": 365, "maxAttempts": 10,
					"retryDelaySeconds": 86400, "deliveryDelaySeconds": 604800,
				}
			])
		);
		let second = respond(&server, "code/sync", 200, json!({})).await;
		assert_eq!(second["version"], 7);
		assert_eq!(second["agents"][0]["key"], "reviewer");
		assert_eq!(second["queues"], first["queues"]);
	});
	client.sync(&app, false).await.unwrap();
	app.register_agent_profile(AgentProfile::new("reviewer"))
		.unwrap();
	client.sync(&app, false).await.unwrap();
	fixture.await.unwrap();
}

#[test]
fn rejects_invalid_queue_keys_settings_names_and_count() {
	let mut app = App::new("orders").unwrap();
	for (change, label) in [
		(
			(|queue: &mut Queue| queue.message_ttl_seconds = 0) as fn(&mut Queue),
			"TTL",
		),
		(|queue| queue.message_ttl_seconds = 604_801, "TTL"),
		(|queue| queue.receipt_retention_days = 0, "retention"),
		(|queue| queue.receipt_retention_days = 366, "retention"),
		(|queue| queue.max_attempts = 0, "attempts"),
		(|queue| queue.max_attempts = 11, "attempts"),
		(|queue| queue.retry_delay_seconds = 0, "Retry delay"),
		(|queue| queue.retry_delay_seconds = 86_401, "Retry delay"),
		(
			|queue| queue.delivery_delay_seconds = 604_801,
			"Delivery delay",
		),
		(|queue| queue.name = " ".into(), "Queue name"),
		(|queue| queue.name = "𝄞".repeat(61), "Queue name"),
		(|queue| queue.key = "1off".into(), "Keys"),
		(|queue| queue.workflow = "/wrong".into(), "Keys"),
	] {
		let mut queue = Queue::new("delivery", "order");
		change(&mut queue);
		assert!(
			app.register_queue(queue)
				.unwrap_err()
				.to_string()
				.contains(label)
		);
	}

	app.register_queue(Queue::new("delivery", "order")).unwrap();
	assert!(app.register_queue(Queue::new("delivery", "order")).is_err());
	let mut duplicate_name = Queue::new("other", "order");
	duplicate_name.name = " DELIVERY ".into();
	assert!(app.register_queue(duplicate_name).is_err());
	for index in 1..100 {
		app.register_queue(Queue::new(format!("other-{index}"), "order"))
			.unwrap();
	}
	assert!(
		app.register_queue(Queue::new("one-too-many", "order"))
			.is_err()
	);
}

#[tokio::test]
async fn response_deadlines_keep_exact_wire_fields_at_versions_four_five_and_seven() {
	let (server, client) = fixture().await;
	let mut app = App::new("order-deadlines").unwrap();
	app.register_job(Job::new("escalate"), |_| async { Ok(json!(null)) })
		.unwrap();
	app.register_workflow(Workflow::new(
		"order",
		vec![
			Step::agent(
				"review",
				"Review the order",
				"review",
				AgentProvider::External,
			)
			.delay_seconds(2)
			.then("approval")
			.response_timeout_seconds(20),
			Step::human(
				"approval",
				"Approve?",
				"approved",
				placecontext_sdk::ResponseType::YesNo,
			)
			.response_timeout_seconds(30)
			.on_timeout_step("escalate"),
			Step::job("escalate", "escalate"),
		],
	))
	.unwrap();

	let sync = tokio::spawn(async move {
		let first = respond(&server, "code/sync", 200, json!({})).await;
		let steps = &first["workflows"][0]["steps"];
		assert_eq!(
			steps,
			&json!([
				{"key": "review", "type": "agentInput", "agentProvider": "external", "instructions": "Review the order",
				 "responseField": "review", "nextStep": "approval", "delaySeconds": 2, "responseTimeoutSeconds": 20},
				{"key": "approval", "type": "humanInput", "instructions": "Approve?", "responseField": "approved",
				 "responseType": "yesNo", "nextStep": "$end", "responseTimeoutSeconds": 30, "onTimeoutStep": "escalate"},
				{"key": "escalate", "type": "job", "job": "escalate", "nextStep": "$end"},
			])
		);
		assert_eq!(first["version"], 4);
		for version in [5, 7] {
			let body = respond(&server, "code/sync", 200, json!({})).await;
			assert_eq!(body["version"], version);
			assert_eq!(body["workflows"][0]["steps"], *steps);
			assert_eq!(body["queues"][0]["workflow"], "order");
			if version == 7 {
				assert_eq!(body["agents"][0]["key"], "reviewer");
			}
		}
	});
	client.sync(&app, false).await.unwrap();
	app.register_queue(placecontext_sdk::Queue::new("inbox", "order"))
		.unwrap();
	client.sync(&app, false).await.unwrap();
	app.register_agent_profile(AgentProfile::new("reviewer"))
		.unwrap();
	client.sync(&app, false).await.unwrap();
	sync.await.unwrap();
}

#[test]
fn response_deadline_rejects_unsupported_steps_values_and_routes() {
	let mut app = App::new("order-deadlines").unwrap();
	app.register_job(Job::new("escalate"), |_| async { Ok(json!(null)) })
		.unwrap();
	let human = || {
		Step::human(
			"approval",
			"Approve?",
			"approved",
			placecontext_sdk::ResponseType::YesNo,
		)
	};
	for invalid in [
		Step::job("approval", "escalate").response_timeout_seconds(30),
		Step::agent("approval", "Review", "review", AgentProvider::Automatic)
			.response_timeout_seconds(30),
		Step::agent("approval", "Review", "review", AgentProvider::Jev)
			.response_timeout_seconds(30),
		human().response_timeout_seconds(0),
		human().response_timeout_seconds(i32::MAX as u32 + 1),
		human().on_timeout_step("escalate"),
		human().response_timeout_seconds(30).on_timeout_step(END),
		human()
			.response_timeout_seconds(30)
			.on_timeout_step("approval"),
		human()
			.response_timeout_seconds(30)
			.on_timeout_step("undeclared"),
		human().response_timeout_seconds(30).on_timeout_step(""),
	] {
		let routes = vec![invalid.then("escalate"), Step::job("escalate", "escalate")];
		assert!(
			app.register_workflow(Workflow::new("order", routes))
				.is_err()
		);
	}
	let routes = vec![
		Step::job("escalate", "escalate").then("approval"),
		human()
			.response_timeout_seconds(30)
			.on_timeout_step("escalate"),
	];
	assert!(
		app.register_workflow(Workflow::new("order", routes))
			.is_err()
	);
}

#[tokio::test]
async fn automatic_agent_task_uses_mcp_wire_contract_and_manifest_precedence() {
	let (server, client) = fixture().await;
	let mut app = App::new("agent-tasks").unwrap();
	let mut restricted = AgentTaskOptions::new(PROJECT.parse().unwrap(), "model-name");
	app.register_workflow(Workflow::new(
		"plain",
		vec![Step::agent_task(
			"task",
			"Review",
			"reply",
			restricted.clone(),
		)],
	))
	.unwrap();
	assert_eq!(app.manifest().unwrap()["version"], 2);
	assert_eq!(
		app.manifest().unwrap()["workflows"][0]["steps"][0]["type"],
		"agentTask"
	);
	restricted.agent = Some(AgentTaskProfile::Id(ID.parse().unwrap()));
	restricted.mcp = Some(AgentTaskMcp {
		connection_id: LEASE.parse().unwrap(),
		tools: vec!["lookup.record".into(), "get_record".into()],
	});
	app.register_workflow(Workflow::new(
		"restricted",
		vec![
			Step::human(
				"approve",
				"Approve?",
				"approved",
				placecontext_sdk::ResponseType::YesNo,
			)
			.response_timeout_seconds(30)
			.then("task"),
			Step::agent_task("task", "Review", "reply", restricted.clone()),
		],
	))
	.unwrap();
	app.register_queue(placecontext_sdk::Queue::new("inbox", "restricted"))
		.unwrap();
	let sync = tokio::spawn(async move {
		let v6 = respond(&server, "code/sync", 200, json!({})).await;
		assert_eq!(v6["version"], 6);
		assert_eq!(v6["queues"][0]["key"], "inbox");
		assert_eq!(v6["workflows"][1]["steps"][0]["responseTimeoutSeconds"], 30);
		assert_eq!(
			v6["workflows"][1]["steps"][1],
			json!({
				"type":"agentTask", "key":"task", "nextStep":"$end", "instructions":"Review",
				"responseField":"reply", "agentProvider":"automatic", "connectionId":PROJECT,
				"model":"model-name", "agentId":ID, "mcp":{"connectionId":LEASE,"tools":["lookup.record","get_record"]},
			})
		);
		let v7 = respond(&server, "code/sync", 200, json!({})).await;
		assert_eq!(v7["version"], 7);
		let task = &v7["workflows"][0]["steps"][0];
		assert_eq!(task["agentKey"], "reviewer");
		assert!(task.get("agentId").is_none());
		assert_eq!(task["mcp"], v6["workflows"][1]["steps"][1]["mcp"]);
	});
	client.sync(&app, false).await.unwrap();
	restricted.agent = Some(AgentTaskProfile::Key("reviewer".into()));
	app.register_workflow(Workflow::new(
		"code-registered",
		vec![Step::agent_task("task", "Review", "reply", restricted)],
	))
	.unwrap();
	assert!(
		app.manifest()
			.unwrap_err()
			.to_string()
			.contains("Unknown agent profile")
	);
	let mut reviewer = AgentProfile::new("reviewer");
	reviewer.mcp_connection_ids.push(LEASE.parse().unwrap());
	app.register_agent_profile(reviewer).unwrap();
	client.sync(&app, false).await.unwrap();
	sync.await.unwrap();
}

#[test]
fn automatic_agent_task_rejects_invalid_model_profile_and_mcp_settings() {
	let mut app = App::new("agent-tasks").unwrap();
	let with_mcp = |tools| {
		let mut options = AgentTaskOptions::new(PROJECT.parse().unwrap(), "model-name");
		options.agent = Some(AgentTaskProfile::Key("reviewer".into()));
		options.mcp = Some(AgentTaskMcp {
			connection_id: LEASE.parse().unwrap(),
			tools,
		});
		options
	};
	let mut missing_profile = with_mcp(vec!["lookup".into()]);
	missing_profile.agent = None;
	let mut missing_mcp_connection = with_mcp(vec!["lookup".into()]);
	missing_mcp_connection.mcp.as_mut().unwrap().connection_id = uuid::Uuid::nil();
	let mut missing_profile_id = with_mcp(vec!["lookup".into()]);
	missing_profile_id.agent = Some(AgentTaskProfile::Id(uuid::Uuid::nil()));
	for options in [
		AgentTaskOptions::new(uuid::Uuid::nil(), "model-name"),
		AgentTaskOptions::new(PROJECT.parse().unwrap(), " "),
		missing_profile,
		missing_mcp_connection,
		missing_profile_id,
		with_mcp(vec![]),
		with_mcp(vec!["lookup".into(), "lookup".into()]),
		with_mcp(vec!["lookup.*".into()]),
		with_mcp(vec!["a".repeat(201)]),
		with_mcp((0..33).map(|index| format!("tool-{index}")).collect()),
	] {
		assert!(
			app.register_workflow(Workflow::new(
				"bad",
				vec![Step::agent_task("task", "Review", "reply", options)]
			))
			.is_err()
		);
	}
	app.register_agent_profile(AgentProfile::new("reviewer"))
		.unwrap();
	app.register_workflow(Workflow::new(
		"restricted",
		vec![Step::agent_task(
			"task",
			"Review",
			"reply",
			with_mcp(vec!["lookup".into()]),
		)],
	))
	.unwrap();
	assert!(
		app.manifest()
			.unwrap_err()
			.to_string()
			.contains("must be assigned")
	);
	let options = AgentTaskOptions::new(PROJECT.parse().unwrap(), "model-name");
	for invalid in [
		Step::agent_task("task", "", "reply", options.clone()),
		Step::agent_task("task", "Review", "invalid-field", options.clone()),
		Step::agent_task("task", "Review", "reply", options).response_timeout_seconds(30),
	] {
		assert!(
			app.register_workflow(Workflow::new("bad", vec![invalid]))
				.is_err()
		);
	}
}

async fn fixture() -> (TcpListener, Client) {
	let server = TcpListener::bind("127.0.0.1:0").await.unwrap();
	let endpoint = format!("http://{}/tenant/", server.local_addr().unwrap());
	let client = Client::new(&endpoint, PROJECT.parse().unwrap(), "mock-worker-key").unwrap();
	(server, client)
}

fn claim() -> Value {
	json!({"accepted": true, "work": {
		"id": ID, "lease": LEASE, "function": "prepare", "input": {"quantity": 2}, "deadline": "2026-12-01T03:00:00Z"
	}})
}

async fn respond(server: &TcpListener, path: &str, status: u16, body: Value) -> Value {
	let (mut connection, payload) = accept_request(server, path).await;
	let body = body.to_string();
	let response = format!(
		"HTTP/1.1 {status} Fixture\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{body}",
		body.len()
	);
	connection.write_all(response.as_bytes()).await.unwrap();
	payload
}

async fn accept_request(server: &TcpListener, path: &str) -> (TcpStream, Value) {
	let (mut connection, _) = tokio::time::timeout(Duration::from_secs(5), server.accept())
		.await
		.unwrap()
		.unwrap();
	let (headers, payload) = read_request(&mut connection).await;
	assert!(headers.starts_with(&format!(
		"POST /tenant/api/v1/projects/{PROJECT}/{path} HTTP/1.1\r\n"
	)));
	assert!(
		headers
			.to_ascii_lowercase()
			.lines()
			.any(|header| header == "authorization: bearer mock-worker-key")
	);
	(connection, payload)
}

async fn read_request(connection: &mut TcpStream) -> (String, Value) {
	let mut bytes = Vec::new();
	let header_end = loop {
		let byte = connection.read_u8().await.unwrap();
		bytes.push(byte);
		assert!(bytes.len() < 32_768);
		if bytes.ends_with(b"\r\n\r\n") {
			break bytes.len();
		}
	};
	let headers = std::str::from_utf8(&bytes[..header_end]).unwrap();
	let size: usize = headers
		.lines()
		.find_map(|line| {
			let (name, value) = line.split_once(':')?;
			name.eq_ignore_ascii_case("content-length")
				.then(|| value.trim().parse().unwrap())
		})
		.unwrap();
	assert!(size < 32_768);
	let mut body = vec![0; size];
	connection.read_exact(&mut body).await.unwrap();
	(headers.into(), serde_json::from_slice(&body).unwrap())
}

#[test]
fn requires_https_except_for_loopback() {
	let id = PROJECT.parse().unwrap();
	for endpoint in [
		"http://example.com",
		"http://localhost.example.com",
		"http://10.0.0.1",
		"http://0.0.0.0",
		"http://[::]",
		"http://[2001:db8::10]",
	] {
		assert!(
			Client::new(endpoint, id, "mock-worker-key").is_err(),
			"{endpoint}"
		);
	}
	for endpoint in [
		"https://example.com",
		"http://localhost:5080",
		"http://127.0.0.1:5080",
		"http://127.1.2.3",
		"http://[::1]:5080",
	] {
		assert!(
			Client::new(endpoint, id, "mock-worker-key").is_ok(),
			"{endpoint}"
		);
	}
}

#[tokio::test]
async fn redirects_are_not_followed() {
	let (server, client) = fixture().await;
	let destination = TcpListener::bind("127.0.0.1:0").await.unwrap();
	let target = destination.local_addr().unwrap();
	let responder = tokio::spawn(async move {
		let (mut connection, _) = server.accept().await.unwrap();
		let _ = read_request(&mut connection).await;
		connection.write_all(format!(
			"HTTP/1.1 307 Temporary Redirect\r\nLocation: http://{target}/\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
		).as_bytes()).await.unwrap();
	});
	let app = App::new("orders").unwrap();
	let failure = client.sync(&app, false).await.unwrap_err();
	assert!(matches!(failure, placecontext_sdk::Error::Http(status) if status.as_u16() == 307));
	responder.await.unwrap();
	assert!(
		tokio::time::timeout(Duration::from_millis(200), destination.accept())
			.await
			.is_err()
	);
}

#[tokio::test]
async fn a_job_receives_all_preceding_workflow_data() {
	let mut app = App::new("function-input").unwrap();
	let mut job = Job::new("complete");
	job.defaults.insert("currency".into(), json!("AUD"));
	job.defaults.insert("note".into(), json!("default"));
	app.register_job(job, |input| async move { Ok(input) })
		.unwrap();
	let payload = json!({"customer":{"id":17},"quantity":4,"note":null,"input":"literal"});
	assert_eq!(
		app.invoke("complete", payload).await.unwrap(),
		json!({"currency":"AUD","customer":{"id":17},"quantity":4,"note":null,"input":"literal"})
	);
	app.register_job(Job::new("snapshot"), |input| async move { Ok(input) })
		.unwrap();
	assert_eq!(app.invoke("snapshot", json!({})).await.unwrap(), json!({}));
}

#[derive(serde::Deserialize)]
struct OrderInput {
	customer: String,
	approved: bool,
	currency: String,
	note: Option<String>,
}

#[tokio::test]
async fn typed_events_use_effective_input_without_changing_named_parameters() {
	let mut app = App::new("orders").unwrap();
	let mut job = Job::new("complete");
	job.parameters
		.push(Parameter::new("customer", InputType::Text, true));
	job.defaults.insert("currency".into(), json!("AUD"));
	job.defaults.insert("note".into(), json!("default"));
	app.register_event_job(
		job,
		|event: placecontext_sdk::PlaceContextEvent<OrderInput>| async move {
			let OrderInput {
				customer,
				approved,
				currency,
				note,
			} = event.data;
			Ok(
				json!({"customer": customer, "approved": approved, "currency": currency, "note": note}),
			)
		},
	)
	.unwrap();
	let output = app
		.invoke(
			"complete",
			json!({"customer": "Ava", "approved": true, "note": null}),
		)
		.await
		.unwrap();
	assert_eq!(
		output,
		json!({"customer": "Ava", "approved": true, "currency": "AUD", "note": null})
	);
	assert_eq!(
		app.manifest().unwrap()["jobs"][0]["parameters"],
		json!([
			{"name": "customer", "required": true, "type": "text"}
		])
	);
	assert_eq!(
		app.invoke("complete", json!({})).await.unwrap_err(),
		"Missing required input 'customer'"
	);
	assert_eq!(
		app.invoke(
			"complete",
			json!({"customer": "Ava", "approved": "private-fixture"})
		)
		.await
		.unwrap_err(),
		"Job input could not be decoded as the event data type"
	);
}

#[tokio::test]
async fn connected_typed_event_job_can_read_an_approved_query() {
	#[derive(serde::Deserialize)]
	struct Quantity {
		quantity: u32,
	}
	let (server, client) = fixture().await;
	let mut app = App::new("orders").unwrap();
	app.register_event_job_with_context(
		Job::new("prepare"),
		|event: placecontext_sdk::PlaceContextEvent<Quantity>, data| {
			Box::pin(async move {
				let parameters = json!({"quantity": event.data.quantity});
				let result = data
					.query_data("quantity", parameters.as_object())
					.await
					.map_err(|error| error.to_string())?;
				Ok(json!(result))
			})
		},
	)
	.unwrap();
	assert_eq!(
		app.invoke("prepare", json!({"quantity": 2}))
			.await
			.unwrap_err(),
		"This job requires a connected SDK invocation"
	);
	let fixture = tokio::spawn(async move {
		respond(&server, "sdk/claim", 200, claim()).await;
		let result = json!({"columns": ["quantity"], "rows": [["2"]], "truncated": false});
		assert_eq!(
			respond(&server, "sdk/data/query", 200, result.clone()).await,
			json!({
				"id": ID, "lease": LEASE, "queryName": "quantity", "parameters": {"quantity": 2}
			})
		);
		assert_eq!(
			respond(&server, "sdk/complete", 200, json!({})).await,
			json!({"id": ID, "lease": LEASE, "output": result})
		);
	});
	assert_eq!(
		client.work_once(&app).await.unwrap(),
		WorkOutcome::Completed
	);
	fixture.await.unwrap();
}

#[test]
fn nested_workflow_declares_only_the_same_package_child_key_in_v8() {
	let mut app = App::new("orders").unwrap();
	app.register_job(Job::new("prepare-details"), |input| async { Ok(input) })
		.unwrap();
	assert_eq!(app.manifest().unwrap()["version"], 1);
	app.register_workflow(Workflow::new(
		"orders",
		vec![Step::sub_workflow("check", "review-details")],
	))
	.unwrap();
	assert!(app.manifest().is_err());
	app.register_workflow(Workflow::new(
		"review-details",
		vec![Step::job("prepare", "prepare-details")],
	))
	.unwrap();
	let manifest = app.manifest().unwrap();
	assert_eq!(manifest["version"], 8);
	let workflows = manifest["workflows"].as_array().unwrap();
	let parent = workflows.iter().find(|wf| wf["key"] == "orders").unwrap();
	assert_eq!(
		parent["steps"][0],
		json!({
			"type": "subWorkflow",
			"childWorkflow": "review-details",
			"key": "check",
			"nextStep": "$end"
		})
	);
}
