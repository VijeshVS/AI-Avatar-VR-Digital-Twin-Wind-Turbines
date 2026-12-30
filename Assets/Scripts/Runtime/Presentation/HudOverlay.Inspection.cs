using System;
using UnityEngine;
using Vrar.Avatar;
using Vrar.Telemetry;

namespace Vrar.Presentation
{
    public sealed partial class HudOverlay
    {
        private const float ScrollGutter = 13f;
        private const float FactorHeight = 112f;
        private const float RowHeight = 66f;
        private const float Gap = 8f;
        private const float OrbitDegreesPerPixel = 0.40f;
        private static readonly int OrbitDragHint = "Inspect component orbit".GetHashCode();
        private static readonly string[] UnitSuffixes = { "_mm_s", "_deg_c", "_rpm", "_kw", "_deg", "_ms", "_c" };

        private Func<bool> _closeInspection;
        private Action<bool> _showInspectionContext;
        private Vector2 _inspectionScroll;
        private string _inspectionPart;
        private bool _contextVisible;
        private string _orbitPart;
        private string _dragPart;
        private float _orbitYaw;
        private float _orbitElevation;

        public void BindInspection(Func<bool> close, Action<bool> showContext)
        {
            _closeInspection = close;
            _showInspectionContext = showContext;
            _contextVisible = false;
            _inspectionScroll = Vector2.zero;
            ResetInspectionOrbit();
        }

        /// <summary>Rotate the focused view by the given horizontal and vertical degrees.</summary>
        public void OrbitBy(Vector2 degrees)
        {
            if (!_focus.HasFocus)
            {
                return;
            }

            SyncOrbitPart();
            _orbitYaw = Mathf.Repeat(_orbitYaw + degrees.x, 360f);
            _orbitElevation = Mathf.Clamp(_orbitElevation + degrees.y, -55f, 74f);
        }

        public void ResetInspectionOrbit()
        {
            _orbitPart = _focus.ComponentId;
            _orbitYaw = 0f;
            _orbitElevation = 0f;
        }

        internal Vector3 InspectionDirection(Vector3 front)
        {
            SyncOrbitPart();
            Vector3 horizontal = Quaternion.AngleAxis(_orbitYaw, Vector3.up) * front;
            float elevation = _orbitElevation * Mathf.Deg2Rad;
            return horizontal * Mathf.Cos(elevation) + Vector3.up * Mathf.Sin(elevation);
        }

        private void SyncOrbitPart()
        {
            if (_orbitPart != _focus.ComponentId)
            {
                ResetInspectionOrbit();
            }
        }

        private void HandleOrbitDrag(int controlId, Rect panel)
        {
            Event current = Event.current;
            if (!_focus.HasFocus || (GUIUtility.hotControl == controlId && _dragPart != _focus.ComponentId))
            {
                ReleaseOrbitDrag(controlId);
                return;
            }

            switch (current.GetTypeForControl(controlId))
            {
                case EventType.MouseDown:
                    var viewport = new Rect(0f, 0f, OperatorPanelTheme.Width, OperatorPanelTheme.Height);
                    if (current.button == 0 && GUIUtility.hotControl == 0 &&
                        viewport.Contains(current.mousePosition) && !panel.Contains(current.mousePosition))
                    {
                        _dragPart = _focus.ComponentId;
                        GUIUtility.hotControl = controlId;
                        current.Use();
                    }
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == controlId)
                    {
                        Vector2 delta = current.delta * OrbitDegreesPerPixel;
                        OrbitBy(new Vector2(delta.x, -delta.y));
                        current.Use();
                    }
                    break;
                case EventType.MouseUp:
                    if (current.button == 0 && GUIUtility.hotControl == controlId)
                    {
                        ReleaseOrbitDrag(controlId);
                        current.Use();
                    }
                    break;
            }
        }

        private void ReleaseOrbitDrag(int controlId)
        {
            if (GUIUtility.hotControl == controlId)
            {
                GUIUtility.hotControl = 0;
            }

            _dragPart = null;
        }

