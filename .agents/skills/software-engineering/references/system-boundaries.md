# Architecture, safety and lifecycle review

Use only the sections applicable to the change. Scale analysis with the blast radius and severity of failure.

## Boundary map

For each affected boundary, identify the producer, consumer, message or contract, validation owner, state owner, lifetime, cancellation, and how failure is observed. Distinguish intent, receipt, admission, application and observation. One success indicator cannot stand in for another. UI state derives from current authoritative facts; do not use stale success or guessed causes.

## Concurrency and ownership

- Identify shared mutable state, lock ordering, wake signals, queues, memory visibility, and who can close or replace a resource.
- Check cancellation before committing work, not solely before waiting. Revalidate generation/authority/freshness at the final feasible commit boundary.
- Use monotonic absolute deadlines for elapsed-time decisions. Recompute remaining timeout after any potentially blocking or preemptible work. Account for cancellation and input arriving between selection and action.
- Keep blocking I/O and expensive diagnostics out of critical sections where possible. Make queues and retries bounded; define coalescing, ordering, backpressure and dropped-work semantics.
- Revoke old ownership, stop/cancel ingress, drain pending I/O, join workers, then dispose owned resources and signal completion. Do not allow a replacement to race a still-active owner. Respect bounded safety shutdown; document any inability to prove retirement.

## Security and compatibility

- Review identity, authentication, authorization, input validation, encryption, persistence and secret handling at trust boundaries. Avoid silently broadening trust or falling back to an unapproved transport.
- Examine changes in protocol versions, data schemas, ABI, packaging, saved settings and user workflows. Confirm old/new peers negotiate rather than misinterpret new fields. Test failure and upgrade, not just clean install.
- Distinguish assumptions about platform support from verified capabilities. Provide safe, observable fallback where approved and avoid introducing privileged system changes without authorization.
- Review the blast radius of changed and removed code, including shared utilities, error paths, rollback, and historically fixed regressions. Check related instances of a proven defect before concluding it is isolated.

## Useful invariants

Express them as falsifiable statements. Example: after the old owner reports retirement, neither of its workers can execute callbacks; a stale message cannot restore authority; an unavailable verification is not a confirmed mismatch; an explicit stop prevents automatic startup until the agreed reset condition; opening a settings page cannot change a live connection. Derive project-specific invariants from the code and approved requirements rather than applying these examples mechanically.
