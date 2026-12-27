# Reviewing a completed escalation

All routes require an operator bearer token. Missing credentials return 401
and reporters receive 403. See [OpenAPI](api/openapi.json) for error envelopes.
The original Job response stays unchanged. Accepting advice records consent only.

| Method and path | Result |
|---|---|
| POST /jobs/{id}/advice | No body. Returns 200 with a new or existing proposal, 404 for an unknown Job or 409 before CLOSED/CANCELLED. |
| GET /jobs/{id}/advice | Returns 200 with the stored record or 404 job_not_found or proposal_not_found. Never calls the Tool. |
| POST /jobs/{id}/advice/{proposalId}/decision | Returns 200 for the first decision and exact replays, 404 for a missing or mismatched proposal and 409 for a changed choice or comment. |

The decision requires exactly two fields. Use accept or reject and a nonblank
comment of up to 1000 characters. Comparisons preserve whitespace and case.

```json
{"choice":"accept","comment":"Check provider log"}
```

## Tool boundary

ITool.Execute receives the Job UUID, operation=advise and two parameters.
State must be CLOSED or CANCELLED. Notification is failed if any delivery failed,
sent if a delivery succeeded without any failures, or unknown otherwise.
This snapshot excludes descriptions, tokens and raw event text.

```json
{"state":"CANCELLED","notification":"failed"}
```

Example of ToolResult.Data when Success=true

```json
{"action":"check_delivery","reason":"Delivery was not confirmed. Check the provider log.","evidence":[{"field":"notification","value":"failed"}],"confidence":0.8}
```

Allowed actions are check_delivery, review_resolution and review_cancellation.
The reason must be nonblank and at most 1000 UTF-16 code units. Confidence must
be a number in [0, 1]. Evidence must contain at least one exact field/value
pair from the input. All facts must match. Extra fields are rejected.
A 502 invalid_advice or 504 agent_timeout leaves no record. Retry immediately.
The synchronous Tool has no cancellation token. The caller stops waiting after
two seconds and discards late results. The mock cannot access storage or adapters.

The 200 response contains job_id, proposal_id, status, advice and decision.
A pending proposal has a null decision even at confidence 1. A decided proposal
contains choice, comment and decided_at in UTC. Concurrent requests may invoke
the mock twice. The job_id primary key permits one row. Matching both UUIDs
and requiring a null choice on update preserves the first decision.

## Upgrade check

Use a full Git clone, Python 3.11+, .NET 10, free port 51883 and an empty
PostgreSQL test database with table creation privileges. Set OSCAR_TEST_POSTGRES
to its connection string. Run `python scripts/verify-advice.py` from the root.
The script builds API d5cab58, creates an incident and records a delivery failure
with no external provider. It starts the new API twice to check the original
client response and stored decision. Processes stop automatically. Test data
remains in the database.
