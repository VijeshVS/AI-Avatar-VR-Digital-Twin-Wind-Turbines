"""FastAPI service: synthetic telemetry + explainable health for one turbine.

Endpoints
---------
``GET  /healthz``              liveness probe
``GET  /api/scenarios``        available fault programmes
``GET  /api/telemetry``        one frame at ``?t=`` seconds into the scenario
``GET  /api/components``       health only, for lightweight polling
``GET  /api/fault``            structured verdict + maintenance recommendation
``POST /api/scenario/{id}``    switch the active scenario
``GET  /api/predictions``      Phase-2 predictor prognoses per component
``GET  /api/events``           SSE stream of predictor alert events
``GET  /api/events/log``       full event history

The clock is explicit (``t``) rather than wall-clock: the client asks for the
frame it wants, so playback is reproducible and the Unity tests are stable.
``trend`` is reported only when frames are requested in non-decreasing time
order, i.e. when the client is actually streaming.
"""

from __future__ import annotations

import asyncio
import json
import logging
import os
import queue
from contextlib import asynccontextmanager, suppress
from pathlib import Path
from typing import Any, Literal

from fastapi import FastAPI, HTTPException
from fastapi.middleware.cors import CORSMiddleware
from fastapi.responses import FileResponse, JSONResponse, StreamingResponse
from fastapi.staticfiles import StaticFiles
from pydantic import BaseModel, Field

from . import copilot
from . import health as health_mod
from . import injection as injection_mod
from . import prognosis as prognosis_mod
from . import simulation
from .fleet import FleetRegistry, UnknownSiteError, UnknownTurbineError
from .models import (
    COMPONENT_IDS,
    DEFAULT_TURBINE_ID,
    Sample,
    TelemetryFrame,
)
from .predictor.registry import make_injection_fingerprint
from .session import SessionState


async def _predictor_clock() -> None:
    """Advance the default turbine even when no client is polling frames."""
    while True:
        try:
            await asyncio.to_thread(_update_shared_prediction)
        except Exception:
            logging.getLogger(__name__).exception("Predictor clock failed")
        await asyncio.sleep(simulation.SIM_SECONDS_PER_ASSET_HOUR)


@asynccontextmanager
async def _lifespan(_app: FastAPI):
    task = asyncio.create_task(_predictor_clock())
    try:
        yield
    finally:
        task.cancel()
        with suppress(asyncio.CancelledError):
            await task


app = FastAPI(
    title="Wind Turbine Digital Twin Telemetry",
    version="0.1.0",
    description="Synthetic telemetry and explainable health scoring for the VR digital-twin PoC.",
    lifespan=_lifespan,
)

# The operator console is hosted separately from the telemetry API. Keep the
# production frontend explicit, while allowing local development origins to be
# supplied without changing code (comma-separated in CORS_ORIGINS).
cors_origins = {
    "https://final-vrar.vercel.app",
    *filter(None, (origin.strip() for origin in os.environ.get("CORS_ORIGINS", "").split(","))),
}
app.add_middleware(
    CORSMiddleware,
    allow_origins=sorted(cors_origins),
    allow_credentials=False,
    allow_methods=["*"],
    allow_headers=["*"],
)

STATIC_DIR = Path(__file__).parent / "static"
if STATIC_DIR.is_dir():
    app.mount("/static", StaticFiles(directory=STATIC_DIR), name="static")

# The engine samples once per asset-hour. In simulation time that is 0.125 s,
# i.e. 8 ticks per simulated second. Declared here for the wire ``tick`` field.
SAMPLE_RATE_HZ = 1.0 / simulation.SIM_SECONDS_PER_ASSET_HOUR


class ScenarioSelection(BaseModel):
    scenario: str = Field(default="", description="Optional scenario id, mirrors the path id")
    reset_clock: bool = Field(default=True, description="Restart elapsed time at zero")


class SessionCommand(BaseModel):
    """One control command for the shared clock. Every field is optional."""

    scenario: str | None = None
    t: float | None = Field(default=None, ge=0, le=3600)
    playing: bool | None = None
    speed: float | None = Field(default=None, ge=0.1, le=100)
    focus: str | None = Field(
        default=None, description="Component id to focus; empty string clears it"
    )
    reset_t: bool = Field(
        default=True, description="Restart the ramp when the scenario changes"
    )


