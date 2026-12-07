# Service API

The FastAPI service is the single source of truth for the twin. Two clients read
it — the Unity twin and (next) the web console — and they share one clock, so a
scenario change or a seek moves both views together.

Base URL in development: `http://127.0.0.1:8000`. Interactive docs: `/docs`.

## The shared clock

The session owns the clock:

| Field | Meaning |
|---|---|
| `scenario` | Active fault programme |
| `t` | Scenario time in seconds |
| `playing` | Whether `t` advances |
| `speed` | Time multiplier, clamped to `0.1–100` |
| `focus` | Component the twin should look at, or `null` |
| `focus_seq` | Increments only when `focus` changes, so a client applies a camera move once |

Rules:

- A fresh service starts on `nominal`: every turbine is healthy until a fault
  programme or injection is applied.
- Switching scenario **restarts the ramp at `t=0`** unless `reset_t: false`.
- `t` is clamped to `0–3600`; `speed` to `0.1–100`.
- `focus: ""` clears the focus.
- `?t=` on `/api/telemetry` remains an **explicit override** for tests, replay and
  `-vrar-time`. It never moves the session clock.
- Unity follows the session with `-vrar-follow` (or `VRAR_FOLLOW=1`); without it,
  the client keeps its own token clock and only scenario changes propagate.

## Endpoints

| Method | Path | Purpose |
|---|---|---|
| `GET` | `/api/state` | One snapshot: `session`, `frame`, legacy `prognosis`, Phase-2 `predictions` — poll this |
| `GET` | `/api/sites` | Sites with turbine counts and ids |
| `GET` | `/api/sites/{id}/turbines` | Turbines for one site |
| `GET` | `/api/turbines/{id}/state` | Full per-turbine snapshot (same shape as `/api/state`) |
| `GET` | `/api/turbines/{id}/telemetry` | One frame, optional `?t=&scenario=` |
| `GET` | `/api/turbines/{id}/prognosis` | Per-component predictor prognoses |
| `GET` | `/api/fleet/risk` | Worst-first fleet ranking; optional `?site=&t=` |
| `GET` | `/api/session` | Session only |
| `POST` | `/api/session` | Control the clock, scenario and focus |
| `GET` | `/api/telemetry?t=&scenario=&turbine_id=` | One frame; `t` omitted → session clock |
| `GET` | `/api/prognosis?t=&scenario=&turbine_id=` | Deterministic trend and RUL band |
| `POST` | `/api/assistant` | Grounded copilot: `mode: "summary"` or `"procedure"` |
| `GET` | `/api/scenarios` | Catalogue |
| `GET` | `/api/components?t=&turbine_id=` | Health-only roll-up |
| `GET` | `/api/fault?t=&turbine_id=` | Worst component + recommendation |
| `POST` | `/api/scenario/{id}` | Legacy switch; honours `reset_clock` |
| `GET` | `/api/inject/catalog` | Scenario Lab catalog metadata, signals, and demo presets |
| `GET` | `/api/inject` | List active injections (optional `?turbine_id=`) |
| `POST` | `/api/inject` | Create an injection (`onset_asset_h: "now"` resolves to current asset time) |
| `DELETE` | `/api/inject/{id}` | Remove one injection |
| `POST` | `/api/inject/reset` | Clear all injections and return to `nominal` |
| `GET` | `/api/inject/export` | Export active scenario and injections as JSON |
| `POST` | `/api/inject/import` | Validate and load an exported scenario JSON |
| `GET` | `/api/predictions?turbine_id=` | Latest Phase-2 component health and failure prognosis |
| `GET` | `/api/events` | Server-Sent Events stream of new predictor alerts |
| `GET` | `/api/events/log?turbine_id=` | Event history for the latest replay of a turbine |

`turbine_id` defaults to `"T1"` (the first turbine in `sites.json`), so every
pre-fleet client keeps working. Legacy endpoints (`/api/telemetry`, `/api/state`,
`/api/predictions`, `/api/events`) still accept any turbine id; the Phase-4 path
endpoints are strict and return `404` for ids that are not in the fleet.

## Fleet

The fleet is data, not code: three sites and twenty turbines live in
`tools/telemetry/src/telemetry/fleet/sites.json`. Each turbine carries its own
seed, noise level, age, rating and position. Position gives a small deterministic
wind offset, so two turbines in the same row do not move in lock-step.

