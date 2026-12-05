-- The owner is the TID sampled by ART for the wait marker. This is not a lock hold span.
WITH waits AS (
  SELECT s.id, s.ts, s.dur, wt.tid AS waiter_tid, wt.name AS waiter,
         CAST(substr(s.name, instr(s.name, 'owner tid: ') + 11) AS INT) AS owner_tid,
         wt.upid
  FROM slice s JOIN thread_track tr ON tr.id=s.track_id
  JOIN thread wt ON wt.utid=tr.utid JOIN process p ON p.upid=wt.upid
  WHERE p.pid=@APP_PID AND s.name LIKE 'Lock contention on Jit code cache (owner tid:%'
    AND s.dur > 0
), owner_states AS (
  SELECT waits.id, ot.name AS owner, states.state,
         min(waits.ts + waits.dur, states.ts + states.dur) - max(waits.ts, states.ts) AS covered_ns
  FROM waits JOIN thread ot ON ot.tid=waits.owner_tid AND ot.upid=waits.upid
  JOIN thread_state states ON states.utid=ot.utid
  WHERE states.dur > 0 AND states.ts < waits.ts + waits.dur AND states.ts + states.dur > waits.ts
), totals AS (
  SELECT id, max(owner) AS owner, sum(covered_ns) AS covered_ns,
         sum(CASE WHEN state='Running' THEN covered_ns ELSE 0 END) AS running_ns,
         sum(CASE WHEN state IN ('R','R+') THEN covered_ns ELSE 0 END) AS runnable_ns,
         sum(CASE WHEN state NOT IN ('Running','R','R+') THEN covered_ns ELSE 0 END) AS other_ns
  FROM owner_states GROUP BY id
)
SELECT ts, waiter_tid, waiter, owner_tid, owner,
       round(dur / 1e6, 3) AS wait_ms,
       round(coalesce(covered_ns, 0) / 1e6, 3) AS owner_covered_ms,
       round(running_ns / 1e6, 3) AS owner_running_ms,
       round(runnable_ns / 1e6, 3) AS owner_runnable_ms,
       round(other_ns / 1e6, 3) AS owner_other_ms
FROM waits LEFT JOIN totals USING (id)
ORDER BY dur DESC;