class AssistantRequest(BaseModel):
    question: str = Field(
        default="What is wrong with the turbine?", description="Operator question in plain language"
    )
    mode: Literal["summary", "procedure"] = Field(
        default="summary", description="summary answers; procedure returns a repair plan"
    )
    t: float | None = Field(
        default=None, description="Scenario time in seconds; defaults to the latest requested tick"
    )
    scenario: str | None = Field(
        default=None, description="Optional scenario id; defaults to the active one"
    )


class ProgressionRequest(BaseModel):
    kind: Literal["ramp", "step", "intermittent", "stepwise"] = "ramp"
    duration_h: float = Field(default=240.0, ge=0.0)
    curve: Literal["linear", "exponential"] = "linear"
    steps: int = Field(default=5, ge=2, le=50)
    settle_h: float | None = Field(default=None, ge=0.0)
    period_h: float | None = Field(default=None, gt=0.0)
    duty: float = Field(default=0.55, gt=0.0, le=1.0)


class InjectionRequest(BaseModel):
    turbine_id: str = Field(default=DEFAULT_TURBINE_ID)
    type: str = Field(..., min_length=1)
    severity: float = Field(default=1.0, ge=0.0, le=1.0)
    onset_asset_h: float | Literal["now"] | None = Field(default="now")
    progression: ProgressionRequest | None = None
    params: dict[str, Any] = Field(default_factory=dict)


class ResetInjectionsRequest(BaseModel):
    turbine_id: str | None = None
    reset_t: bool = False


class ImportScenarioRequest(BaseModel):
    schema_version: int = 1
    scenario: str | None = None
    injections: list[dict[str, Any]]


fleet_registry = FleetRegistry()
state = SessionState()
# The registry exposes the shared predictor engine; every turbine has its own
# engine inside it.
predictor = fleet_registry.predictor
# Scenario and injection changes invalidate the per-tick fleet caches too.
state.on_reset = fleet_registry.reset


def _require_turbine(turbine_id: str | None) -> str:
    target = turbine_id or DEFAULT_TURBINE_ID
    if not fleet_registry.fleet.has_turbine(target):
        raise HTTPException(status_code=404, detail=f"unknown turbine '{target}'")
    return target


def _require_site(site_id: str) -> str:
    if not fleet_registry.fleet.has_site(site_id):
        raise HTTPException(status_code=404, detail=f"unknown site '{site_id}'")
    return site_id


def _update_shared_prediction() -> None:
    """Feed the shared clock through the same seek-safe measured stream."""
    turbine_id = fleet_registry.default_turbine_id
    target = state.scenario
    active_injections = state.injections.for_turbine(turbine_id)
    tick = simulation.tick_index_at(state.current_elapsed())

    def source(index: int) -> Sample:
        return fleet_registry.sample_at_tick(
            turbine_id, index, target, active_injections
        )

    predictor.update(
        source(tick),
        injection_fingerprint=make_injection_fingerprint(
            [inj.to_dict() for inj in active_injections]
        ),
        sample_source=source,
    )


def _sample_for_prognosis(tick_t: float, scenario: str, turbine_id: str) -> Sample:
    """Telemetry stream sampler handed to prognosis; never exposes injections."""
    target = turbine_id or fleet_registry.default_turbine_id
    return fleet_registry.sample_at_tick(
        target,
        simulation.tick_index_at(tick_t),
        scenario,
        state.injections.for_turbine(target),
    )


def frame_at(
    elapsed_s: float,
    scenario: str | None = None,
    turbine_id: str = DEFAULT_TURBINE_ID,
) -> TelemetryFrame:
    target = scenario or state.scenario
    if target not in simulation.SCENARIOS:
        raise HTTPException(status_code=404, detail=f"unknown scenario '{target}'")

    turbine = turbine_id or fleet_registry.default_turbine_id
    frame = fleet_registry.frame_at(
        turbine,
        elapsed_s,
        target,
        state.injections.for_turbine(turbine),
    )
    # Keep the legacy scalar fresh for callers that inspect session state.
    state.last_elapsed_s = frame.elapsed_s
    return frame


def _predictions_for_frame(frame: TelemetryFrame):
    """Return predictor state aligned to exactly the frame's tick and stream."""
    return fleet_registry.predictions_for_frame(
        frame,
        state.injections.for_turbine(frame.turbine_id),
    )


@app.get("/healthz")
def healthz() -> dict[str, str]:
    return {"status": "ok", "scenario": state.scenario}


@app.get("/", include_in_schema=False)
def index() -> FileResponse:
    """Operator console: the same service, seen from a browser."""
    return FileResponse(STATIC_DIR / "index.html")