        private void DrawInspectionPanel(int orbitControl)
        {
            float width = PanelWidth;
            if (width < 180f)
            {
                ReleaseOrbitDrag(orbitControl);
                PointerOver = false;
                return;
            }

            float height = _operatorView ? OperatorPanelTheme.Height
                : Mathf.Min(748f, OperatorPanelTheme.Height - 32f);
            var panel = new Rect(PanelX, _operatorView ? 0f : 16f, width, height);
            PointerOver = panel.Contains(Event.current.mousePosition);
            HandleOrbitDrag(orbitControl, panel);
            if (_operatorView)
            {
                OperatorPanelTheme.Fill(panel, OperatorPanelTheme.Panel);
                OperatorPanelTheme.Fill(new Rect(panel.x, panel.y, 1f, panel.height), OperatorPanelTheme.Border);
            }
            else
            {
                OperatorPanelTheme.PanelFrame(panel);
            }

            if (_inspectionPart != _focus.ComponentId)
            {
                _inspectionPart = _focus.ComponentId;
                _inspectionScroll = Vector2.zero;
            }

            ComponentAvatar avatar = _focus.HasFocus && _rig != null ? _rig.Avatar(_focus.ComponentId) : null;
            TelemetryFrame frame = _lastFrame;
            float padding = width < 300f ? 11f : 18f;
            Rect inner = OperatorPanelTheme.Inset(panel, padding);
            DrawHeader(inner, frame, avatar != null);

            const float footerHeight = 31f;
            float headerHeight = avatar == null ? 80f : 122f;
            var view = new Rect(inner.x, inner.y + headerHeight, inner.width,
                Mathf.Max(0f, inner.height - headerHeight - footerHeight));
            if (avatar == null)
            {
                DrawAssemblyList(view, frame);
            }
            else
            {
                DrawPartReadings(view, avatar, frame);
            }

            OperatorPanelTheme.Fill(new Rect(inner.x, inner.yMax - footerHeight, inner.width, 1f),
                OperatorPanelTheme.Border);
            string hint = avatar != null
                ? (_operatorView ? "Drag to rotate   ·   Esc Close" : "Drag to rotate   ·   Esc Overview")
                : (_operatorView ? "1–5 Select   ·   Tab Cycle   ·   Esc Close"
                    : "1–5 Select   ·   Tab Cycle");
            OperatorPanelTheme.Label(new Rect(inner.x, inner.yMax - footerHeight + 5f, inner.width, 23f),
                hint, 12, OperatorPanelTheme.Muted);
        }