```json
{
  "sites": [
    {
      "id": "site-b",
      "name": "Harbour Flats",
      "lat": 54.903,
      "lon": 10.144,
      "biome": "offshore",
      "terrain_seed": 23,
      "wind_dir": 265.0,
      "turbines": [
        { "id": "T3", "position": { "x": 0.0, "y": 0.0 }, "seed": 3,
          "age": 5.9, "rated_power": 4000.0, "noise_level": 1.2 }
      ]
    }
  ]
}
```

The service creates one simulator configuration and one predictor engine per
turbine. Injections already carry `turbine_id`, so a fault on T3 changes only T3's
measured stream and prognosis.

Frames are scored lazily and cached per `(scenario, injection fingerprint, tick)`.
`/api/fleet/risk` reads those cached frames and the deterministic health trend;
it does not replay every predictor engine on each poll.

```bash
curl http://127.0.0.1:8000/api/sites
curl http://127.0.0.1:8000/api/sites/site-b/turbines
curl http://127.0.0.1:8000/api/turbines/T3/state
curl 'http://127.0.0.1:8000/api/fleet/risk?site=site-b'

# Fault only T3 and watch it move to rank 1
curl -X POST http://127.0.0.1:8000/api/inject \
  -H 'Content-Type: application/json' \
  -d '{"turbine_id":"T3","type":"gearbox_bearing_wear","severity":1.0,"onset_asset_h":0}'
curl 'http://127.0.0.1:8000/api/fleet/risk?site=site-b'
```

A risk row carries `rank`, `turbine_id`, `site_id`, `site_name`, `health`,
`health_state`, `risk_score`, `worst_component` (id, label, health, state,
reason), `ttf_band`, `days_to_critical`, `active_events` and `event_count`.
The console's fleet table is sortable by risk, site or turbine id; its site filter
also scopes the Lab's turbine selector.

## Driving it from curl

```bash
# Pause at t=60 on the gearbox scenario
curl -X POST http://127.0.0.1:8000/api/session \
  -H 'Content-Type: application/json' \
  -d '{"scenario":"gearbox_degradation","t":60,"playing":false}'

# Read the whole snapshot
curl http://127.0.0.1:8000/api/state

# Trigger the fault from the beginning, at 2x
curl -X POST http://127.0.0.1:8000/api/session \
  -H 'Content-Type: application/json' \
  -d '{"scenario":"gearbox_degradation","playing":true,"speed":2}'

# Ask the twin to look at a component
curl -X POST http://127.0.0.1:8000/api/session \
  -H 'Content-Type: application/json' \
  -d '{"focus":"gearbox"}'

# Ask the copilot about the current moment
curl -X POST http://127.0.0.1:8000/api/assistant \
  -H 'Content-Type: application/json' \
  -d '{"question":"What is wrong?"}'

# Ask for a grounded repair plan instead of a summary
curl -X POST http://127.0.0.1:8000/api/assistant \
  -H 'Content-Type: application/json' \
  -d '{"question":"How do I fix it?","mode":"procedure"}'
```

`mode: "procedure"` returns authored steps from `procedures.py`, optionally
selected and explained by the model. See [`AI.md`](AI.md) for the guardrails.

## Sampling grid and frame shape

The engine samples **once per asset-hour**. The demo compresses eight
asset-hours into one simulation second, so one tick is `0.125 s` of scenario
time. A 30-day horizon is therefore 720 points — cheap to recompute after a
seek.

Each sample carries:

| Field | Meaning |
|---|---|
| `turbine_id` | Machine identity, `"T1"` by default |
| `tick` | Engine tick index; one tick = one asset-hour |
| `asset_time_h` | Machine time in hours (`tick` as a float) |
| `elapsed_s` | Scenario time in seconds; snapped to the nearest tick |
| `signals[].value` | Measured value, the only thing the health engine sees |
| `signals[].true` | True machine value, before sensor corruption |
| `signals[].measured` | Sensor-reported value (equal to `true` for healthy sensors) |
| `predictions[]` | Optional Phase-2 predictor snapshot when requested through `/api/telemetry` |

The simulator is layered:

```text
nominal generator -> physical modifiers -> sensor-quality modifiers -> sample
```