@app.get("/api/scenarios")
def scenarios() -> dict[str, list[dict[str, object]]]:
    return {
        "scenarios": [
            {
                "id": s.id,
                "label": s.label,
                "description": s.description,
                "healthy_asset": s.healthy_asset,
                "onset_s": s.onset_s,
                "tags": list(s.tags),
            }
            for s in simulation.SCENARIOS.values()
        ]
    }


# -- Phase-4 fleet endpoints -------------------------------------------------


@app.get("/api/sites")
def list_sites() -> dict[str, object]:
    """Sites with turbine counts and ids, for the console selectors."""
    return fleet_registry.fleet.to_dict()


@app.get("/api/sites/{site_id}/turbines")
def list_site_turbines(site_id: str) -> dict[str, object]:
    """Turbines belonging to one site, with their fleet configuration."""
    site = fleet_registry.fleet.site(_require_site(site_id))
    return {
        "site": site.to_dict(),
        "turbines": [turbine.to_dict() for turbine in site.turbines],
    }


@app.get("/api/fleet/risk")
def fleet_risk(site: str | None = None, t: float | None = None) -> dict[str, object]:
    """All turbines ranked worst-first, optionally filtered to one site.

    This endpoint uses the deterministic health trend and the cached predictor
    snapshot; it never replays twenty predictor engines on a single poll.
    """
    if site is not None:
        _require_site(site)
    elapsed = t if t is not None else state.current_elapsed()
    rows = fleet_registry.ranked_risk(
        elapsed,
        state.scenario,
        lambda turbine_id: state.injections.for_turbine(turbine_id),
        site_id=site,
    )
    return {
        "scenario": state.scenario,
        "t": round(elapsed, 2),
        "turbine_count": len(rows),
        "turbines": rows,
    }


@app.get("/api/telemetry")
def telemetry(
    t: float | None = None,
    scenario: str | None = None,
    turbine_id: str = DEFAULT_TURBINE_ID,
) -> JSONResponse:
    """One full frame. Without ``t`` the shared session clock is used.

    ``?t=`` stays an explicit override: the PlayMode suite and the offline replay
    ask for a specific moment and must keep receiving exactly that frame.
    """
    elapsed = t if t is not None else state.current_elapsed()
    frame = frame_at(elapsed, scenario, turbine_id)
    payload = frame.to_dict()
    current = _predictions_for_frame(frame)
    # Only attach a snapshot from the same tick: another client may have
    # requested a different time while this request was being served.
    if all(p.asset_time_h == frame.asset_time_h for p in current.values()):
        payload["predictions"] = [p.to_dict() for p in current.values()]
    return JSONResponse(payload)


@app.get("/api/turbines/{turbine_id}/telemetry")
def turbine_telemetry(
    turbine_id: str,
    t: float | None = None,
    scenario: str | None = None,
) -> JSONResponse:
    """Phase-4 path form of ``/api/telemetry``: the id is in the URL."""
    target = _require_turbine(turbine_id)
    elapsed = t if t is not None else state.current_elapsed()
    frame = frame_at(elapsed, scenario, target)
    payload = frame.to_dict()
    current = _predictions_for_frame(frame)
    if all(p.asset_time_h == frame.asset_time_h for p in current.values()):
        payload["predictions"] = [p.to_dict() for p in current.values()]
    return JSONResponse(payload)


@app.get("/api/components")
def components(
    t: float = 0.0,
    scenario: str | None = None,
    turbine_id: str = DEFAULT_TURBINE_ID,
) -> dict[str, object]:
    frame = frame_at(t, scenario, turbine_id)
    return {
        "turbine_id": frame.turbine_id,
        "tick": frame.tick,
        "asset_time_h": round(frame.asset_time_h, 4),
        "scenario": frame.scenario,
        "plant_health": round(health_mod.plant_health(frame.components), 4),
        "components": [
            {
                "id": c.id,
                "label": c.label,
                "health": round(c.health, 4),
                "state": c.state,
                "reason": health_mod.dominant_reason(c),
            }
            for c in frame.components
        ],
    }


