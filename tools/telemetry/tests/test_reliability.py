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


# Expected fault signatures independent of catalogue effects. Same turbine,
# same clock, nominal versus injected; this tests real changes, not just 200s.
EXPECTED_SIGNAL = {
    "gearbox_bearing_wear": ("gearbox_vibration_mm_s", 1),
    "generator_cooling_loss": ("generator_winding_temp_c", 1),
    "pitch_drift": ("pitch_angle_deg", 1),
    "blade_imbalance": ("rotor_imbalance_index", 1),
    "lubrication_degradation": ("gearbox_vibration_mm_s", 1),
    "main_bearing_wear": ("nacelle_vibration_mm_s", 1),
    "lightning": ("generator_winding_temp_c", 1),
    "converter_trip": ("active_power_kw", -1),
    "storm_overspeed": ("rotor_rpm", 1),
    "bird_strike": ("rotor_imbalance_index", 1),
    "pitch_seizure": ("pitch_position_error_deg", 1),
    "extreme_weather": ("ambient_temp_c", 1),
    "high_wind": ("wind_speed_ms", 1),
    "cold_snap": ("ambient_temp_c", -1),
    "sensor_stuck": ("gearbox_temp_c", 0),
    "sensor_dropout": ("gearbox_temp_c", -1),
    "sensor_noise_burst": ("gearbox_vibration_mm_s", 0),
    "sensor_bias_drift": ("gearbox_temp_c", 1),
}


def test_every_catalogued_injection_changes_the_expected_unity_payload():
    """Exercise the exact state endpoint polled by the Unity fleet client."""
    catalogue = client.get("/api/inject/catalog").json()
    assert {entry["id"] for entry in catalogue["entries"]} == set(EXPECTED_SIGNAL)
    for entry in catalogue["entries"]:
        typ = entry["id"]
        # Intermittent effects always start in their on slot. Gradual effects
        # need enough simulated asset-hours to reach full severity.
        t = 0 if typ in ("sensor_dropout", "sensor_noise_burst") else 45
        client.post("/api/inject/reset", json={"reset_t": True}).raise_for_status()
        client.post("/api/session", json={"playing": False, "t": t}).raise_for_status()
        before = client.get("/api/turbines/T3/state").json()["frame"]
        created = client.post("/api/inject", json={
            "type": typ, "turbine_id": "T3", "severity": 1.0, "onset_asset_h": 0,
        })
        assert created.status_code == 200, (typ, created.text)
        response = client.get("/api/turbines/T3/state")
        assert response.status_code == 200, (typ, response.text)
        data = response.json()
        after = data["frame"]
        baseline = {item["id"]: item for item in before["signals"]}
        injected = {item["id"]: item for item in after["signals"]}
        signal, direction = EXPECTED_SIGNAL[typ]
        delta = injected[signal]["value"] - baseline[signal]["value"]
        if typ == "sensor_noise_burst" and delta == 0:
            # Noise is seeded by the random injection ID. A zero at the first
            # rounded sample is legitimate; the next samples are still on.
            client.post("/api/session", json={"playing":False, "t":0.125}).raise_for_status()
            noisy = client.get("/api/turbines/T3/state").json()["frame"]
            sample = next(item for item in noisy["signals"] if item["id"] == signal)
            assert sample["measured"] != sample["true"], typ
            client.post("/api/session", json={"playing":False, "t":t}).raise_for_status()
        elif direction:
            assert delta * direction > 0, (typ, delta)
        else:
            assert abs(delta) > 0, (typ, delta)

        assert after["turbine_id"] == "T3"
        assert {item["component"]:item for item in after["predictions"]} == data["predictions"]
        assert all(item["asset_time_h"] == after["asset_time_h"] for item in after["predictions"])
        assert {"rotor_angle_deg", "rotor_imbalance_index", "pitch_angle_deg",
                "gearbox_vibration_mm_s", "nacelle_vibration_mm_s",
                "generator_winding_temp_c", "pitch_position_error_deg"} <= set(injected)
        assert after["environment"]["rotor_rpm"] == pytest.approx(
            injected["rotor_rpm"]["value"], abs=0.001)
        target = entry["target_component"]
        if target:
            b = next(item["health"] for item in before["components"] if item["id"] == target)
            a = next(item["health"] for item in after["components"] if item["id"] == target)
            assert a < b and not after["healthy_asset"], (typ, a, b)
        elif entry["category"] == "sensor":
            assert after["healthy_asset"]
            assert all(injected[key]["true"] == baseline[key]["true"] for key in baseline), typ
        else:
            # Weather is a change in inputs, not necessarily physical damage.
            assert after["healthy_asset"]
        risk = client.get("/api/fleet/risk", params={"site": "site-b"})
        assert risk.status_code == 200, (typ, risk.text)
    client.post("/api/inject/reset", json={"reset_t": True}).raise_for_status()
