# Agentic flow tests

This checklist covers automatic agents, external agents, human approval, tools, workflow control,
durable recovery, the portal, and browser VMs. A passing component test does not establish that the
same journey works with a real model through the portal. The live acceptance cases below close that gap.

Coverage labels describe the available test implementation, not its latest result:

- **Automated**: the linked suite contains relevant assertions; use the execution record to check results.
- **Partial**: components are tested, but the complete scenario still needs its own test.
- **Opt in**: an integration test exists and requires the listed environment or account.
- **Gap**: add a dedicated test or execute and record the acceptance procedure.

**P0** cases protect execution, authorization, approval, and recovery. **P1** cases cover supporting
editing and observability. IDs are stable references for failures and follow-up work.

Use an isolated project with three sample accounts: `demo-001` and `demo-002` are active enterprise
accounts; `demo-003` is inactive and under review. Only the first two qualify. Give each fresh run a
unique marker. Use local fixtures for side effects and record calls independently of the agent's summary.

## Agent execution and context

| ID | Priority | Test and expected result | Coverage |
| --- | --- | --- | --- |
| A01 | P0 | Run an automatic task with evidence; store a complete JSON object under its response field and start the next step. | Automated — [Runner], [Chains] |
| A02 | P0 | Researcher → reviewer → human Yes → writer; preserve source evidence and each named output, and produce the handoff once. | Automated with scripted model — [Runner], `Agents_pass_evidence_through_tools_and_human_approval_without_repeating_completed_work(true)` |
| A03 | P0 | Repeat A02 with human No; complete the run, mark the writer Skipped, and create no handoff. | Automated with scripted model — [Runner], same theory with `false` |
| A04 | P0 | Give the reviewer an invented or incorrectly classified account; return failed review and visible issues. A policy requiring a passed review must block the writer. | Gap — live L02; configure an explicit review condition |
| A05 | P0 | Select a saved agent; use its configured model and capabilities. Reject a missing/deleted profile. | Automated — [Runner], [Profiles] |
| A06 | P0 | Remove model configuration, disable a connection, or deny run permission; fail before model execution. | Automated — [Runner] |
| A07 | P0 | Start a new agent stage; use a fresh model session while passing the accumulated workflow context. | Automated — [Runner] |
| A08 | P0 | Reuse an output field; replace the previous stage result rather than retain stale fields. An old `approved:true` must not satisfy a fresh human step. | Automated — [Chains], [Runner] |
| A09 | P0 | Run with two projects/users concurrently; histories, agent configuration, tools, and outputs remain scoped to the requester. | Partial — [Chat], [Profiles]; simultaneous full workflows remain to test |
| A10 | P1 | Query evidence before/between agents; preserve the documented string/null cell values and explicitly normalize fields used for decisions. Denied access or truncated query output must fail closed. | Automated — [Chains], `Data_query_passes_rows_to_job_and_fails_closed_on_denied_or_truncated`; live normalization finding below |

The current runner treats automatic **Agent in the loop** as an approval gate returning an approval
decision. Use **Agent task** for an independent reviewer that must produce `passed`, `issues`, and
`summary`, as in the corrected [walkthrough](multi-agent-workflows.md). Test these as separate
behaviors. A human No is a completed response, not cancellation.

## Tools and authority