        private void DrawHeader(Rect inner, TelemetryFrame frame, bool focused)
        {
            string turbine = _rig?.TurbineId ?? "—";
            bool hasClose = _closeInspection != null;
            OperatorPanelTheme.Label(new Rect(inner.x, inner.y, inner.width - (hasClose ? 75f : 0f), 34f),
                $"Turbine {turbine}", 26, OperatorPanelTheme.Text, true);
            if (hasClose && OperatorPanelTheme.Button(new Rect(inner.xMax - 66f, inner.y, 66f, 33f), "Close"))
            {
                _closeInspection?.Invoke();
            }

            string status = frame == null ? "Awaiting telemetry" : _connected ? "●  LIVE" : "LAST RECEIVED";
            float chipWidth = frame == null ? 135f : _connected ? 69f : 108f;
            float y = inner.y + 42f;
            OperatorPanelTheme.Chip(new Rect(inner.x, y, chipWidth, 24f), status,
                frame != null && _connected ? OperatorPanelTheme.Healthy : OperatorPanelTheme.Muted);
            if (frame != null)
            {
                OperatorPanelTheme.Label(new Rect(inner.x + chipWidth + 9f, y, inner.width - chipWidth - 9f, 24f),
                    $"Asset hour {frame.asset_time_h:N0}", 13, OperatorPanelTheme.Muted);
            }
            else if (!_operatorView && inner.width >= 290f && !string.IsNullOrEmpty(_statusLine))
            {
                OperatorPanelTheme.Label(new Rect(inner.x + chipWidth + 9f, y, inner.width - chipWidth - 9f, 24f),
                    _statusLine, 12, OperatorPanelTheme.Muted);
            }

            if (!focused)
            {
                return;
            }

            y = inner.y + 77f;
            const float gap = 6f;
            float overviewWidth = inner.width < 255f ? 75f : 94f;
            float frontWidth = inner.width < 255f ? 49f : 60f;
            float arrows = inner.width < 204f ? 0f : inner.width < 310f ? 26f : 34f;
            float arrowSpace = arrows > 0f ? arrows * 2f + gap : 0f;
            var overview = new Rect(inner.x, y, overviewWidth, 34f);
            var front = new Rect(overview.xMax + gap, y, frontWidth, 34f);
            if (OperatorPanelTheme.Button(overview, "‹  Overview"))
            {
                _focus.Clear();
            }

            if (OperatorPanelTheme.Button(front, "Front", selected: _orbitYaw == 0f && _orbitElevation == 0f))
            {
                ResetInspectionOrbit();
            }

            float remaining = inner.xMax - arrowSpace - front.xMax - gap * 2f;
            if (_showInspectionContext != null && remaining >= 69f)
            {
                string label = remaining >= 105f
                    ? (_contextVisible ? "Hide context" : "Show context") : "Context";
                if (OperatorPanelTheme.Button(new Rect(front.xMax + gap, y, Mathf.Min(106f, remaining), 34f),
                        label, selected: _contextVisible))
                {
                    _contextVisible = !_contextVisible;
                    _showInspectionContext.Invoke(_contextVisible);
                }
            }

            if (arrows > 0f)
            {
                if (OperatorPanelTheme.Button(new Rect(inner.xMax - arrowSpace, y, arrows, 34f), "‹"))
                {
                    _focus.Cycle(-1);
                }

                if (OperatorPanelTheme.Button(new Rect(inner.xMax - arrows, y, arrows, 34f), "›"))
                {
                    _focus.Cycle(1);
                }
            }
        }

        private void DrawAssemblyList(Rect view, TelemetryFrame frame)
        {
            float width = view.width - ScrollGutter;
            int count = _rig?.Avatars.Count ?? 0;
            _inspectionScroll = OperatorPanelTheme.BeginScroll(view, _inspectionScroll,
                new Rect(0f, 0f, width, 32f + count * (RowHeight + Gap)));
            OperatorPanelTheme.Label(new Rect(0f, 0f, width, 25f), "Components", 17, OperatorPanelTheme.Text, true);
            for (int i = 0; i < count; i++)
            {
                ComponentAvatar entry = _rig.Avatars[i];
                if (entry == null)
                {
                    continue;
                }

                ComponentPayload reading = frame?.Component(entry.ComponentId);
                var row = new Rect(0f, 32f + i * (RowHeight + Gap), width, RowHeight);
                bool hover = row.Contains(Event.current.mousePosition);
                OperatorPanelTheme.Fill(row, hover ? OperatorPanelTheme.Raised : OperatorPanelTheme.Card, 10f);
                OperatorPanelTheme.Chip(new Rect(10f, row.y + 19f, 29f, 27f), (i + 1).ToString(),
                    OperatorPanelTheme.Accent);
                OperatorPanelTheme.Label(new Rect(50f, row.y + 8f, width - 115f, 24f),
                    entry.Label, 17, OperatorPanelTheme.Text, true);
                OperatorPanelTheme.Label(new Rect(50f, row.y + 34f, width - 76f, 19f),
                    reading == null ? "Awaiting telemetry" : OperatorPanelTheme.Readable(reading.state),
                    13, OperatorPanelTheme.Muted);
                OperatorPanelTheme.Label(new Rect(width - 90f, row.y + 9f, 57f, 25f),
                    reading == null ? "—" : $"{reading.health:P0}", 17,
                    reading == null ? OperatorPanelTheme.Muted : OperatorPanelTheme.Health(reading.health),
                    true, TextAnchor.MiddleRight);
                OperatorPanelTheme.Label(new Rect(width - 27f, row.y + 9f, 20f, 43f),
                    "›", 22, OperatorPanelTheme.Accent, true, TextAnchor.MiddleCenter);
                if (GUI.Button(row, GUIContent.none, GUIStyle.none))
                {
                    _focus.Select(entry.ComponentId);
                }
            }

            GUI.EndScrollView();
        }

