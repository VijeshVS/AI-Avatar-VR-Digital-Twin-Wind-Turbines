"""Per-turbine simulator and predictor registry with tick-level caching.

Why a registry rather than a module-level function
--------------------------------------------------
Every turbine has its own noise seed, sensor-noise level and wind offset, so two
machines in the same site never share a time series. It also has its own
predictor engine (owned by :class:`PredictorRegistry`) and its own health trend
history, so injecting a fault into T3 cannot disturb T4.

Scale
-----
Requests are lazy: a turbine is only simulated when an endpoint asks for it. The
result is cached per ``(scenario, injection fingerprint, tick)`` and reused by
the fleet ranking, the console and the detail endpoints. A poll at the same tick
therefore costs a dictionary lookup, not twenty simulations and twenty predictor
replays.
"""

from __future__ import annotations

import math
import threading
from collections import OrderedDict
from collections.abc import Callable, Sequence
from dataclasses import dataclass
from typing import Any

from .. import health as health_mod
from .. import prognosis as prognosis_mod
from .. import simulation
from ..injection.engine import has_physical_fault
from ..injection.models import Injection
from ..models import ComponentHealth, Sample, SCHEMA_VERSION, TelemetryFrame
from ..predictor.models import ComponentPrognosis
from ..predictor.registry import (
    PredictorRegistry,
    make_injection_fingerprint,
)
from .models import Fleet, Site, Turbine

CacheKey = tuple[str, str, int]
SampleCallback = Callable[[float, str, str], Sample]


class TurbineSimulator:
    """The simulator configuration for one turbine.

    The physics lives in :mod:`telemetry.simulation`; this wrapper only supplies
    the machine-specific parameters, so there is exactly one simulator instance
    per turbine and no hidden global state.
    """

    def __init__(self, site: Site, turbine: Turbine) -> None:
        self.site = site
        self.turbine = turbine
        self.wind_offset_ms = self._wind_offset()

    def _wind_offset(self) -> float:
        """Small, deterministic wind bias from the turbine's position.

        The first turbine of each site sits at the reference mast ``(0, 0)`` and
        therefore gets exactly zero offset, which keeps the legacy T1 recording
        unchanged.
        """
        x, y = self.turbine.position
        phase = 0.37 * self.site.terrain_seed
        raw = 0.18 * math.sin(0.0021 * (x + 0.7 * y) + phase)
        reference = 0.18 * math.sin(phase)
        return raw - reference

    @property
    def turbine_id(self) -> str:
        return self.turbine.id

    @property
    def seed(self) -> int:
        return self.turbine.seed

    @property
    def noise_level(self) -> float:
        return self.turbine.noise_level

    def sample_at_tick(
        self,
        tick: int,
        scenario: str,
        injections: Sequence[Injection] = (),
    ) -> Sample:
        return simulation.sample_at_tick(
            tick,
            scenario=scenario,
            turbine_id=self.turbine.id,
            turbine_seed=self.seed,
            injections=injections,
            noise_scale=self.noise_level,
            wind_offset_ms=self.wind_offset_ms,
        )

    def sample_at(
        self,
        elapsed_s: float,
        scenario: str,
        injections: Sequence[Injection] = (),
    ) -> Sample:
        return self.sample_at_tick(
            simulation.tick_index_at(elapsed_s), scenario, injections
        )


@dataclass(frozen=True)
class TurbineSnapshot:
    """Everything a detail endpoint needs for one turbine at one tick."""

    frame: TelemetryFrame
    prognosis: prognosis_mod.PlantPrognosis
    predictions: dict[str, ComponentPrognosis]


