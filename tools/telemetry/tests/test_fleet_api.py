"""HTTP contract for the Phase 4 fleet endpoints and legacy compatibility."""

from __future__ import annotations

import pytest
from fastapi.testclient import TestClient

from telemetry.main import app, state

client = TestClient(app)


@pytest.fixture(autouse=True)
def _reset_state():
    state.play(False)
    state.select("nominal")
    state.seek(0.0)
    state.injections.clear()
    yield
    state.injections.clear()
    state.select("nominal")
    state.play(True)


def _frame(turbine_id: str, t: float = 90.0) -> dict:
    response = client.get(f"/api/turbines/{turbine_id}/telemetry", params={"t": t})
    assert response.status_code == 200
    return response.json()


def _signal(frame: dict, signal_id: str) -> float:
    return next(item for item in frame["signals"] if item["id"] == signal_id)["measured"]


def test_sites_list_reports_counts_and_ids() -> None:
    payload = client.get("/api/sites").json()

    assert len(payload["sites"]) == 3
    for site in payload["sites"]:
        assert site["turbine_count"] == len(site["turbine_ids"])
        assert 4 <= site["turbine_count"] <= 8
        assert {"id", "name", "lat", "lon", "biome", "terrain_seed", "wind_dir"} <= set(site)


def test_site_turbines_include_the_phase_four_fields() -> None:
    payload = client.get("/api/sites/site-b/turbines").json()

    assert payload["site"]["id"] == "site-b"
    assert "T3" in [turbine["id"] for turbine in payload["turbines"]]
    turbine = next(item for item in payload["turbines"] if item["id"] == "T3")
    assert {"id", "site_id", "position", "seed", "age", "rated_power", "noise_level"} <= set(
        turbine
    )
    assert turbine["site_id"] == "site-b"


def test_unknown_site_and_turbine_are_404() -> None:
    assert client.get("/api/sites/site-z/turbines").status_code == 404
    assert client.get("/api/turbines/T99/state").status_code == 404
    assert client.get("/api/turbines/T99/telemetry").status_code == 404
    assert client.get("/api/turbines/T99/prognosis").status_code == 404


def test_turbine_state_has_the_same_coherent_shape_as_the_legacy_snapshot() -> None:
    state.seek(60.0)

    payload = client.get("/api/turbines/T3/state").json()

    assert set(payload) == {"session", "frame", "prognosis", "predictions"}
    assert payload["frame"]["turbine_id"] == "T3"
    assert payload["session"]["t"] == payload["frame"]["elapsed_s"] == 60.0
    assert payload["prognosis"]["turbine_id"] == "T3"
    assert payload["predictions"]


def test_turbine_telemetry_and_prognosis_are_path_scoped() -> None:
    frame = _frame("T3")

    assert frame["turbine_id"] == "T3"
    assert frame["tick"] == 720
    assert frame.get("predictions")

    prognosis = client.get("/api/turbines/T3/prognosis").json()
    assert prognosis["turbine_id"] == "T3"
    assert set(prognosis["components"]) == {
        "gearbox",
        "generator",
        "main_bearing",
        "pitch_system",
        "blade_set",
    }


def test_fleet_risk_is_ranked_worst_first_and_site_filterable() -> None:
    state.seek(90.0)

    whole_fleet = client.get("/api/fleet/risk").json()
    site_b = client.get("/api/fleet/risk", params={"site": "site-b"}).json()

    assert whole_fleet["turbine_count"] == 20
    assert site_b["turbine_count"] == 6
    assert {row["site_id"] for row in site_b["turbines"]} == {"site-b"}

    healths = [row["health"] for row in whole_fleet["turbines"]]
    assert healths == sorted(healths)
    for row in whole_fleet["turbines"]:
        assert {"rank", "turbine_id", "health", "worst_component", "ttf_band", "active_events"} <= set(row)


def test_injecting_into_t3_changes_only_t3_and_reorders_the_fleet() -> None:
    state.seek(90.0)

    t3_before = _frame("T3")
    t8_before = _frame("T8")
    before = client.get("/api/fleet/risk", params={"site": "site-b"}).json()["turbines"]
    assert before[0]["turbine_id"] != "T3"

    response = client.post(
        "/api/inject",
        json={
            "turbine_id": "T3",
            "type": "gearbox_bearing_wear",
            "severity": 1.0,
            "onset_asset_h": 0.0,
            "progression": {"kind": "ramp", "duration_h": 240.0},
        },
    )
    assert response.status_code == 200
    assert response.json()["turbine_id"] == "T3"

    t3_after = _frame("T3")
    t8_after = _frame("T8")
    after = client.get("/api/fleet/risk", params={"site": "site-b"}).json()["turbines"]

    assert _signal(t3_after, "gearbox_temp_c") > _signal(t3_before, "gearbox_temp_c")
    assert _signal(t3_after, "active_power_kw") < _signal(t3_before, "active_power_kw")
    assert _signal(t8_after, "gearbox_temp_c") == pytest.approx(
        _signal(t8_before, "gearbox_temp_c")
    )
    assert after[0]["turbine_id"] == "T3"
    assert after[0]["worst_component"]["id"] == "gearbox"
    assert after[0]["health"] < min(row["health"] for row in before)


def test_injection_for_an_unknown_turbine_is_404() -> None:
    response = client.post(
        "/api/inject",
        json={"turbine_id": "T99", "type": "lightning"},
    )
    assert response.status_code == 404


def test_telemetry_predictions_are_per_turbine() -> None:
    state.seek(90.0)
    client.post(
        "/api/inject",
        json={
            "turbine_id": "T3",
            "type": "gearbox_bearing_wear",
            "severity": 1.0,
            "onset_asset_h": 0.0,
        },
    )

    t3 = _frame("T3")
    t8 = _frame("T8")
    t3_gearbox = next(item for item in t3["predictions"] if item["component"] == "gearbox")
    t8_gearbox = next(item for item in t8["predictions"] if item["component"] == "gearbox")

    assert t3_gearbox["health"] < t8_gearbox["health"]
    assert t3["turbine_id"] != t8["turbine_id"]


def test_legacy_endpoints_still_return_t1_data() -> None:
    state.seek(90.0)

    legacy = client.get("/api/telemetry", params={"t": 90.0}).json()
    first = _frame("T1")
    legacy_state = client.get("/api/state").json()

    assert legacy["turbine_id"] == "T1"
    assert legacy["signals"] == first["signals"]
    assert legacy_state["frame"]["turbine_id"] == "T1"
    assert client.get("/api/predictions").json()["turbine_id"] == "T1"
    assert client.get("/api/events/log").json()["turbine_id"] == "T1"


def test_event_log_can_be_filtered_by_site() -> None:
    payload = client.get("/api/events/log", params={"site": "site-b"}).json()

    assert payload["site_id"] == "site-b"
    assert payload["turbine_ids"] == sorted(payload["turbine_ids"])
    assert {"T3", "T8"} <= set(payload["turbine_ids"])
    assert isinstance(payload["events"], list)