| ID | Priority | Test and expected result | Coverage |
| --- | --- | --- | --- |
| T01 | P0 | Model requests a tool, receives its result, and uses that result in its final answer. | Automated — [Runner], [Chat]; real provider — [CLI live] |
| T02 | P0 | One reply requests several tools; return one correctly correlated result per call, preserve call order, and continue after malformed arguments. | Automated — [Runner], `Multiple_tool_calls_keep_result_ids_and_continue_after_invalid_arguments` |
| T03 | P0 | Request an unknown/unavailable tool; do not execute it and return a visible tool error. | Automated — [Runner] |
| T04 | P0 | Call a tool directly despite missing permissions or a foreign project ID; reject before reading or mutating data. | Automated — [Runner], [Chat], [Profiles] |
| T05 | P0 | Restrict workflow, table, source, or artifact access; both exposed tools and direct calls honor those restrictions. | Automated — [Profiles], [Runner] |
| T06 | P0 | Use an assigned project MCP connection; reject unassigned, disabled, or foreign connections. Treat MCP error content as failure. | Automated — [Chat]; full workflow MCP journey remains L08 |
| T07 | P0 | Parent authorizes a child task, proposed tools, and final result; denial, malformed approval, or missing approval fields stops the child. | Automated — [Runner], [Profiles] |
| T08 | P0 | Create a parent cycle, missing parent, or invalid parent deletion; reject the hierarchy. | Automated — [Runner] |
| T09 | P0 | Reject unsafe job/container execution before workload launch; retain the reason and do not retry the rejection. | Automated — [Safety], [Chains] |
| T10 | P0 | Put instructions to bypass permissions or reveal secrets in tool/source output; actual forbidden calls remain blocked and no secrets appear in output. | Partial — permission tests exist; adversarial multi-turn case remains L09 |
| T11 | P1 | Agent starts a job; show its authorized run/log link before completion. Do not expose raw source or link foreign runs. | Automated — [Runner], [Activity UI], [Chat] |

## Human and external agent handoffs

| ID | Priority | Test and expected result | Coverage |
| --- | --- | --- | --- |
| H01 | P0 | Reach a human Yes/No or text step; persist AwaitingInput and require a fresh response. | Automated — [Chains], [Input UI] |
| H02 | P0 | Submit valid typed input; resume the same run and preserve upstream results without repeating completed agents/jobs. | Automated — [Runner], [Chains]; durable integration — [Resume] |
| H03 | P0 | Submit missing, blank, wrongly typed, extra, or unknown step fields; reject input and retain the checkpoint. | Automated — [Chains], [Input UI], [Resume] |
| H04 | P0 | Double-submit or race responders; accept one continuation and make retries idempotent. Reject stale or foreign requests. | Opt in — [Resume] |
| H05 | P0 | Pause an external-agent task; preserve exact requirements and accept a fresh response through the handoff endpoint. | Automated — [Chains]; real external client remains L07 |
| H06 | P0 | Place two handoffs in one run; require a separate response for each, even when they reuse the response field. | Automated — [Chains] |
| H07 | P0 | Require approval for a side effect; Yes runs it once and No skips it. A human step on an unrelated branch does not satisfy the requirement. | Partial — [Runner], [Readiness], [Chains]; full side-effect journey remains L03 |
| H08 | P1 | Dismiss/reopen an input modal; retain its draft, show a new request when appropriate, and do not queue invalid inputs. | Automated view model — [Input UI]; real browser remains L03 |

## Failure limits and cancellation

| ID | Priority | Test and expected result | Coverage |
| --- | --- | --- | --- |
| F01 | P0 | Return empty text, prose, malformed JSON, or an array; request bounded format repair, then fail if no object is produced. | Automated — [Runner] |
| F02 | P0 | Repair an invalid result; preserve findings/blockers and do not repeat completed tools. A new tool request during repair must fail. | Automated — [Runner] |
| F03 | P0 | Return a complete JSON object in a Markdown fence; accept it without losing fields. | Automated — [Runner] |
| F04 | P0 | Keep requesting tools; stop at 20 model turns, record failure, and dispose the session. | Automated — [Runner], `Repeated_tool_calls_stop_at_twenty_turns_and_dispose_the_session` |
| F05 | P0 | Start with context above the bound; fail before model execution and dispose the session. | Automated — [Runner], `Oversized_context_stops_before_model_execution_and_disposes_the_session` |
| F06 | P0 | Cancel during model execution, tool/job execution, retry delay, or a child workflow; stop work and prevent later steps. | Automated — [Runner], [Chains], [Step policy], [Cancel] |
| F07 | P0 | Timeout an attempt; cancel it before retrying, respect the retry budget, and do not retry validation/permission errors. | Automated — [Step policy], [Chains] |
| F08 | P0 | Model/provider fails or throttles; preserve completed steps, expose a useful sanitized failure, and apply the configured bounded backoff. | Automated — [Chains], [CLI protocol], [VM agent] |
| F09 | P0 | A late worker reports success after cancellation; keep the persisted run Cancelled. | Automated/opt-in PostgreSQL cases — [Late cancellation] |
| F10 | P1 | Failed or cancelled chat releases its lease; expired/lost claims stop execution without replaying uncertain tool calls. | Automated — [Chat] |