        private void DrawPartReadings(Rect view, ComponentAvatar part, TelemetryFrame frame)
        {
            float width = view.width - ScrollGutter;
            ComponentPayload reading = frame?.Component(part.ComponentId);
            PredictionPayload prediction = frame?.Prediction(part.ComponentId);
            FactorPayload[] factors = reading?.factors ?? Array.Empty<FactorPayload>();
            PredictionEventPayload[] alerts = prediction?.active_events ?? Array.Empty<PredictionEventPayload>();
            int factorCount = 0;
            foreach (FactorPayload factor in factors)
            {
                if (factor != null)
                {
                    factorCount++;
                }
            }

            float contentHeight = 285f + Mathf.Max(28f, factorCount * (FactorHeight + Gap));
            foreach (PredictionEventPayload alert in alerts)
            {
                if (!string.IsNullOrWhiteSpace(alert?.message))
                {
                    contentHeight += AlertHeight(alert.message, width) + Gap;
                }
            }

            _inspectionScroll = OperatorPanelTheme.BeginScroll(view, _inspectionScroll,
                new Rect(0f, 0f, width, reading == null ? 97f : contentHeight));
            DrawPartHeader(width, part, reading);
            if (reading != null)
            {
                DrawPartMetrics(width, part, reading, prediction);
                DrawFactors(width, 254f, factors, factorCount > 0, alerts);
            }

            GUI.EndScrollView();
        }

        private static void DrawPartHeader(float width, ComponentAvatar part, ComponentPayload reading)
        {
            OperatorPanelTheme.Fill(new Rect(0f, 0f, width, 112f), OperatorPanelTheme.Card, 11f);
            OperatorPanelTheme.Label(new Rect(13f, 10f, width - 26f, 36f),
                part.Label, 24, OperatorPanelTheme.Text, true);
            if (reading == null)
            {
                OperatorPanelTheme.Label(new Rect(13f, 53f, width - 26f, 36f),
                    "Awaiting telemetry for this component", 14, OperatorPanelTheme.Muted, wrap: true);
                return;
            }

            Color color = OperatorPanelTheme.Health(reading.health);
            OperatorPanelTheme.Label(new Rect(13f, 52f, width - 115f, 35f),
                $"{reading.health:P0}", 30, color, true);
            OperatorPanelTheme.Chip(new Rect(width - 105f, 57f, 92f, 25f),
                OperatorPanelTheme.Readable(reading.state), color);
            OperatorPanelTheme.Meter(new Rect(13f, 94f, width - 26f, 6f), reading.health, color);
        }

        private static void DrawPartMetrics(float width, ComponentAvatar part, ComponentPayload reading,
            PredictionPayload prediction)
        {
            float metricWidth = (width - Gap) * 0.5f;
            Metric(new Rect(0f, 120f, metricWidth, 59f), "Vibration", $"{part.VibrationAmplitude:0.00} mm/s");
            float change = -reading.trend * 100f;
            Metric(new Rect(metricWidth + Gap, 120f, metricWidth, 59f), "Latest health change",
                $"{change:+0.0;-0.0;0.0} pp");
            string forecast = prediction?.DisplayText();
            if (forecast != null && forecast.StartsWith("Predicted: ", StringComparison.Ordinal))
            {
                forecast = OperatorPanelTheme.Readable(forecast.Substring(11));
            }

            Metric(new Rect(0f, 187f, width, 58f), "Failure forecast", forecast ?? "Unavailable");
        }

        private static void Metric(Rect rect, string caption, string value)
        {
            OperatorPanelTheme.Fill(rect, OperatorPanelTheme.Card, 8f);
            OperatorPanelTheme.Label(new Rect(rect.x + 10f, rect.y + 4f, rect.width - 20f, 22f),
                caption, 12, OperatorPanelTheme.Muted);
            OperatorPanelTheme.Label(new Rect(rect.x + 10f, rect.y + 26f, rect.width - 20f, 26f),
                value, 17, OperatorPanelTheme.Text, true);
        }

