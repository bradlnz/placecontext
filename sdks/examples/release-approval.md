# Synthetic release approval

See PlaceContext carry release evidence through an **external agent review**,
then wait for a separate **human approve or decline** decision. The last step
records a JSON receipt with the evidence, review and decision. All results
are fictional. This demo doesn't connect to a repository, run a real scan,
publish, deploy, sign or call an AI model.

## Run in a disposable PlaceContext workspace

Use Node.js 20.3+ and a private local PlaceContext host that accepts SDK
manifest v2. This runbook assumes the Node fixture and host run in the same
network namespace: inside a container, loopback points to that container.
Do not replace the question endpoint on a shared or production host.

1. Start the fixture in its own terminal from the repository root:

   ```sh
   node sdks/examples/release-approval-questions.mjs
   ```

2. Add these settings to the **local PlaceContext host process** before starting it.
   The fixture implements only the question-writing interface for these two
   prompts. It never submits reviewer responses or makes network calls.

   ```sh
   export PlaceContext__Qemu__Agent__Provider=chat-completions
   export PlaceContext__Qemu__Agent__Model=synthetic-release-demo
   export PlaceContext__Qemu__Agent__Endpoint=http://127.0.0.1:7711/v1/chat/completions
   ```

   Leave the model API key unset. If you change the fixture `PORT`, update
   the host endpoint to match. No virtual machine is used by the workflow.

3. Point the worker at the disposable project. Set `PLACECONTEXT_API_KEY` to
   its local workspace worker key. Keep the key out of code and screenshots.
   The command syncs the definitions when the worker connects. Leave it running.

   ```sh
   PLACECONTEXT_URL=http://127.0.0.1:7700
   # Set PROJECT_ID to the disposable project UUID.
   node sdks/examples/release-approval.mjs worker "$PLACECONTEXT_URL" "$PROJECT_ID"
   ```

4. In **Workflows**, run **Synthetic release approval** and open the run. The
   first step emits the sample test results, advisory and rollback rehearsal.
   When **Waiting for an agent response** appears, paste this explicitly
   simulated reviewer response and choose **Submit and continue**:

   > Mock reviewer fixture: All 172 synthetic tests passed. The sample scan shows no high or critical findings and one informational advisory. The rollback rehearsal passed. The operator should decide whether to proceed.

5. At the separate human decision, choose **Yes** and confirm. The final
   **Record simulated approval** result says `"decision": "approved"`.
   Start another run, submit the same mock review, and choose **No** and
   confirm. That run skips the approval job and records `"decision": "declined"`.
   In both results, `published`, `deployed`, and `signed` are false.

Stop the worker and fixture when finished. The source and manifest can be
inspected without any server or keys:

```sh
node sdks/examples/release-approval.mjs manifest
node --test sdks/tests/release-approval.test.mjs
```