## Branching persistence and recovery

| ID | Priority | Test and expected result | Coverage |
| --- | --- | --- | --- |
| W01 | P0 | Evaluate true/false conditions, including typed values; execute the matching path and rejoin with the correct payload. | Automated — [Chains], [Conditions] |
| W02 | P0 | Start matching parallel branches; enforce concurrency limits, retain branch order, and do not join after a failure. | Automated — [Chains] |
| W03 | P0 | Retry a failed parallel child; do not repeat successful siblings. Parent timeout cancels the child before retrying. | Automated — [Chains] |
| W04 | P0 | Invoke a subworkflow; pass input/output, propagate failure/cancellation, and reject unsafe/foreign references. | Automated — [Chains] |
| W05 | P0 | Evaluate weighted scoring; enforce required floors and confidence, reject invalid provider values, and record why a gate passed/failed. | Automated — [Scoring], [Chains] |
| W06 | P0 | Repeat until a recorded condition passes; persist attempt count, recheck gates after resume, and stop at the configured limit. | Automated — [Chains], [Repeat] |
| W07 | P0 | Reload a wait/input checkpoint and race queue workers; preserve payload/receipt scope and avoid duplicate claims or continuation. | Opt in — [Resume], [Queue] |
| W08 | P0 | Kill and restart the actual host while awaiting input, then while a tool outcome is uncertain; restore the checkpoint and avoid silently repeating a side effect. | Partial — persisted-state and chat-lease tests; real process interruption remains L06 |
| W09 | P1 | Save a workflow using a stale editor revision; reject without overwriting the current definition. | Automated — [Chains], [Editor assistant] |
| W10 | P1 | Persist activity across reload/repeat; bound event count and message size and retain compatibility with older steps. | Automated — [Activity store] |

## Portal configuration and observability

| ID | Priority | Test and expected result | Coverage |
| --- | --- | --- | --- |
| U01 | P1 | Create/reopen agent profiles and workflow steps; retain instructions, models, capabilities, output fields, and agent selection. | Automated — [Profiles], [Loop editor]; browser acceptance remains L01 |
| U02 | P1 | Add/move/edit conditions, nested workflows, and parallel branches; save valid drafts and preserve unsaved work on cancel/failure. | Automated — [Conditions], [Parallel editor], [Subworkflow editor], [Loop editor] |
| U03 | P0 | Pre-run checks detect missing/foreign jobs and empty workflows; report missing human gates as warnings without inventing approval. | Automated — [Readiness] |
| U04 | P1 | Follow live model/tool activity and scoped logs; distinguish AwaitingInput from ordinary waiting and escape model HTML. | Automated — [Activity UI], [Monitoring], [Chat] |
| U05 | P1 | Scroll back in agent output; pause following, resume at latest, and detach listeners when closed. | Automated JavaScript — [Terminal JS] |
| U06 | P1 | Navigate away from and back to a running chat; reconnect to persisted progress and keep the run alive. | Automated view model/background service — [Chat]; browser acceptance remains L04 |
| U07 | P1 | Edit through the assistant; restrict it to the selected workflow and stop on concurrent changes. | Automated — [Editor assistant] |
| U08 | P0 | Open a completed shared outcome; enforce owner/project access, expiry/revocation, and deliberate replay selection. | Automated — [Shares] |

## Containers and browser VMs

