# Telemetry demo reliability

The Render service is a single-process, in-memory synthetic demo. Keep one
Uvicorn worker and one instance so the console and Unity share the same session
and injection store. Use the existing `/healthz` probe. No Unity or WebGL build
changes are needed.

## Runtime safeguards

- The session and explicit API times are bounded by the documented 0–3600 s
  horizon. A shared clock with no API activity stops advancing after 30 seconds
  and resumes from that instant on the next interactive request. Render health
  checks do not advance the demo. At the end of the horizon, seek/restart.
- One consistent session revision is used for each snapshot or lab mutation;
  the copilot's external request is outside the session lock. Fleet and
  predictor caches are bounded; predictor replay retains only the current
  result and computes expensive forecasts only for returned ticks.
- Adding an injection after the predictor's current tick preserves the
  unchanged prefix; earlier changes still replay from zero. Clear/delete
  operations invalidate the affected turbine rather than the entire fleet.
- Malformed/non-finite/out-of-range inputs produce JSON 422 errors rather than
  entering the simulator. Lab exposure is bounded to 64 total / 8 per turbine.
- The operator console guards against overlapping polls, limits read waits,
  and validates intermediate preset commands. The SSE stream does not consume
  a blocked worker thread per subscriber.

## Verify before demo

1. Run `uv run --extra dev pytest` in this directory.
2. Open the telemetry console and Unity WebGL client. Select Nominal, then
   verify the same turbine and clock on both.
3. Try the gearbox wear, lightning, stuck sensor, extreme weather, and combined
   wear/storm presets. Inspect the state, alert and fleet endpoints, reset to
   nominal and confirm the two clients recover. The tests exercise those
   requests and every catalogue entry without contacting a live service.
4. A free Render instance can cold-start after idle time. Open the console
   before the presentation and wait for `/healthz` and the first full frame.
   Large historical seeks and newly selected turbines late in a long replay
   still require computation; avoid unnecessary hour-long seeks during demos.
5. Ensure the Render linked branch actually contains the intended telemetry
   commit; a healthy process can be running stale code.

The existing unauthenticated, shared demo API is not intended as a real SCADA
control plane. Do not run destructive or high-load tests against a shared demo
in use, and do not confuse synthetic fault predictions with validated field data.
