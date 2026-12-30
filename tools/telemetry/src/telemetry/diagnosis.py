"""Explain possible faults using the measured component health factors."""

from __future__ import annotations

from typing import Any

from .models import TelemetryFrame

# Each rule requires all listed signals to exceed their existing warning limits.
# These are possible explanations of a pattern, not confirmed root causes.
PATTERNS = (
    ("gearbox", "Possible gearbox wear or lubrication issue", ("gearbox_vibration_mm_s", "gearbox_temp_rise_c")),
    ("generator", "Possible generator cooling issue", ("generator_winding_temp_c",)),
    ("generator", "Possible converter issue", ("converter_faults",)),
    ("main_bearing", "Possible main bearing wear", ("main_bearing_temp", "main_bearing_vibration")),
    ("pitch_system", "Possible pitch actuator or feedback issue", ("pitch_position_error_deg",)),
    ("blade_set", "Possible rotor imbalance", ("rotor_imbalance_index", "nacelle_vibration_mm_s")),
)

# Some displayed factors are derived from other measured channels.
SENSOR_DEPENDENCIES = {
    "gearbox_temp_rise_c": {"gearbox_temp_rise_c", "gearbox_temp_c", "ambient_temp_c"},
    "power_ratio": {"power_ratio", "active_power_kw", "wind_speed_ms"},
}


def assess(frame: TelemetryFrame, predictions: dict[str, Any] | None) -> dict[str, Any]:
    """Return matching patterns and their measured evidence for a single frame."""
    components = frame.component_map()
    measured = frame.signal_map()
    predictions = predictions or {}
    findings = []
    suspect_by_component = {}

    for component_id, prediction in predictions.items():
        payload = prediction.to_dict() if hasattr(prediction, "to_dict") else prediction
        suspect_by_component[component_id] = set(payload.get("sensor_faults") or [])

    for component_id, title, signals in PATTERNS:
        component = components.get(component_id)
        if component is None:
            continue
        factors = {factor.signal: factor for factor in component.factors}
        suspect = suspect_by_component.get(component_id, set())
        evidence = []
        for signal in signals:
            factor = factors.get(signal)
            dependencies = SENSOR_DEPENDENCIES.get(signal, {signal})
            if factor is None or signal not in measured or factor.severity <= 0 or dependencies & suspect:
                break
            evidence.append({
                "signal": signal,
                "value": round(factor.value, 3),
                "unit": factor.unit,
                "warning": factor.warn,
                "critical": factor.critical,
            })
        if len(evidence) == len(signals):
            findings.append({
                "component_id": component_id,
                "component": component.label,
                "title": title,
                "health": round(component.health, 3),
                "evidence": evidence,
            })

    findings.sort(key=lambda finding: (-len(finding["evidence"]), finding["health"]))
    suspect = sorted({signal for signals in suspect_by_component.values() for signal in signals})
    return {"findings": findings, "suspect_sensors": suspect}
