# P8 plan for reviewing terminal incidents

Baseline d5cab58. After an escalation, an operator needs to know whether to
check delivery with the provider. Only CLOSED and CANCELLED are terminal.
RESOLVED incidents can reopen. A job_id identifies a single terminal attempt.
A notification_failed event records a delivery failure independently of the
incident outcome.

1. Protect all new routes with OperatorOnly in ApiHost. POST /jobs/{id}/advice
   starts analysis. GET on the same path reads the record. POST
   /jobs/{id}/advice/{proposalId}/decision accepts a choice and a comment.
   Keep the existing GET Job response unchanged.
2. Check job existence and state before calling ITool. Pass the UUID, operation
   name and two allowed parameters, state and notification. Exclude tokens,
   descriptions, resolution text and event payloads. Keep the mock separate from
   Dispatcher to prevent transitions and repeated deliveries. Suggest checking
   the provider after failed delivery or reviewing the resolution or cancellation.
3. Validate the exact schema, action allowlist, reason, each fact and confidence
   in [0, 1]. Always wait for an operator. On timeout or invalid output, return
   an error without saving a proposal and allow another request.
4. Add an EF migration for a separate table with unique job_id, proposal UUID,
   validated output and separate decision fields with a server timestamp.
   Return the stored row on concurrent inserts. Use a conditional UPDATE for
   the first decision. Compare both fields on replay and return 409 on mismatch.
5. Test concurrency, lost responses, recovery, original Job data and delivery
   count on PostgreSQL in CI. Compare the old GET before migration and after
   restart. Correlate operations by UUID without logging text or credentials.

For rollback, redeploy the previous image and retain the additional table.
If a schema rollback is necessary, back up the data, stop the new version and
migrate to JobCreationCorrelation. Dropping the table loses the review history.