class FleetRegistry:
    """Owns simulators, per-turbine caches and the shared predictor registry."""

    def __init__(
        self,
        fleet: Fleet | None = None,
        predictor: PredictorRegistry | None = None,
        *,
        max_cache_entries: int = 32,
    ) -> None:
        self.fleet = fleet or Fleet.load()
        self.predictor = predictor or PredictorRegistry()
        self._simulators = {
            turbine.id: TurbineSimulator(self.fleet.site_for_turbine(turbine.id), turbine)
            for turbine in self.fleet.turbines
        }
        self._max_cache_entries = max(1, int(max_cache_entries))
        self._lock = threading.RLock()

        self._frames: dict[str, OrderedDict[CacheKey, tuple[TelemetryFrame, Sample]]] = {}
        self._snapshots: dict[str, OrderedDict[CacheKey, TurbineSnapshot]] = {}
        self._risks: dict[str, OrderedDict[CacheKey, dict[str, Any]]] = {}

        self._last_elapsed: dict[str, float] = {}
        self._previous_health: dict[tuple[str, str], float] = {}
        self._smoothed_health: dict[tuple[str, str], float] = {}

    # -- identity ----------------------------------------------------------

    @property
    def default_turbine_id(self) -> str:
        return self.fleet.default_turbine_id

    def can_simulate(self, turbine_id: str) -> bool:
        # Older clients may use an ad-hoc turbine identity. Cap the number of
        # long-lived ad-hoc caches without changing the normal fleet contract.
        with self._lock:
            return turbine_id in self._simulators or (
                0 < len(turbine_id) <= 64
                and len(self._simulators) < len(self.fleet.turbines) + 8
            )

    def simulator(self, turbine_id: str) -> TurbineSimulator:
        simulator = self._simulators.get(turbine_id)
        if simulator is not None:
            return simulator

        # Legacy compatibility: before Phase 4 any turbine id was accepted and
        # simulated with the default single-machine configuration. Keep that
        # behaviour for old clients, while the fleet metadata endpoints remain
        # strict about ids that actually exist in sites.json.
        turbine = Turbine(
            id=turbine_id,
            site_id="",
            position=(0.0, 0.0),
            seed=1,
            age=0.0,
            rated_power=3600.0,
            noise_level=1.0,
        )
        site = Site(
            id="",
            name="ad-hoc",
            lat=0.0,
            lon=0.0,
            biome="",
            terrain_seed=0,
            wind_dir=0.0,
            turbines=(turbine,),
        )
        simulator = TurbineSimulator(site, turbine)
        self._simulators[turbine_id] = simulator
        return simulator

    def site_for_turbine(self, turbine_id: str) -> Site:
        return self.fleet.site_for_turbine(turbine_id)

    def sample_at_tick(
        self,
        turbine_id: str,
        tick: int,
        scenario: str,
        injections: Sequence[Injection] = (),
    ) -> Sample:
        return self.simulator(turbine_id).sample_at_tick(tick, scenario, injections)

    def sample_callback(
        self,
        turbine_id: str,
        scenario: str,
        injections: Sequence[Injection] = (),
    ) -> SampleCallback:
        """Callback in the shape ``prognosis.estimate`` expects."""

        def source(t: float, scenario_id: str, _turbine_id: str) -> Sample:
            return self.sample_at_tick(
                turbine_id,
                simulation.tick_index_at(t),
                scenario_id or scenario,
                injections,
            )

        return source

    # -- cache helpers -----------------------------------------------------

    @staticmethod
    def _key(scenario: str, injections: Sequence[Injection], tick: int) -> CacheKey:
        fingerprint = make_injection_fingerprint([inj.to_dict() for inj in injections])
        return (scenario, fingerprint, int(tick))

    def _cache_put(self, cache: dict[str, OrderedDict], turbine_id: str, key, value):
        bucket = cache.setdefault(turbine_id, OrderedDict())
        bucket[key] = value
        bucket.move_to_end(key)
        while len(bucket) > self._max_cache_entries:
            bucket.popitem(last=False)
        return value

    # -- invalidation ------------------------------------------------------

    def reset(self, turbine_id: str | None = None, *, invalidate_predictor: bool = True) -> None:
        """Forget cached state for one turbine, or the whole fleet."""
        with self._lock:
            targets = [turbine_id] if turbine_id else list(self._simulators)
            for tid in targets:
                self._frames.pop(tid, None)
                self._snapshots.pop(tid, None)
                self._risks.pop(tid, None)
                self._last_elapsed.pop(tid, None)
                for key in [key for key in self._previous_health if key[0] == tid]:
                    del self._previous_health[key]
                for key in [key for key in self._smoothed_health if key[0] == tid]:
                    del self._smoothed_health[key]
            if invalidate_predictor:
                self.predictor.invalidate(turbine_id)

    # -- frame computation -------------------------------------------------

    def frame_at(
        self,
        turbine_id: str,
        elapsed_s: float,
        scenario: str,
        injections: Sequence[Injection] = (),
        *,
        tick_predictor: bool = True,
    ) -> TelemetryFrame:
        """One health-scored frame, cached per tick.

        ``tick_predictor=False`` is used by the fleet ranking: it only needs
        health and a deterministic trend, and must not trigger twenty predictor
        replay runs on every poll.
        """
        turbine_id = turbine_id or self.default_turbine_id
        tick = simulation.tick_index_at(elapsed_s)
        key = self._key(scenario, injections, tick)

        with self._lock:
            cached = self._frames.get(turbine_id, {}).get(key)
            if cached is None:
                cached = self._compute_frame(turbine_id, tick, scenario, injections)
                self._cache_put(self._frames, turbine_id, key, cached)
            frame, sample = cached

            if tick_predictor:
                self._tick_predictor(turbine_id, sample, scenario, injections)

            return frame

    def _compute_frame(
        self,
        turbine_id: str,
        tick: int,
        scenario: str,
        injections: Sequence[Injection],
    ) -> tuple[TelemetryFrame, Sample]:
        simulator = self.simulator(turbine_id)
        sample = simulator.sample_at_tick(tick, scenario, injections)
        elapsed = sample.elapsed_s

        last = self._last_elapsed.get(turbine_id, -1.0)
        streaming = elapsed >= last
        previous = {
            component_id: health
            for (owner, component_id), health in self._previous_health.items()
            if streaming and owner == turbine_id
        }

        # Health is computed from measured values only; truth never reaches the
        # scorer. Smoothing is per (turbine, component), so one machine's trend
        # cannot leak into another.
        components = tuple(
            self._smooth(component, streaming, turbine_id)
            for component in health_mod.score_sample(sample, previous)
        )

        self._last_elapsed[turbine_id] = elapsed
        for key in [key for key in self._previous_health if key[0] == turbine_id]:
            del self._previous_health[key]
        self._previous_health.update(
            {(turbine_id, component.id): component.health for component in components}
        )

        spec = simulation.SCENARIOS.get(scenario)
        healthy_asset = bool(
            spec
            and spec.healthy_asset
            and not has_physical_fault(injections, sample.asset_time_h)
        )

        frame = TelemetryFrame(
            schema_version=SCHEMA_VERSION,
            turbine_id=turbine_id,
            tick=sample.tick,
            asset_time_h=sample.asset_time_h,
            elapsed_s=elapsed,
            scenario=scenario,
            healthy_asset=healthy_asset,
            environment=simulation.environment_from(sample.measured),
            signals=sample.signals,
            components=components,
        )
        return frame, sample

    def _smooth(
        self, component: ComponentHealth, streaming: bool, turbine_id: str
    ) -> ComponentHealth:
        key = (turbine_id, component.id)
        if not streaming:
            self._smoothed_health[key] = component.health
            return component

        previous = self._smoothed_health.get(key)
        if previous is None:
            self._smoothed_health[key] = component.health
            return component

        alpha = 0.3
        blended = previous + alpha * (component.health - previous)
        self._smoothed_health[key] = blended
        return ComponentHealth(
            id=component.id,
            label=component.label,
            health=blended,
            state=health_mod.state_for(blended),
            trend=component.trend,
            factors=component.factors,
        )

    # -- predictor helpers -------------------------------------------------

    def _tick_predictor(
        self,
        turbine_id: str,
        sample: Sample,
        scenario: str,
        injections: Sequence[Injection],
    ) -> dict[str, ComponentPrognosis]:
        fingerprint = make_injection_fingerprint([inj.to_dict() for inj in injections])

        def source(tick: int) -> Sample:
            return self.simulator(turbine_id).sample_at_tick(tick, scenario, injections)

        return self.predictor.update(
            sample,
            injection_fingerprint=fingerprint,
            sample_source=source,
        )

    def predictions_for_frame(
        self,
        frame: TelemetryFrame,
        injections: Sequence[Injection] = (),
    ) -> dict[str, ComponentPrognosis]:
        """Return prognoses aligned to exactly this frame's tick."""
        # Only the exact scenario, injection set and tick can be reused.
        key = self._key(frame.scenario, injections, frame.tick)
        with self._lock:
            cached = self._frames.get(frame.turbine_id, {}).get(key)
            sample = cached[1] if cached is not None else self.simulator(
                frame.turbine_id
            ).sample_at_tick(frame.tick, frame.scenario, injections)
            return self._tick_predictor(frame.turbine_id, sample, frame.scenario, injections)

    # -- snapshots ---------------------------------------------------------

    def snapshot_at(
        self,
        turbine_id: str,
        elapsed_s: float,
        scenario: str,
        injections: Sequence[Injection] = (),
    ) -> TurbineSnapshot:
        turbine_id = turbine_id or self.default_turbine_id
        tick = simulation.tick_index_at(elapsed_s)
        key = self._key(scenario, injections, tick)

        with self._lock:
            cached = self._snapshots.get(turbine_id, {}).get(key)
            if cached is not None:
                return cached

            frame = self.frame_at(
                turbine_id, elapsed_s, scenario, injections, tick_predictor=True
            )
            estimate = prognosis_mod.estimate(
                frame.elapsed_s,
                frame.scenario,
                {component.id: component.health for component in frame.components},
                turbine_id=turbine_id,
                sample_at_t=self.sample_callback(turbine_id, scenario, injections),
            )
            predictions = self.predictions_for_frame(frame, injections)
            snapshot = TurbineSnapshot(frame=frame, prognosis=estimate, predictions=predictions)
            self._cache_put(self._snapshots, turbine_id, key, snapshot)
            return snapshot

    # -- fleet ranking -----------------------------------------------------

    def risk_at(
        self,
        turbine_id: str,
        elapsed_s: float,
        scenario: str,
        injections: Sequence[Injection] = (),
    ) -> dict[str, Any]:
        """One ranked-list row: worst component, health, TTF band, events."""
        turbine_id = turbine_id or self.default_turbine_id
        tick = simulation.tick_index_at(elapsed_s)
        key = self._key(scenario, injections, tick)

        with self._lock:
            cached = self._risks.get(turbine_id, {}).get(key)
            if cached is not None:
                return cached

            frame = self.frame_at(
                turbine_id, elapsed_s, scenario, injections, tick_predictor=False
            )
            estimate = prognosis_mod.estimate(
                frame.elapsed_s,
                frame.scenario,
                {component.id: component.health for component in frame.components},
                turbine_id=turbine_id,
                sample_at_t=self.sample_callback(turbine_id, scenario, injections),
            )
            worst = min(frame.components, key=lambda component: component.health, default=None)
            worst_estimate = (
                next(
                    (
                        component
                        for component in estimate.components
                        if component.component_id == worst.id
                    ),
                    None,
                )
                if worst is not None
                else None
            )

            predictions = self.predictor.current_for(
                turbine_id, frame.scenario, key[1], frame.tick
            )
            aligned = bool(predictions)
            # Only injected turbines pay for a predictor update here. A healthy
            # turbine must not trigger a replay just to appear in the ranking.
            if injections and not aligned:
                sample = self.simulator(turbine_id).sample_at_tick(
                    frame.tick, scenario, injections
                )
                predictions = self._tick_predictor(
                    turbine_id, sample, scenario, injections
                )
                aligned = True

            events: list[dict[str, Any]] = []
            if aligned:
                for prediction in predictions.values():
                    for event in prediction.active_events:
                        events.append(event)

            plant_health = health_mod.plant_health(frame.components)
            site = self.site_for_turbine(turbine_id)
            row = {
                "turbine_id": turbine_id,
                "site_id": site.id,
                "site_name": site.name,
                "health": round(plant_health, 4),
                "health_state": health_mod.state_for(plant_health),
                "risk_score": round(1.0 - plant_health, 4),
                "worst_component": None
                if worst is None
                else {
                    "id": worst.id,
                    "label": worst.label,
                    "health": round(worst.health, 4),
                    "state": worst.state,
                    "reason": health_mod.dominant_reason(worst),
                },
                "ttf_band": worst_estimate.band if worst_estimate else "unknown",
                "days_to_critical": None
                if worst_estimate is None or worst_estimate.days_to_critical is None
                else round(worst_estimate.days_to_critical, 1),
                "active_events": events,
                "event_count": len(events),
                "tick": frame.tick,
                "asset_time_h": round(frame.asset_time_h, 2),
            }
            self._cache_put(self._risks, turbine_id, key, row)
            return row

    def ranked_risk(
        self,
        elapsed_s: float,
        scenario: str,
        injections_by_turbine: Callable[[str], Sequence[Injection]],
        *,
        site_id: str | None = None,
    ) -> list[dict[str, Any]]:
        """Fleet rows sorted worst-first. Channels are computed lazily."""
        turbines = (
            self.fleet.turbines_for_site(site_id) if site_id else self.fleet.turbines
        )
        rows = [
            self.risk_at(
                turbine.id,
                elapsed_s,
                scenario,
                injections_by_turbine(turbine.id),
            )
            for turbine in turbines
        ]
        rows.sort(key=lambda row: (row["health"], row["turbine_id"]))
        for rank, row in enumerate(rows, start=1):
            # Cached risk rows can be shared with a site-filtered request.
            rows[rank - 1] = {**row, "rank": rank}
        return rows
