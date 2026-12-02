# Live SDK invoice integration

These opt-in tests use an installed public SDK package and a real, disposable
PlaceContext server with manifest v8 support. They never run in the default CI
test suite. The runner only accepts a literal loopback address and uses synthetic
invoice amounts. It does not call models, agents, approvals or payment systems.

Start the sandbox and install the SDK dependencies in the consumer repository.
Set `PLACECONTEXT_API_KEY` to the sandbox management key,
`PLACECONTEXT_TEST_MCP_TOKEN` to a short-lived sandbox personal token allowed to
read the project runs, and `PROJECT` to the sandbox project UUID. Keep tokens out
of shell commands, source files, and shared logs. Then run from the consumer
repository with the checked-out path to `sdks/tests/live_invoice_test.py`:

```sh
python3 "$RUNNER" --endpoint http://127.0.0.1:58421 --project "$PROJECT" \
	--package invoice-exception-python --match invoice-matched \
	--escalate escalate-invoice -- python3 invoice_exception.py
```

| Consumer | Package key | Match job | Escalation job | Command after `--` |
| --- | --- | --- | --- | --- |
| Python 0.4.0 | `invoice-exception-python` | `invoice-matched` | `escalate-invoice` | `python3 invoice_exception.py` |
| .NET 0.5.0 | `invoice-dotnet` | `record-invoice-match` | `escalate-invoice` | `dotnet bin/Debug/net10.0/Orders.dll invoice` (after build) |
| Ruby 0.5.0 | `invoice-exception-ruby` | `record-matched` | `escalate` | `bundle exec ruby invoice_exception.rb` |

The runner syncs twice and checks stable definition IDs. It starts the worker, waits
for each actual workflow receipt, and checks successful nested evidence, precise
branch selection, non-execution of the opposite job, and final JSON from the SDK.
The four cases cover matching, mismatching, malformed and missing amounts.