@app.get("/api/fault")
def fault(
    t: float = 0.0,
    scenario: str | None = None,
    turbine_id: str = DEFAULT_TURBINE_ID,
) -> dict[str, object]:
    """Structured fault verdict: the predictive-maintenance hand-off point."""
    frame = frame_at(t, scenario, turbine_id)
    worst = min(frame.components, key=lambda c: c.health, default=None)
    return {
        "turbine_id": frame.turbine_id,
        "scenario": frame.scenario,
        "healthy_asset": frame.healthy_asset,
        "plant_health": round(health_mod.plant_health(frame.components), 4),
        "component": None
        if worst is None
        else {
            "id": worst.id,
            "label": worst.label,
            "health": round(worst.health, 4),
            "state": worst.state,
            "reason": health_mod.dominant_reason(worst),
        },
        "recommendation": recommendation(worst),
    }


@app.post("/api/scenario/{scenario_id}")
def select_scenario(scenario_id: str, selection: ScenarioSelection | None = None) -> dict[str, object]:
    if selection is not None and selection.scenario:
        scenario_id = selection.scenario
    if scenario_id not in simulation.SCENARIOS:
        raise HTTPException(status_code=404, detail=f"unknown scenario '{scenario_id}'")
    reset_clock = selection.reset_clock if selection is not None else True
    state.select(scenario_id, reset_t=reset_clock)
    frame = frame_at(state.current_elapsed(), scenario_id)
    return {
        "turbine_id": frame.turbine_id,
        "scenario": frame.scenario,
        "healthy_asset": frame.healthy_asset,
        "plant_health": round(health_mod.plant_health(frame.components), 4),
        "components": [c.id for c in frame.components],
        "t": round(frame.elapsed_s, 1),
    }


@app.get("/api/session")
def get_session() -> dict[str, object]:
    """The shared scenario, clock and focus command every client should follow."""
    return state.snapshot()


@app.post("/api/session")
def set_session(command: SessionCommand) -> dict[str, object]:
    """Drive the shared clock. Omitted fields are left untouched."""
    if command.scenario is not None:
        if command.scenario not in simulation.SCENARIOS:
            raise HTTPException(
                status_code=404, detail=f"unknown scenario '{command.scenario}'"
            )
        state.select(command.scenario, reset_t=command.reset_t)

    if command.t is not None:
        state.seek(command.t)
    if command.playing is not None:
        state.play(command.playing)
    if command.speed is not None:
        state.set_speed(command.speed)
    if command.focus is not None:
        if command.focus and command.focus not in COMPONENT_IDS:
            raise HTTPException(
                status_code=404, detail=f"unknown component '{command.focus}'"
            )
        state.set_focus(command.focus)

    return state.snapshot()


def _snapshot_payload(turbine_id: str, *, strict: bool = False) -> dict[str, object]:
    """One coherent session/frame/prognosis snapshot for a turbine.

    The frame, the deterministic trend and the predictor snapshot all come from
    the same instant and the same cached tick.
    """
    target = _require_turbine(turbine_id) if strict else (turbine_id or DEFAULT_TURBINE_ID)
    elapsed = state.current_elapsed()
    snapshot = fleet_registry.snapshot_at(
        target,
        elapsed,
        state.scenario,
        state.injections.for_turbine(target),
    )

    session = state.snapshot()
    session["t"] = round(snapshot.frame.elapsed_s, 2)
    state.last_elapsed_s = snapshot.frame.elapsed_s
    return {
        "session": session,
        "frame": snapshot.frame.to_dict(),
        "prognosis": snapshot.prognosis.to_dict(),
        "predictions": {
            component: prediction.to_dict()
            for component, prediction in snapshot.predictions.items()
        },
    }


@app.get("/api/state")
def state_snapshot(turbine_id: str = DEFAULT_TURBINE_ID) -> dict[str, object]:
    """Legacy single-turbine snapshot; defaults to the first fleet turbine."""
    return _snapshot_payload(turbine_id)


@app.get("/api/turbines/{turbine_id}/state")
def turbine_state(turbine_id: str) -> dict[str, object]:
    """Phase-4 path form of ``/api/state`` for one turbine."""
    return _snapshot_payload(turbine_id, strict=True)


@app.get("/api/turbines/{turbine_id}/prognosis")
def turbine_prognosis(
    turbine_id: str,
    t: float | None = None,
    scenario: str | None = None,
) -> dict[str, object]:
    """Predictor prognoses per component for one turbine."""
    target = _require_turbine(turbine_id)
    elapsed = t if t is not None else state.current_elapsed()
    frame = frame_at(elapsed, scenario, target)
    current = _predictions_for_frame(frame)
    return {
        "turbine_id": target,
        "tick": frame.tick,
        "asset_time_h": round(frame.asset_time_h, 4),
        "components": {
            component: prediction.to_dict()
            for component, prediction in current.items()
        },
    }


