"""Fleet data model: sites, turbines and the checked-in ``sites.json``.

The fleet is deliberately plain data. A site describes where machines stand and
what weather they see; a turbine describes the machine-specific variation
(seed, noise level, age, rating). The simulator and the predictor are unchanged:
they simply receive a different seed and a small wind offset per turbine.

Keeping the fleet in a JSON file means Phase 5 (Unity) can add sites without a
service release, and Phase 6 can replace it with a database behind the same
loader.
"""

from __future__ import annotations

import json
import math
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Iterable

DEFAULT_SITES_PATH = Path(__file__).with_name("sites.json")

# A turbine position is metres east/north of the site's reference mast.
Position = tuple[float, float]


class FleetDataError(ValueError):
    """The fleet description is malformed or internally inconsistent."""


class UnknownSiteError(KeyError):
    """Raised when an endpoint asks for a site that is not in the fleet."""


class UnknownTurbineError(KeyError):
    """Raised when an endpoint asks for a turbine that is not in the fleet."""


@dataclass(frozen=True)
class Turbine:
    """One machine inside a site.

    ``seed`` decorrelates the noise; ``noise_level`` is a multiplier on the
    sensor/weather noise amplitude; ``position`` produces a slight wind bias so
    two turbines in the same row do not move in lock-step.
    """

    id: str
    site_id: str
    position: Position
    seed: int
    age: float
    rated_power: float
    noise_level: float

    def to_dict(self) -> dict[str, Any]:
        return {
            "id": self.id,
            "site_id": self.site_id,
            "position": {"x": round(self.position[0], 2), "y": round(self.position[1], 2)},
            "seed": self.seed,
            "age": round(self.age, 2),
            "rated_power": round(self.rated_power, 1),
            "noise_level": round(self.noise_level, 3),
        }


@dataclass(frozen=True)
class Site:
    """A group of turbines sharing geography, terrain and prevailing wind."""

    id: str
    name: str
    lat: float
    lon: float
    biome: str
    terrain_seed: int
    wind_dir: float
    turbines: tuple[Turbine, ...]

    @property
    def turbine_count(self) -> int:
        return len(self.turbines)

    def to_dict(self, *, include_turbines: bool = False) -> dict[str, Any]:
        payload: dict[str, Any] = {
            "id": self.id,
            "name": self.name,
            "lat": round(self.lat, 4),
            "lon": round(self.lon, 4),
            "biome": self.biome,
            "terrain_seed": self.terrain_seed,
            "wind_dir": round(self.wind_dir, 1),
            "turbine_count": self.turbine_count,
            "turbine_ids": [turbine.id for turbine in self.turbines],
        }
        if include_turbines:
            payload["turbines"] = [turbine.to_dict() for turbine in self.turbines]
        return payload


def _parse_position(raw: Any, *, site_id: str, turbine_id: str) -> Position:
    if isinstance(raw, dict):
        try:
            return (float(raw["x"]), float(raw["y"]))
        except (KeyError, TypeError, ValueError) as exc:
            raise FleetDataError(
                f"turbine '{turbine_id}' in site '{site_id}' needs a numeric position"
            ) from exc
    if isinstance(raw, (list, tuple)) and len(raw) >= 2:
        try:
            return (float(raw[0]), float(raw[1]))
        except (TypeError, ValueError) as exc:
            raise FleetDataError(
                f"turbine '{turbine_id}' in site '{site_id}' needs a numeric position"
            ) from exc
    raise FleetDataError(
        f"turbine '{turbine_id}' in site '{site_id}' needs a position"
    )


def _number(raw: Any, field: str, *, turbine_id: str) -> float:
    if isinstance(raw, bool) or not isinstance(raw, (int, float)):
        raise FleetDataError(f"turbine '{turbine_id}' field '{field}' must be numeric")
    value = float(raw)
    if not math.isfinite(value):
        raise FleetDataError(f"turbine '{turbine_id}' field '{field}' must be finite")
    return value


def _parse_turbine(raw: dict[str, Any], *, site_id: str) -> Turbine:
    turbine_id = str(raw.get("id") or "").strip()
    if not turbine_id:
        raise FleetDataError(f"site '{site_id}' contains a turbine without an id")

    seed_raw = raw.get("seed", 1)
    if isinstance(seed_raw, bool) or not isinstance(seed_raw, int):
        raise FleetDataError(f"turbine '{turbine_id}' field 'seed' must be an integer")
    if seed_raw <= 0:
        raise FleetDataError(f"turbine '{turbine_id}' field 'seed' must be positive")

    noise_level = _number(raw.get("noise_level", 1.0), "noise_level", turbine_id=turbine_id)
    if noise_level <= 0.0:
        raise FleetDataError(f"turbine '{turbine_id}' field 'noise_level' must be positive")

    rated_power = _number(raw.get("rated_power", 3600.0), "rated_power", turbine_id=turbine_id)
    if rated_power <= 0.0:
        raise FleetDataError(f"turbine '{turbine_id}' field 'rated_power' must be positive")

    age = _number(raw.get("age", 0.0), "age", turbine_id=turbine_id)
    if age < 0.0:
        raise FleetDataError(f"turbine '{turbine_id}' field 'age' must be non-negative")

    return Turbine(
        id=turbine_id,
        site_id=site_id,
        position=_parse_position(raw.get("position"), site_id=site_id, turbine_id=turbine_id),
        seed=seed_raw,
        age=age,
        rated_power=rated_power,
        noise_level=noise_level,
    )