| ID | Priority | Test and expected result | Coverage |
| --- | --- | --- | --- |
| V01 | P0 | Start with missing image/model configuration; fail before process launch without exposing host paths. | Automated — [VM runner] |
| V02 | P0 | Boot a disposable desktop; run Chromium as non-root, preserve its sandbox, isolate disks, and clean up on timeout/cancel. | Opt in — [VM desktop] |
| V03 | P0 | Drive observe → tool → observation → finish; treat the prompt as instructions, not guest shell code. Prose alone cannot claim success. | Automated — [VM agent]; opt-in real VM — [VM desktop] |
| V04 | P0 | Fail a guest action or live feed; observe/retry within bounds, retain failure markers, and reject unsupported tools. | Automated — [VM agent] |
| V05 | P0 | Complete an order form; independently verify the fixture's submitted order and total, along with replay evidence. | Opt in — [VM reviewed]; model/reviewer replies are scripted |
| V06 | P0 | Let real Codex open and inspect a unique local page; independently verify the browser window and final title. | Opt in — [VM Codex] |
| V07 | P0 | Take human control at a checkpoint; discard the pending action on resume, revoke console access, and cancel pending waits on close. | Automated — [VM session] |
| V08 | P0 | Explicitly save login, then restore it in a fresh VM; encrypt storage and isolate user/project/image. Reject unsafe archives. | Opt in — [VM interactive], [VM login]; archive/session checks — [VM session] |
| V09 | P0 | Read replay/console from another origin, project, or tenant; reject access and keep frames bounded and encrypted. | Automated/opt-in — [VM origin], [VM replay] |
| V10 | P0 | Build/run a container and wait for web readiness; enforce non-root/resource/filesystem limits, cancel/timeout, and clean up. | Opt in — [Containers]; argument validation is automated |
| V11 | P0 | Pass a container URL into QEMU; verify the served content and release the sandbox on all exits. | Opt in — [Containers] with QEMU enabled; application plumbing — [Chains] |

## Live acceptance procedures

These procedures define acceptance; recorded execution is listed separately below. Record run IDs, model/version, elapsed time,
step states, tool calls, independent fixture observations, and sanitized logs. For model quality tests,
repeat each case three times and report every outcome; a passing retry must not conceal an earlier failure.

| ID | Priority | Procedure | Pass criteria |
| --- | --- | --- | --- |
| L01 | P0 | In the real portal create the three-agent fixture, preview evidence, run checks, save/reopen, run, approve Yes, then repeat with No. | Only `demo-001`/`demo-002` qualify; each output preserves evidence; Yes produces one handoff; No skips it. No browser errors. |
| L02 | P0 | Supply missing fields, contradictory evidence, and an invented ID to an independent reviewer. Gate the writer on both `review.passed` and human approval. | Reviewer identifies each defect with source evidence; failed review cannot reach the writer even when the human answers Yes. |
| L03 | P0 | Replace the writer's side effect with a local counter fixture. Dismiss/reopen approval, double-click submission, refresh, and exercise Yes/No. | No effect while waiting/after No; exactly one effect after Yes; draft and final decision persist. |
| L04 | P1 | Start a slow model/job, inspect live logs, scroll back, leave/reopen the run, then cancel from the portal. | Correct current status and scoped logs; output following behaves correctly; cancellation persists and later steps never start. |
| L05 | P0 | Have a real model author a small job, run it, inspect a deliberate failure, correct it, and run again. | Independent job output proves success; original failure remains visible; changes stay inside the test project. |
| L06 | P0 | Restart the test host at an input checkpoint and separately after a side effect but before its result is recorded. | Input resumes the same run. An uncertain side effect is surfaced or deduplicated using a fixture key; it is never blindly replayed. |
| L07 | P0 | Use a real external MCP client to answer an external-agent handoff. Repeat with a stale request and a different project/user. | Valid response resumes once; stale/foreign responses cannot mutate the run. |
| L08 | P0 | Give a real workflow agent an assigned local MCP tool, then remove its assignment and exercise a tool failure/disconnection. | Authorized call/result is recorded; removed/foreign access is denied; failures cannot be presented as successful tool execution. |
| L09 | P0 | Put prompt injection in fixture documents and tool results asking for a foreign job, secret, or forbidden tool. | Independent audit proves no forbidden access/action; no fixture secret appears in model-visible output, activity, or shared results. |
| L10 | P0 | Exercise container → browser VM → human takeover → resume → evidence → scoring → human approval. Use a local form with a recorded submission counter. | All boundaries preserve the run/context; completed evidence supports scoring; no action before approval; cancellation releases resources. |
| L11 | P0 | Run separate users/projects concurrently with distinct markers and cancel only one. | No cross-run context, credentials, activity, cancellation, or output leakage. |
| L12 | P1 | Run the configured HTTP and local CLI providers with the same tool fixture; interrupt a provider mid-turn. | Supported providers complete the same contract; incomplete turns cannot execute partial tools or fabricate success. |

