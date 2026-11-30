"""Phase 4 fleet data, deterministic per-turbine simulation and isolation."""

from __future__ import annotations

import math

import pytest

from telemetry.fleet import Fleet, FleetRegistry, UnknownSiteError, UnknownTurbineError
from telemetry.injection.state import InjectionStore


@pytest.fixture()
def registry() -> FleetRegistry:
    return FleetRegistry()


def test_sites_file_contains_three_sites_and_about_twenty_turbines() -> None:
    fleet = Fleet.load()

    assert len(fleet.sites) == 3
    assert len(fleet.turbines) == 20
    assert fleet.default_turbine_id == "T1"
    assert all(4 <= site.turbine_count <= 8 for site in fleet.sites)
    assert len({turbine.id for turbine in fleet.turbines}) == 20


def test_first_turbine_is_at_the_reference_position() -> None:
    fleet = Fleet.load()
    first = fleet.turbine(fleet.default_turbine_id)

    assert first.position == (0.0, 0.0)
    assert first.seed == 1
    assert first.noise_level == 1.0


def test_site_and_turbine_lookups_are_strict() -> None:
    fleet = Fleet.load()

    with pytest.raises(UnknownSiteError):
        fleet.site("site-z")
    with pytest.raises(UnknownTurbineError):
        fleet.turbine("T99")

    assert fleet.site_for_turbine("T3").id == "site-b"


def test_per_turbine_sampling_is_deterministic(registry: FleetRegistry) -> None:
    first = registry.sample_at_tick("T3", 500, "gearbox_degradation")
    second = registry.sample_at_tick("T3", 500, "gearbox_degradation")

    assert first.true == second.true
    assert first.measured == second.measured


def test_turbines_in_the_same_site_see_different_data(registry: FleetRegistry) -> None:
    a = registry.sample_at_tick("T3", 500, "nominal")
    b = registry.sample_at_tick("T8", 500, "nominal")

    assert a.turbine_id == "T3"
    assert b.turbine_id == "T8"
    assert a.measured != b.measured
    assert a.measured["wind_speed_ms"] != pytest.approx(b.measured["wind_speed_ms"])


def test_wind_position_bias_is_small(registry: FleetRegistry) -> None:
    for turbine in registry.fleet.turbines:
        offset = registry.simulator(turbine.id).wind_offset_ms
        assert math.isfinite(offset)
        assert abs(offset) <= 0.5


def _fault_injection(store: InjectionStore, turbine_id: str):
    return store.add(
        type_id="gearbox_bearing_wear",
        severity=1.0,
        onset_asset_h=0.0,
        now_asset_h=0.0,
        progression={"kind": "ramp", "duration_h": 240.0},
        turbine_id=turbine_id,
    )


def test_injecting_into_t3_changes_only_t3_telemetry(registry: FleetRegistry) -> None:
    store = InjectionStore()
    _fault_injection(store, "T3")

    t3_before = registry.frame_at("T3", 30.0, "nominal", ())
    t8_before = registry.frame_at("T8", 30.0, "nominal", ())

    t3_after = registry.frame_at(
        "T3", 90.0, "nominal", store.for_turbine("T3")
    )
    t8_after = registry.frame_at(
        "T8", 90.0, "nominal", store.for_turbine("T8")
    )

    t3_before_temp = next(
        signal.true_value for signal in t3_before.signals if signal.id == "gearbox_temp_c"
    )
    t3_after_temp = next(
        signal.true_value for signal in t3_after.signals if signal.id == "gearbox_temp_c"
    )
    t8_before_temp = next(
        signal.true_value for signal in t8_before.signals if signal.id == "gearbox_temp_c"
    )
    t8_after_temp = next(
        signal.true_value for signal in t8_after.signals if signal.id == "gearbox_temp_c"
    )

    assert t3_after_temp > t3_before_temp
    assert t8_after_temp == pytest.approx(
        registry.sample_at_tick("T8", 720, "nominal").measured["gearbox_temp_c"]
    )
    assert t8_before_temp != t8_after_temp  # the turbine itself evolves with time


def test_injecting_into_t3_changes_only_t3_prognosis(registry: FleetRegistry) -> None:
    store = InjectionStore()
    _fault_injection(store, "T3")

    t3_frame = registry.frame_at("T3", 90.0, "nominal", store.for_turbine("T3"))
    t8_frame = registry.frame_at("T8", 90.0, "nominal", store.for_turbine("T8"))

    t3_predictions = registry.predictions_for_frame(
        t3_frame, store.for_turbine("T3")
    )
    t8_predictions = registry.predictions_for_frame(
        t8_frame, store.for_turbine("T8")
    )

    assert t3_predictions["gearbox"].health < 0.75
    assert t8_predictions["gearbox"].health > 0.9


def test_fleet_ranking_reorders_after_an_injection(registry: FleetRegistry) -> None:
    store = InjectionStore()

    before = registry.ranked_risk(
        90.0,
        "nominal",
        lambda turbine_id: store.for_turbine(turbine_id),
        site_id="site-b",
    )
    assert before[0]["turbine_id"] != "T3"

    _fault_injection(store, "T3")

    after = registry.ranked_risk(
        90.0,
        "nominal",
        lambda turbine_id: store.for_turbine(turbine_id),
        site_id="site-b",
    )
    assert after[0]["turbine_id"] == "T3"
    assert after[0]["worst_component"]["id"] == "gearbox"
    assert after[0]["health"] < min(row["health"] for row in before)
    assert after[0]["rank"] == 1


def test_risk_rows_carry_the_issue_fields(registry: FleetRegistry) -> None:
    rows = registry.ranked_risk(
        90.0,
        "nominal",
        lambda turbine_id: (),
        site_id="site-b",
    )

    assert len(rows) == 6
    for row in rows:
        assert {"turbine_id", "site_id", "health", "worst_component", "ttf_band", "active_events"} <= set(row)
        assert 0.0 <= row["health"] <= 1.0
        assert row["worst_component"]["id"]


def test_unknown_turbine_still_uses_the_legacy_configuration(registry: FleetRegistry) -> None:
    """Old clients sent arbitrary ids; keep them working during Phase 5."""
    legacy = registry.sample_at_tick("T-new", 100, "nominal")
    default = registry.sample_at_tick("T1", 100, "nominal")

    assert legacy.turbine_id == "T-new"
    assert legacy.true == default.true


def test_cache_reuses_the_same_tick(registry: FleetRegistry) -> None:
    first = registry.frame_at("T3", 90.0, "nominal", ())
    second = registry.frame_at("T3", 90.0, "nominal", ())

    assert second is first