        private static void DrawFactors(float width, float y, FactorPayload[] factors, bool hasFactors,
            PredictionEventPayload[] alerts)
        {
            OperatorPanelTheme.Label(new Rect(0f, y, width, 24f), "Signals affecting health", 16, OperatorPanelTheme.Text, true);
            y += 29f;
            if (!hasFactors)
            {
                OperatorPanelTheme.Label(new Rect(0f, y, width, 24f),
                    "No contributing signals in this sample", 13, OperatorPanelTheme.Muted);
                y += 29f;
            }

            foreach (FactorPayload factor in factors)
            {
                if (factor == null)
                {
                    continue;
                }

                DrawFactor(new Rect(0f, y, width, FactorHeight), factor);
                y += FactorHeight + Gap;
            }

            foreach (PredictionEventPayload alert in alerts)
            {
                if (string.IsNullOrWhiteSpace(alert?.message))
                {
                    continue;
                }

                float height = AlertHeight(alert.message, width);
                var card = new Rect(0f, y, width, height);
                OperatorPanelTheme.Fill(card, OperatorPanelTheme.Card, 8f);
                OperatorPanelTheme.Label(OperatorPanelTheme.Inset(card, 11f),
                    alert.message, 14, OperatorPanelTheme.Warning, wrap: true);
                y += height + Gap;
            }
        }

        private static void DrawFactor(Rect card, FactorPayload factor)
        {
            OperatorPanelTheme.Fill(card, OperatorPanelTheme.Card, 9f);
            Rect inner = OperatorPanelTheme.Inset(card, 11f);
            string signal = SignalLabel(factor.signal);
            OperatorPanelTheme.Label(new Rect(inner.x, inner.y - 3f, inner.width, 23f),
                signal, 15, OperatorPanelTheme.Text, true);

            float col = inner.width / 3f;
            FactorReading(inner.x, inner.y + 23f, col, "Measured", SignalValue(factor.value, factor.unit), OperatorPanelTheme.Text);
            FactorReading(inner.x + col, inner.y + 23f, col, "Warning", SignalValue(factor.warn, factor.unit), OperatorPanelTheme.Warning);
            FactorReading(inner.x + col * 2f, inner.y + 23f, col, "Critical", SignalValue(factor.critical, factor.unit), OperatorPanelTheme.Critical);

            float y = inner.yMax - 22f;
            OperatorPanelTheme.Label(new Rect(inner.x, y, inner.width, 19f),
                $"Severity {factor.severity:P0}   ·   Score share {factor.contribution:P0}", 12, OperatorPanelTheme.Muted);
            OperatorPanelTheme.Meter(new Rect(inner.x, inner.yMax + 2f, inner.width, 4f),
                factor.severity, OperatorPanelTheme.Health(1f - factor.severity));
        }

        private static string SignalValue(float value, string unit)
        {
            return unit switch
            {
                "0-1" => $"{value:P0}",
                "degC" => $"{value:0.##} °C",
                "deg" => $"{value:0.##}°",
                "count" or null or "" => $"{value:0.##}",
                _ => $"{value:0.##} {unit}"
            };
        }

        private static void FactorReading(float x, float y, float width, string caption, string reading, Color color)
        {
            OperatorPanelTheme.Label(new Rect(x, y, width, 16f), caption, 11, OperatorPanelTheme.Muted);
            OperatorPanelTheme.Label(new Rect(x, y + 16f, width - 3f, 18f), reading, 14, color, true);
        }

        private static string SignalLabel(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return "Signal";
            }

            foreach (string suffix in UnitSuffixes)
            {
                if (id.EndsWith(suffix, StringComparison.Ordinal))
                {
                    return OperatorPanelTheme.Readable(id.Substring(0, id.Length - suffix.Length));
                }
            }

            return OperatorPanelTheme.Readable(id);
        }

        private static float AlertHeight(string message, float width)
        {
            return OperatorPanelTheme.LabelStyle(14, wrap: true).CalcHeight(new GUIContent(message), width - 22f) + 22f;
        }
    }
}