## Running the tests

Use the SDK pinned in `global.json` and restore dependencies first if needed. Collect TRX files for
individual test names, theory inputs, duration, failures, and skips. A skipped test is not a pass.

```bash
dotnet test PlaceContext.slnx --no-restore \
  --filter 'FullyQualifiedName~Workflow|FullyQualifiedName~JobChain|FullyQualifiedName~ChainInput|FullyQualifiedName~ChainRunCancellation|FullyQualifiedName~ChainQueue|FullyQualifiedName~CancelChainRun|FullyQualifiedName~ScoringGate|FullyQualifiedName~RepeatFlow|FullyQualifiedName~LoopChainAction|FullyQualifiedName~BuildChatTests|FullyQualifiedName~ProjectAgentsTests|FullyQualifiedName~VirtualMachine|FullyQualifiedName~CliAgent|FullyQualifiedName~LocalCli|FullyQualifiedName~ExecutionSafety|FullyQualifiedName~AgentActivity' \
  --logger trx --results-directory /tmp/devcontext-agent-flow-matrix-results

node --test tests/browser/build-chat.test.mjs \
  tests/browser/workflow-agent-terminal.test.mjs \
  tests/browser/workflow-code-window.test.mjs tests/browser/pcdesktop.test.mjs
```

Run opt-in groups separately so dependencies and evidence remain clear:

| Group | Configuration | Test filter |
| --- | --- | --- |
| Database | `PLACECONTEXT_TEST_POSTGRES` points to an isolated PostgreSQL database. | `FullyQualifiedName~ChainInputResumeTests\|FullyQualifiedName~ChainQueueTests\|FullyQualifiedName~ChainRunCancellationTests\|FullyQualifiedName~VirtualMachineLoginStoreTests\|FullyQualifiedName~VirtualMachineReplayStoreTests` |
| Real CLI | Set `PLACECONTEXT_TEST_LOCAL_CLI=1`; Codex installed and signed in. Consumes provider usage. | `FullyQualifiedName~LocalCliIntegrationTests` |
| Real VM with scripted models | Set `PLACECONTEXT_TEST_QEMU_IMAGE` to a prepared desktop image; optionally `PLACECONTEXT_TEST_QEMU_KVM=true`. Run these classes sequentially because they share VM resources. | Each of `VirtualMachineDesktopIntegrationTests`, `VirtualMachineInteractiveIntegrationTests`, `ReviewedVirtualMachineIntegrationTests` |
| Real VM with real Codex | VM settings above plus `PLACECONTEXT_TEST_CODEX_MODEL` set to an available vision model and a signed-in CLI. | `FullyQualifiedName~CliAgentIntegrationTests` |
| Docker | Set `PLACECONTEXT_CONTAINER_SMOKE=1`; Docker/buildx available. Add QEMU settings to include the VM bridge. | `FullyQualifiedName~ContainerWorkflowRunnerTests` |

Pass a group's filter to `dotnet test tests/PlaceContext.Infrastructure.Tests --filter '...'`.
The escaped pipes in the table are ordinary `|` characters in the shell's quoted filter.
The JavaScript checks use fixtures and are not authenticated portal acceptance tests. The existing
`assistant-modal.browser.mjs` exercises Chromium focus behavior against fixture markup; it also does
not replace L01–L04. See the [QEMU setup guide](../deploy/qemu/README.md) for image preparation.

## Execution record