Physical modifiers change `true` and `measured` together. Sensor-quality
modifiers (stuck, dropout, noise) change only `measured`. This separation is
what lets a later predictor distinguish a real fault from a bad sensor.

Noise is seeded per `(turbine_seed, signal, tick)`, so scrubbing backward or
jumping directly to an hour returns byte-identical data.

## `/api/state`

```json
{
  "session":   { "scenario": "gearbox_degradation", "t": 60.0, "playing": false,
                 "speed": 1.0, "focus": null, "focus_seq": 0 },
  "frame":     { "schema_version": 1, "turbine_id": "T1", "tick": 480,
                 "asset_time_h": 480.0, "elapsed_s": 60.0, "...": "..." },
  "prognosis": { "t": 60.0, "worst": "gearbox", "components": [ "...": "..." ] },
  "predictions": { "gearbox": { "health": 0.8, "status": "degrading", "band": "8-30 d" } }
}
```

`session.t`, `frame.elapsed_s` and `prognosis.t` are computed from the same
instant, so the page cannot show a clock and a health score from different
moments.

`prognosis` is the pre-existing health trend. `predictions` is the Phase-2
raw-measurement predictor and is keyed by component id. A component prognosis
includes `health`, `state`, `status`, optional `ttf_days: [low, high]`, a `band`,
heuristic `confidence`, explainability contributors, active events, and
suspected sensor faults. The frame endpoint returns the same component
prognoses as an array in `predictions`, which Unity can parse with `JsonUtility`.

The predictor never reads injected/true values: it consumes `sample.measured`.
It replays chronologically on the 1-asset-hour grid after a seek, scenario
switch, or injection change. The runtime clock also advances the default
turbine predictor when no client is polling, so `/api/predictions` stays current.

### Alert types

`/api/events` and `/api/events/log` emit one record per event. Each record is
deduplicated by `event_id` for as long as the condition stays active.

| `type` | Fires when | `status` |
| --- | --- | --- |
| `overspeed` | rotor RPM > 110 % of rated | `imminent` |
| `power_loss` | near-zero power above cut-in | `failed` |
| `converter_burst` | converter fault count above the burst threshold | `shock` |
| `pitch_seizure` | flat pitch feedback while position error moves | `shock` |
| `step_change` | a channel jumps by 8σ within three samples | `shock` |
| `health_warning` | component health falls below 0.75 | `warning` |
| `health_critical` | component health falls below 0.45 | `critical` |

The first five are sudden-event rules. `health_*` are band alarms: they read the
same rule-based score the console prints on the component cards, so a multi-day
ramp — which never produces an 8σ jump — still raises an alert. A band clears
only after health climbs back above 0.80 (warning) or 0.50 (critical) for three
consecutive asset-hours, and alarms are suppressed while the channels that drive
that component are flagged as suspect sensors.

### Baseline commissioning

Baseline coefficients and residual spreads are checked in at
`tools/telemetry/src/telemetry/predictor/baseline_T1.json`. Recreate them from
14 nominal asset-days with:

```bash
cd tools/telemetry
uv run python scripts/calibrate_baseline.py
```

The simulator's `power_ratio` is nominally constant, so thermal baselines use
measured rotor-speed load fraction rather than fitting a singular power-ratio
feature. The JSON records the fitted input range; residual models are disabled
outside that commissioned range. EWMA spread is calibrated from nominal residual
sequences because the simulator's band-limited noise is autocorrelated; a
conservative residual floor prevents this synthetic commissioning set from
overstating statistical certainty.

### Predictor and alert requests

```bash
curl http://127.0.0.1:8000/api/predictions
curl http://127.0.0.1:8000/api/events/log
curl -N http://127.0.0.1:8000/api/events
```

The SSE endpoint emits `data: {json}` records and keepalive comments. Events
carry `event_id`, `component`, `type`, `severity`, `asset_time`, `message`,
`evidence`, and `status` (`shock`, `imminent`, or `failed`).

## Tests

```bash
cd tools/telemetry
uv run pytest                    # includes predictor math, replay and API tests
uv run uvicorn telemetry.main:app --port 8000 --reload
```

The suite never sleeps: `SessionState(now=...)` takes an injected clock, and the
HTTP tests freeze the clock with `playing: false` before asserting.