@app.get("/api/prognosis")
def prognosis(
    t: float | None = None,
    scenario: str | None = None,
    turbine_id: str = DEFAULT_TURBINE_ID,
) -> dict[str, object]:
    """Deterministic trend and remaining-life band per component, no model involved."""
    elapsed = t if t is not None else state.current_elapsed()
    frame = frame_at(elapsed, scenario, turbine_id)
    return prognosis_mod.estimate(
        frame.elapsed_s,
        frame.scenario,
        {c.id: c.health for c in frame.components},
        turbine_id=frame.turbine_id,
        sample_at_t=_sample_for_prognosis,
    ).to_dict()


@app.post("/api/assistant")
def assistant(request: AssistantRequest) -> dict[str, object]:
    """Grounded maintenance copilot: one answer plus whitelisted client actions."""
    elapsed = request.t
    if elapsed is None:
        elapsed = state.current_elapsed()

    frame = frame_at(elapsed, request.scenario)
    estimate = prognosis_mod.estimate(
        frame.elapsed_s,
        frame.scenario,
        {c.id: c.health for c in frame.components},
        turbine_id=frame.turbine_id,
        sample_at_t=_sample_for_prognosis,
    )

    if request.mode == "procedure":
        payload = copilot.ask_procedure(
            request.question, frame, estimate, _predictions_for_frame(frame)
        ).to_dict()
    else:
        payload = copilot.ask(
            request.question, frame, estimate, _predictions_for_frame(frame)
        ).to_dict()

    worst = min(frame.components, key=lambda c: c.health, default=None)
    payload.update(
        {
            "t": round(frame.elapsed_s, 1),
            "scenario": frame.scenario,
            "worst": None
            if worst is None
            else {
                "id": worst.id,
                "label": worst.label,
                "health": round(worst.health, 4),
                "state": worst.state,
            },
        }
    )
    return payload


# -- Scenario Lab injection endpoints ----------------------------------------


@app.get("/api/inject/catalog")
def inject_catalog() -> dict[str, object]:
    """Catalog metadata, signals, and one-click presets for the Scenario Lab UI."""
    return injection_mod.catalog_metadata()


@app.get("/api/inject")
def list_injections(turbine_id: str | None = None) -> dict[str, object]:
    """List active injections (optionally filtered by ``turbine_id``)."""
    return {
        "injections": [inj.to_dict() for inj in state.injections.list(turbine_id)]
    }


@app.post("/api/inject")
def create_injection(request: InjectionRequest) -> dict[str, object]:
    """Validate and register an injection; resolves 'now' to current asset time."""
    turbine_id = _require_turbine(request.turbine_id)
    now_h = simulation.asset_time_hours(state.current_elapsed())
    progression = (
        request.progression.model_dump() if request.progression is not None else None
    )
    try:
        inj = state.injections.add(
            type_id=request.type,
            severity=request.severity,
            onset_asset_h=request.onset_asset_h,
            now_asset_h=now_h,
            progression=progression,
            params=request.params,
            turbine_id=turbine_id,
        )
    except ValueError as exc:
        raise HTTPException(status_code=422, detail=str(exc)) from exc

    state.clear_health_cache()
    predictor.invalidate(turbine_id)
    return inj.to_dict()


@app.post("/api/inject/reset")
def reset_injections(
    request: ResetInjectionsRequest | None = None,
) -> dict[str, object]:
    """Clear active injections and return the simulation to clean nominal."""
    turbine_id = request.turbine_id if request is not None else None
    if turbine_id is not None:
        turbine_id = _require_turbine(turbine_id)
    reset_t = request.reset_t if request is not None else False
    state.injections.clear(turbine_id)
    predictor.invalidate(turbine_id)
    if turbine_id is None:
        state.select("nominal", reset_t=reset_t)
    else:
        state.clear_health_cache()
    return {
        "scenario": state.scenario,
        "injections": [inj.to_dict() for inj in state.injections.list()],
    }


@app.get("/api/inject/export")
def export_injections() -> dict[str, object]:
    """Export the active scenario and injections as reproducible JSON."""
    return state.injections.export_payload(state.scenario)