def _parse_site(raw: dict[str, Any]) -> Site:
    site_id = str(raw.get("id") or "").strip()
    if not site_id:
        raise FleetDataError("a site is missing its id")

    raw_turbines = raw.get("turbines")
    if not isinstance(raw_turbines, list) or not raw_turbines:
        raise FleetDataError(f"site '{site_id}' must contain at least one turbine")

    turbines = tuple(_parse_turbine(item, site_id=site_id) for item in raw_turbines)

    return Site(
        id=site_id,
        name=str(raw.get("name") or site_id),
        lat=_number(raw.get("lat", 0.0), "lat", turbine_id=site_id),
        lon=_number(raw.get("lon", 0.0), "lon", turbine_id=site_id),
        biome=str(raw.get("biome") or "coastal"),
        terrain_seed=int(raw.get("terrain_seed", 0)),
        wind_dir=_number(raw.get("wind_dir", 0.0), "wind_dir", turbine_id=site_id),
        turbines=turbines,
    )


class Fleet:
    """An immutable collection of sites with fast id lookups."""

    def __init__(self, sites: Iterable[Site]) -> None:
        sites_tuple = tuple(sites)
        if not sites_tuple:
            raise FleetDataError("fleet must contain at least one site")

        site_by_id: dict[str, Site] = {}
        turbine_by_id: dict[str, Turbine] = {}
        self._site_of: dict[str, str] = {}
        for site in sites_tuple:
            if site.id in site_by_id:
                raise FleetDataError(f"duplicate site id '{site.id}'")
            site_by_id[site.id] = site
            for turbine in site.turbines:
                if turbine.id in turbine_by_id:
                    raise FleetDataError(f"duplicate turbine id '{turbine.id}'")
                turbine_by_id[turbine.id] = turbine
                self._site_of[turbine.id] = site.id

        self.sites = sites_tuple
        self._site_by_id = site_by_id
        self._turbine_by_id = turbine_by_id
        self.turbines = tuple(turbine_by_id.values())

    # -- lookups -----------------------------------------------------------

    @property
    def default_turbine_id(self) -> str:
        """First turbine in the file: the legacy single-turbine id."""
        return self.turbines[0].id

    def site(self, site_id: str) -> Site:
        try:
            return self._site_by_id[site_id]
        except KeyError as exc:
            raise UnknownSiteError(site_id) from exc

    def has_site(self, site_id: str) -> bool:
        return site_id in self._site_by_id

    def turbine(self, turbine_id: str) -> Turbine:
        try:
            return self._turbine_by_id[turbine_id]
        except KeyError as exc:
            raise UnknownTurbineError(turbine_id) from exc

    def has_turbine(self, turbine_id: str) -> bool:
        return turbine_id in self._turbine_by_id

    def site_for_turbine(self, turbine_id: str) -> Site:
        return self.site(self._site_of[self.turbine(turbine_id).id])

    def turbines_for_site(self, site_id: str) -> tuple[Turbine, ...]:
        return self.site(site_id).turbines

    def turbine_ids_for_site(self, site_id: str) -> frozenset[str]:
        return frozenset(turbine.id for turbine in self.turbines_for_site(site_id))

    # -- wire --------------------------------------------------------------

    def to_dict(self) -> dict[str, Any]:
        return {"sites": [site.to_dict() for site in self.sites]}

    @classmethod
    def load(cls, path: str | Path = DEFAULT_SITES_PATH) -> "Fleet":
        source = Path(path)
        try:
            payload = json.loads(source.read_text(encoding="utf-8"))
        except OSError as exc:
            raise FleetDataError(f"cannot read fleet file '{source}': {exc}") from exc
        except json.JSONDecodeError as exc:
            raise FleetDataError(f"invalid JSON in fleet file '{source}': {exc}") from exc

        if not isinstance(payload, dict) or not isinstance(payload.get("sites"), list):
            raise FleetDataError(f"fleet file '{source}' must contain a 'sites' list")

        return cls(_parse_site(raw) for raw in payload["sites"])