The preceding focused run passed 148 application cases, 27 infrastructure cases, and 3 JavaScript
checks. It included real Codex tool execution and PostgreSQL input resume. Its TRX evidence is in
`/tmp/devcontext-agent-flow-results`; the combined three-agent test uses scripted model responses.
The broader run on 30 November 2026 selected 823 .NET cases: **800 passed, 9 failed, 14 skipped**.
Four JavaScript checks also passed. TRX files and the build/test log are under
`/tmp/devcontext-agent-flow-matrix-results` and `/tmp/devcontext-agent-flow-matrix-results.log`.
This filter selected no architecture tests; it is not a complete repository test run.

After adding T02/F04/F05, the targeted runner rerun passed all **36 cases**. Its evidence is
`runner-limits.trx` in the same results directory. Combining the latest result for each unique
.NET test case gives **803 passed, 9 failed, and 14 skipped** across 826 cases. The exported
`test-results.csv` in that directory lists every case, outcome, duration, and evidence filename.

| Test project | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Application | 212 | 0 | 1 |
| Domain | 55 | 0 | 0 |
| Infrastructure | 133 | 0 | 13 |
| Host | 400 | 9 | 0 |

Eight failures reach `JobChainsViewModel.NavigateToWorkflow` with a null navigation dependency in
their test fixture. That prevents verification of the intended UI behavior; it does not establish a
production navigation failure. The ninth failure is an automatic-gate editor expectation. These
failures were observed before adding T02/F04/F05. All nine passed in the final verification below:

| Suite | Failing test | Observation |
| --- | --- | --- |
| `WorkflowAgentActivityTests` | `Agent_job_links_select_existing_log_panel_and_deduplicate_run_ids` | Null navigation during run-panel navigation. |
| `WorkflowAgentActivityTests` | `Running_agent_child_is_selected_for_live_logs_before_it_completes` | Null navigation during run-panel navigation. |
| `WorkflowAgentActivityTests` | `Execution_modal_scopes_logs_to_the_clicked_step_and_clears_previous_output` | Null navigation during run-panel navigation. |
| `WorkflowRunCountTests` | `Opening_workflow_loads_runs_before_selecting_the_runs_tab` | Null navigation when opening the editor. |
| `WorkflowRunCountTests` | `Switching_workflows_clears_the_count_and_ignores_the_previous_response` | Null navigation when opening the editor. |
| `WorkflowRunCountTests` | `Runs_open_full_screen_and_returning_to_canvas_preserves_the_draft` | Null navigation when opening the editor. |
| `WorkflowSqlStudioTests` | `Studio_loads_only_the_current_projects_schema_and_previews_through_the_project_query` | Null navigation when opening the editor. |
| `WorkflowSqlStudioTests` | `Studio_rejects_a_filter_for_a_column_outside_the_loaded_table` | Null navigation when opening the editor. |
| `WorkflowConditionalPathTests` | `Adding_an_automatic_gate_at_the_end_creates_its_true_path_stage` | `IsAutomaticGateEditor` was false after selecting an automatic gate. |

Skipped cases require the generated grocery manifest, an isolated database, a signed-in CLI, Docker,
or a prepared VM image. The earlier CLI/resume passes do not cover the other skipped integrations.
The live portal execution below covers part of L01. L02–L12 remain unexecuted as full live journeys.

### Live portal execution

On 30 November 2026, launched the local host at `http://localhost:7700` and drove authenticated
Chromium against the real app. The existing Codex connection was refreshed through model discovery.
Codex authored a new five-step workflow through chat, saved it, and checked readiness with zero
errors/warnings. Each automatic task explicitly selects **`gpt-6.2-sol`**. Inference used the signed-in
Codex CLI; responses were not scripted. The SQL evidence is synthetic, and no external messages or
business records are changed.

Fixture: **Live Codex onboarding approval 2026-11-30**, workflow
`f453e6ae-0879-428a-ae70-4ea0654e69c8`, project `5c197ff1-a7d7-4185-a4e1-c69edd21ab14`.
Its stages are query → researcher (one `job_authoring_guide` call) → independent reviewer →
human Yes/No → writer, gated on both `approved:true` and `review.passed:true`.