@app.post("/api/inject/import")
def import_injections(request: ImportScenarioRequest) -> dict[str, object]:
    """Validate and load an exported scenario JSON into session state."""
    if request.scenario is not None and request.scenario not in simulation.SCENARIOS:
        raise HTTPException(
            status_code=422, detail=f"unknown scenario '{request.scenario}'"
        )
    for raw in request.injections:
        if isinstance(raw, dict) and raw.get("turbine_id") is not None:
            target = _require_turbine(str(raw["turbine_id"]))
            raw["turbine_id"] = target
    now_h = simulation.asset_time_hours(state.current_elapsed())
    try:
        imported = state.injections.import_payload(
            {
                "schema_version": request.schema_version,
                "scenario": request.scenario,
                "injections": request.injections,
            },
            now_asset_h=now_h,
        )
    except ValueError as exc:
        raise HTTPException(status_code=422, detail=str(exc)) from exc

    if request.scenario is not None:
        state.select(request.scenario, reset_t=False)
    else:
        state.clear_health_cache()
    predictor.invalidate()
    return {
        "scenario": state.scenario,
        "injections": [inj.to_dict() for inj in imported],
    }


@app.delete("/api/inject/{injection_id}")
def delete_injection(injection_id: str) -> dict[str, object]:
    """Remove a single active injection by id."""
    if not state.injections.remove(injection_id):
        raise HTTPException(
            status_code=404, detail=f"unknown injection '{injection_id}'"
        )
    state.clear_health_cache()
    predictor.invalidate()
    return {
        "deleted": injection_id,
        "injections": [inj.to_dict() for inj in state.injections.list()],
    }


# -- Phase-2 predictor endpoints --------------------------------------------


@app.get("/api/predictions")
def predictions(turbine_id: str = DEFAULT_TURBINE_ID) -> dict[str, object]:
    """Current predictor prognoses per component for the given turbine."""
    target = turbine_id or DEFAULT_TURBINE_ID
    frame = frame_at(state.current_elapsed(), state.scenario, target)
    current = _predictions_for_frame(frame)
    return {
        "turbine_id": target,
        "components": {comp: prog.to_dict() for comp, prog in current.items()},
    }


@app.get("/api/events/log")
def events_log(
    turbine_id: str = DEFAULT_TURBINE_ID, site: str | None = None
) -> dict[str, object]:
    """Full event history for one turbine, or every turbine at a site."""
    if site is not None:
        site_id = _require_site(site)
        turbine_ids = sorted(fleet_registry.fleet.turbine_ids_for_site(site_id))
        events = [
            {"turbine_id": tid, **event}
            for tid in turbine_ids
            for event in predictor.event_history(tid)
        ]
        events.sort(key=lambda event: event.get("asset_time", 0.0))
        return {
            "site_id": site_id,
            "turbine_ids": turbine_ids,
            "events": events,
        }

    target = turbine_id or DEFAULT_TURBINE_ID
    return {
        "turbine_id": target,
        "events": predictor.event_history(target),
    }


@app.get("/api/events")
async def events_sse(
    turbine_id: str | None = None, site: str | None = None
) -> StreamingResponse:
    """Server-Sent Events stream of predictor alert events.

    Clients subscribe with ``EventSource('/api/events')``.  Filter with
    ``?turbine_id=T3`` or ``?site=site-b``; with neither, the legacy default
    turbine is used.  Each new event is emitted once as a JSON payload.
    ``: keepalive`` comments keep idle proxies from closing the connection.
    """
    if site is not None:
        site_id = _require_site(site)
        subscriber_kwargs: dict[str, object] = {
            "turbine_id": None,
            "turbine_ids": fleet_registry.fleet.turbine_ids_for_site(site_id),
        }
    else:
        subscriber_kwargs = {
            "turbine_id": turbine_id or DEFAULT_TURBINE_ID,
        }

    def _next(timeout: float):
        try:
            return alerts.get(timeout=timeout)
        except queue.Empty:
            return None

    async def _generator():
        nonlocal alerts
        alerts = predictor.subscribe(**subscriber_kwargs)
        try:
            yield ": connected\n\n"
            while True:
                alert = await asyncio.to_thread(_next, 15.0)
                if alert is None:
                    yield ": keepalive\n\n"
                    continue
                payload = {"turbine_id": alert.turbine_id, **alert.event}
                yield f"data: {json.dumps(payload)}\n\n"
        finally:
            predictor.unsubscribe(alerts)

    alerts = None
    return StreamingResponse(
        _generator(),
        media_type="text/event-stream",
        headers={
            "Cache-Control": "no-cache",
            "X-Accel-Buffering": "no",
        },
    )


def recommendation(worst) -> str:
    return health_mod.maintenance_recommendation(worst)
