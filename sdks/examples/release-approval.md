# Synthetic release approval

See PlaceContext carry release evidence through an **external agent review**,
then wait for a separate **human approve or decline** decision. The last step
records a JSON receipt with the evidence, review and decision. All results
are fictional. This demo doesn't connect to a repository, run a real scan,
publish, deploy, sign or call an AI model.

## Run in a disposable PlaceContext workspace

Use a **source checkout that contains this example**, not a release tag that
predates it. Install Node.js 20.3+, Docker, and the .NET SDK in
[`global.json`](../../global.json). Run the server directly on the host with
`./run.sh`. Do not use the Bash release installer for this runbook: its
server runs in k3d, where the pod's loopback cannot reach the host fixture.
Use a disposable development machine or VM and make sure port 7700 isn't
already serving another PlaceContext instance.

1. From the repository root, start the fixture in its own terminal:

   ```sh
   node sdks/examples/release-approval-questions.mjs
   ```

2. In a second terminal at the repository root, start the source host with a
   new, throwaway management key. Use only the local question fixture and
   leave its model API key unset.

   ```sh
   read -r -s -p 'Local demo key: ' PlaceContext__Api__Key; printf '\n'
   export PlaceContext__Api__Key
   export PlaceContext__Qemu__Agent__Provider=chat-completions
   export PlaceContext__Qemu__Agent__Model=synthetic-release-demo
   export PlaceContext__Qemu__Agent__Endpoint=http://127.0.0.1:7711/v1/chat/completions
   export PlaceContext__Qemu__Enabled=false
   ./run.sh
   ```

   The fixture only supplies question text; it doesn't answer the review.
   If you change its `PORT`, update the endpoint above. From the server log
   line beginning `Default workspace ready:`, copy the UUID after `project`.

3. In a third terminal at the repository root, paste the project UUID and enter
   the same throwaway key. The worker syncs the workflow when it connects.
   Keep it running and keep the key out of code, screenshots and recordings.

   ```sh
   read -r -p 'Default project UUID: ' PROJECT_ID
   read -r -s -p 'Local demo key: ' PLACECONTEXT_API_KEY; printf '\n'
   export PLACECONTEXT_API_KEY
   node sdks/examples/release-approval.mjs worker http://127.0.0.1:7700 "$PROJECT_ID"
   ```

4. Open [the local portal](http://localhost:7700). In **Workflows**, run **Synthetic release approval** and open the run. The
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