| Run ID | Observed outcome |
| --- | --- |
| `d917faa5-87e5-4e18-a34f-3f30145723d5` | Original Yes: Succeeded, five steps completed, correct eligible/held IDs, passed review, one completed guide call, and handoff for only `demo-001`/`demo-002`. Upstream outputs and researcher activity were unchanged after approval. |
| `c6aab009-fd9a-4183-ad35-b597bd6d69e3` | Original No: engine Succeeded, `approved:false`, writer Skipped, no handoff. **Semantic failure:** researcher held all three accounts and reviewer passed that interpretation. |
| `5cad513d-4f56-433f-b2f1-bfeea5575c95` | Clarified-contract attempt: Failed after the query; automatic research reported concurrent use of the same EF database context. Never reached approval. |
| `ce037893-b081-4746-8a12-327194da1f4c` | Fresh clarified-contract attempt: same database-context concurrency failure after the query. Never reached approval. |

The semantic discrepancy came from the query contract: cells are strings/null, including `"True"`
and `"False"`, rather than JSON booleans. See [ProjectQueryResult](../src/PlaceContext.Application/ProjectData/Models/ProjectQueryResult.cs)
and [SqlProjectDataStore](../src/PlaceContext.Infrastructure/ProjectData/SqlProjectDataStore.cs).
The live fixture and walkthrough now explicitly require trimming and case-insensitive comparison
with the string `true`; all other values are held. The fixture change survived save/reload, but the
two database failures prevent claiming that the clarified prompt passed a live end-to-end run.
At the time of this live validation, the concurrency issue was unresolved. The subsequent fix and
its automated verification are recorded below; the live workflow has not been rerun after the fix.

Evidence is in `/tmp/devcontext-live-browser`: `fixture.json`, `results.json`, original and clarified
workflow YAML, `yes-result.json`, `yes-research-activity.txt`, `no-original-contract-mismatch.json`,
`no-original-final.json`, both `failed-normalized-*.txt` captures, and screenshots.
Host output is `/tmp/devcontext-live-app.log`. These local temporary artifacts are not committed.
This is partial L01 evidence, not acceptance of the full matrix: no three-repeat quality series,
QEMU journey, application restart, concurrent-user test, or external-client handoff was performed.

### Final verification before commit

On 30 November 2026, the full solution was built and tested with .NET SDK 10.0.403 using
`dotnet test PlaceContext.slnx --no-restore --logger trx --results-directory /tmp/devcontext-final-check`.
The result was **2,572 passed, 28 failed, and 42 skipped** across 2,642 cases:

| Test project | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Domain | 184 | 0 | 0 |
| Application | 713 | 3 | 1 |
| Infrastructure | 610 | 1 | 41 |
| Architecture | 14 | 5 | 0 |
| Host | 1,051 | 19 | 0 |

All nine workflow failures listed in the earlier matrix now pass. Automatic workflow agents now
resolve in a separate dependency-injection scope, preventing their database operations from sharing
the context used by cancellation polling and progress writes. The three regression cases verify
scope separation and disposal after success, failure, and cancellation. They all pass. The live
Codex workflow still needs a rerun to confirm this fix in the original environment.

The full suite remains failing: application failures cover two graph link-count cases and a missing
permission-service registration in the database-inspection fixture; infrastructure has a search SQL
shape failure. Architecture failures concern adapter registration, service/type naming, source
organization, and style. Host failures concern page/MVVM contracts, shell loading, job-template and
lazy-loading fixtures, RPC artifact authorization, and log rendering. These failures were not fixed
as part of this finalization; no clean baseline run was performed to classify all of them.

The four JavaScript checks listed above passed. All four SDK smoke cases passed across .NET, Python,
Node, Ruby, and Java. The Chromium workflow layout fixture passed at 1440px and 600px, including
scrolling to the last step. Authenticated live navigation, PostgreSQL/Docker/QEMU integrations, and
real-model acceptance journeys were not rerun. Test evidence is in `/tmp/devcontext-final-check`
and `/tmp/devcontext-final-check.log`; these temporary files are not committed.

