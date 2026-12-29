"""Regression coverage for long-running demos, concurrent polling and lab input."""
from __future__ import annotations

from concurrent.futures import ThreadPoolExecutor

import pytest
from fastapi.testclient import TestClient

from telemetry import simulation
from telemetry.main import app, state, fleet_registry, predictor
from telemetry.predictor.engine import PredictorEngine
from telemetry.predictor.registry import PredictorRegistry
from telemetry.session import SessionState, MAX_ELAPSED_S
from telemetry.injection.state import build_injection

client = TestClient(app, raise_server_exceptions=False)


@pytest.fixture(autouse=True)
def clean_session():
    state.injections.clear()
    state.select("nominal")
    state.play(False)
    state.set_speed(1.0)
    yield
    state.injections.clear()
    state.select("nominal")
    state.play(False)
    state.set_speed(1.0)


def test_idle_clock_resumes_without_a_jump_and_never_exceeds_horizon():
    now = [0.0]
    clock = SessionState(now=lambda: now[0], idle_timeout=30)
    now[0] = 10000
    assert clock.current_elapsed() == 30
    clock.touch()
    assert clock.current_elapsed() == 30
    now[0] += 2
    assert clock.current_elapsed() == 32
    clock.seek(MAX_ELAPSED_S - 1)
    now[0] += 5
    assert clock.current_elapsed() == MAX_ELAPSED_S
    assert clock.snapshot()["playing"] is False


@pytest.mark.parametrize("path", ["/api/telemetry", "/api/turbines/T3/telemetry",
    "/api/prognosis", "/api/turbines/T3/prognosis", "/api/fleet/risk",
    "/api/components", "/api/fault"])
@pytest.mark.parametrize("value", ["nan", "inf", "-1", "3601"])
def test_explicit_time_must_be_bounded_and_finite(path, value):
    assert client.get(path, params={"t": value}).status_code == 422


def test_invalid_lab_payload_does_not_mutate_active_injections():
    assert client.post("/api/inject", json={"type": "lightning"}).status_code == 200
    original = client.get("/api/inject/export").json()
    for raw in [
        '{"type":"sensor_stuck","params":{"signal":"gearbox_temp_c","held_value":NaN}}',
        '{"type":"sensor_stuck","onset_asset_h":1e99}',
        '{"type":"lightning","progression":{"duration_h":Infinity}}',
        '{"type":"sensor_dropout","progression":{"kind":"intermittent","period_h":1e-300}}',
    ]:
        assert client.post("/api/inject", content=raw,
                           headers={"Content-Type": "application/json"}).status_code == 422
    bad_import = {"injections": [{"type":"sensor_stuck", "params": "bad"}]}
    assert client.post("/api/inject/import", json=bad_import).status_code == 422
    assert client.get("/api/inject/export").json() == original
    assert client.get("/healthz").status_code == 200
    assert client.get("/api/state").status_code == 200


def test_predictor_replay_retains_only_current_and_matches_full_engine():
    fault = build_injection(type_id="gearbox_bearing_wear", severity=0.4, onset_asset_h=0)
    def source(tick):
        return simulation.sample_at_tick(tick, scenario="nominal", injections=[fault])
    full = PredictorEngine("T1")
    for tick in range(450):
        expected = full.update(source(tick))
    registry = PredictorRegistry()
    actual = registry.update(source(449), sample_source=source)
    assert actual == expected
    assert registry.event_history() == full.event_history()
    assert len(registry._cache["T1"]) == 1
    registry.update(source(500), sample_source=source)
    assert len(registry._cache["T1"]) == 1


def test_now_injection_reuses_unchanged_prefix_and_isolates_other_turbines():
    state.seek(30)
    assert client.get("/api/turbines/T3/state").status_code == 200
    assert client.get("/api/turbines/T8/state").status_code == 200
    unaffected = predictor.current("T8")
    state.seek(32)
    created = client.post("/api/inject", json={"turbine_id":"T3",
        "type":"gearbox_bearing_wear","onset_asset_h":"now"}).json()
    assert created["onset_asset_h"] == 256
    assert predictor.current("T8") == unaffected
    assert predictor.current("T3")
    state.seek(60)
    actual = client.get("/api/turbines/T3/state").json()["predictions"]
    predictor.invalidate("T3")
    fleet_registry.reset("T3")
    expected = client.get("/api/turbines/T3/state").json()["predictions"]
    assert actual == expected


def test_console_presets_and_unity_polling():
    catalogue = client.get("/api/inject/catalog").json()
    for preset in catalogue["presets"]:
        assert client.post("/api/inject/reset", json={"turbine_id":"T3",
            "reset_t":True}).status_code == 200
        assert client.post("/api/session", json={"scenario":preset["scenario"],
            "playing":False,"t":15,"speed":preset["speed"]}).status_code == 200
        for injection in preset["injections"]:
            assert client.post("/api/inject", json={**injection,"turbine_id":"T3"}).status_code == 200
        state.seek(45)
        # Emulate Unity WebGL's selected and nearby requests plus the console.
        paths = ["/api/turbines/T3/state", "/api/turbines/T8/state",
                 "/api/telemetry?turbine_id=T3", "/api/fleet/risk", "/api/inject",
                 "/healthz"]
        with ThreadPoolExecutor(max_workers=6) as pool:
            results = list(pool.map(client.get, paths))
        assert all(result.status_code == 200 for result in results), [
            (path, response.status_code) for path,response in zip(paths,results)]
        data = results[0].json()
        assert data["frame"]["turbine_id"] == "T3"
        assert data["session"]["t"] == data["frame"]["elapsed_s"] == 45
        assert set(data["predictions"]) == {"gearbox","generator","main_bearing","pitch_system","blade_set"}
        assert results[3].json()["turbine_count"] == 20
        assert client.get("/api/events/log?turbine_id=T3").status_code == 200
    assert client.post("/api/inject/reset", json={"reset_t":True}).status_code == 200
    assert client.get("/api/inject").json()["injections"] == []


def test_vercel_origin_is_allowed_without_unity_changes():
    origin = "https://final-vrar.vercel.app"
    preflight = client.options("/api/turbines/T3/state", headers={
        "Origin": origin, "Access-Control-Request-Method": "GET"})
    assert preflight.status_code == 200
    assert preflight.headers["access-control-allow-origin"] == origin
    response = client.get("/api/turbines/T3/state", headers={"Origin": origin})
    assert response.status_code == 200
    assert response.headers["access-control-allow-origin"] == origin


def test_every_catalogued_injection_returns_valid_frames():
    """All user-visible single fault, weather and sensor choices."""
    catalogue = client.get("/api/inject/catalog").json()
    for entry in catalogue["entries"]:
        client.post("/api/inject/reset", json={"reset_t": True}).raise_for_status()
        client.post("/api/session", json={"playing": False, "t": 0}).raise_for_status()
        payload = {"type": entry["id"], "turbine_id": "T3", "severity": 1.0,
                   "onset_asset_h": 0}
        created = client.post("/api/inject", json=payload)
        assert created.status_code == 200, (entry["id"], created.text)
        client.post("/api/session", json={"playing": False, "t": 30}).raise_for_status()
        frame = client.get("/api/turbines/T3/state")
        assert frame.status_code == 200, (entry["id"], frame.text)
        assert frame.json()["frame"]["turbine_id"] == "T3"
        risk = client.get("/api/fleet/risk", params={"site": "site-b"})
        assert risk.status_code == 200, (entry["id"], risk.text)
    client.post("/api/inject/reset", json={"reset_t": True}).raise_for_status()