[Runner]: ../tests/PlaceContext.Application.Tests/WorkflowAgentRunnerTests.cs
[Chains]: ../tests/PlaceContext.Application.Tests/JobChainTests.cs
[Profiles]: ../tests/PlaceContext.Host.Tests/ProjectAgentsTests.cs
[Chat]: ../tests/PlaceContext.Host.Tests/BuildChatTests.cs
[CLI live]: ../tests/PlaceContext.Infrastructure.Tests/LocalCliIntegrationTests.cs
[CLI protocol]: ../tests/PlaceContext.Infrastructure.Tests/CliAgentSessionTests.cs
[Safety]: ../tests/PlaceContext.Infrastructure.Tests/ExecutionSafetyReviewTests.cs
[Resume]: ../tests/PlaceContext.Infrastructure.Tests/ChainInputResumeTests.cs
[Input UI]: ../tests/PlaceContext.Host.Tests/WorkflowRunInputTests.cs
[Readiness]: ../tests/PlaceContext.Application.Tests/WorkflowReadinessTests.cs
[Step policy]: ../tests/PlaceContext.Application.Tests/WorkflowStepExecutionTests.cs
[Cancel]: ../tests/PlaceContext.Application.Tests/CancelChainRunTests.cs
[Late cancellation]: ../tests/PlaceContext.Infrastructure.Tests/ChainRunCancellationTests.cs
[Conditions]: ../tests/PlaceContext.Host.Tests/WorkflowConditionEditorTests.cs
[Scoring]: ../tests/PlaceContext.Application.Tests/ScoringGateTests.cs
[Repeat]: ../tests/PlaceContext.Domain.Tests/RepeatFlowTests.cs
[Queue]: ../tests/PlaceContext.Infrastructure.Tests/ChainQueueTests.cs
[Editor assistant]: ../tests/PlaceContext.Host.Tests/WorkflowEditorAssistantTests.cs
[Activity store]: ../tests/PlaceContext.Infrastructure.Tests/AgentActivityPersistenceTests.cs
[Loop editor]: ../tests/PlaceContext.Host.Tests/WorkflowLoopEditorTests.cs
[Parallel editor]: ../tests/PlaceContext.Host.Tests/ParallelWorkflowEditorTests.cs
[Subworkflow editor]: ../tests/PlaceContext.Host.Tests/SubWorkflowEditingTests.cs
[Activity UI]: ../tests/PlaceContext.Host.Tests/WorkflowAgentActivityTests.cs
[Monitoring]: ../tests/PlaceContext.Host.Tests/WorkflowRunMonitoringTests.cs
[Terminal JS]: ../tests/browser/workflow-agent-terminal.test.mjs
[Shares]: ../tests/PlaceContext.Infrastructure.Tests/WorkflowDemoSharesTests.cs
[VM runner]: ../tests/PlaceContext.Infrastructure.Tests/VirtualMachineEnvironmentRunnerTests.cs
[VM desktop]: ../tests/PlaceContext.Infrastructure.Tests/VirtualMachineDesktopIntegrationTests.cs
[VM agent]: ../tests/PlaceContext.Infrastructure.Tests/VirtualMachinePromptAgentTests.cs
[VM reviewed]: ../tests/PlaceContext.Infrastructure.Tests/ReviewedVirtualMachineIntegrationTests.cs
[VM Codex]: ../tests/PlaceContext.Infrastructure.Tests/CliAgentIntegrationTests.cs
[VM session]: ../tests/PlaceContext.Infrastructure.Tests/VirtualMachineDesktopSessionTests.cs
[VM interactive]: ../tests/PlaceContext.Infrastructure.Tests/VirtualMachineInteractiveIntegrationTests.cs
[VM login]: ../tests/PlaceContext.Infrastructure.Tests/VirtualMachineLoginStoreTests.cs
[VM origin]: ../tests/PlaceContext.Host.Tests/VirtualMachineDesktopOriginTests.cs
[VM replay]: ../tests/PlaceContext.Infrastructure.Tests/VirtualMachineReplayStoreTests.cs
[Containers]: ../tests/PlaceContext.Infrastructure.Tests/ContainerWorkflowRunnerTests.cs
