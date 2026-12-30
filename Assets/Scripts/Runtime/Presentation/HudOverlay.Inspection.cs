using System;
using UnityEngine;
using Vrar.Avatar;
using Vrar.Health;
using Vrar.Telemetry;

namespace Vrar.Presentation
{
    public sealed partial class HudOverlay
    {
        private Func<bool> _closeInspection;
        private Action<bool> _showInspectionContext;
        private Vector2 _inspectionScroll;
        private string _inspectionPart;
        private bool _contextVisible;
        private GUIStyle _inspectionTitle;
        private GUIStyle _inspectionHeading;
        private GUIStyle _inspectionText;
        private GUIStyle _inspectionMuted;
        private GUIStyle _inspectionButton;

        public void BindInspection(Func<bool> close, Action<bool> showContext)
        {
            _closeInspection = close;
            _showInspectionContext = showContext;
            _contextVisible = false;
            _inspectionScroll = Vector2.zero;
        }

        private void DrawInspectionPanel()
        {
            EnsureInspectionStyles();
            float width = PanelWidth;
            var panel = new Rect(PanelX, 0f, width, Screen.height);
            PointerOver = panel.Contains(Event.current.mousePosition);

            Color previous = GUI.color;
            GUI.color = new Color(0.045f, 0.057f, 0.075f);
            GUI.DrawTexture(panel, Texture2D.whiteTexture);
            GUI.color = Accent;
            GUI.DrawTexture(new Rect(panel.x, 0f, width, AccentBarHeight), Texture2D.whiteTexture);
            GUI.color = previous;

            if (_inspectionPart != _focus.ComponentId)
            {
                _inspectionPart = _focus.ComponentId;
                _inspectionScroll = Vector2.zero;
            }

            ComponentAvatar avatar = _focus.HasFocus && _rig != null ? _rig.Avatar(_focus.ComponentId) : null;
            TelemetryFrame frame = _lastFrame;
            float padding = Mathf.Clamp(width * 0.04f, 8f, 18f);
            var content = new Rect(panel.x + padding, 13f, width - padding * 2f, Mathf.Max(0f, panel.height - 23f));
            GUILayout.BeginArea(content);
            DrawInspectionHeader(frame, avatar != null);
            GUILayout.Space(9f);

            // Header and navigation stay visible while readings and alerts scroll.
            _inspectionScroll = GUILayout.BeginScrollView(_inspectionScroll, false, true,
                GUILayout.ExpandHeight(true));
            if (avatar == null)
            {
                DrawAssemblyList(frame);
            }
            else
            {
                DrawPartReadings(avatar, frame);
            }

            GUILayout.EndScrollView();
            GUILayout.Space(4f);
            GUILayout.Label("1–5 selects a component  ·  Tab cycles  ·  Esc closes", _inspectionMuted);
            GUILayout.EndArea();
        }

        private void DrawInspectionHeader(TelemetryFrame frame, bool focused)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"Turbine {_rig?.TurbineId ?? "inspection"}", _inspectionTitle, GUILayout.ExpandWidth(true));
            if (GUILayout.Button("Close", _inspectionButton, GUILayout.Width(62f), GUILayout.Height(31f)))
            {
                _closeInspection?.Invoke();
            }
            GUILayout.EndHorizontal();

            string status = frame == null ? "Awaiting live telemetry" :
                $"{(_connected ? "Live" : "Last received")}  ·  Asset hour {frame.asset_time_h:N0}";
            GUILayout.Label(status, _inspectionMuted);

            if (!focused)
            {
                return;
            }

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Overview", _inspectionButton, GUILayout.Height(31f)))
            {
                _focus.Clear();
            }

            if (GUILayout.Button(_contextVisible ? "Hide context" : "Show context", _inspectionButton, GUILayout.Height(31f)))
            {
                _contextVisible = !_contextVisible;
                _showInspectionContext?.Invoke(_contextVisible);
            }

            if (GUILayout.Button("‹", _inspectionButton, GUILayout.Width(31f), GUILayout.Height(31f)))
            {
                _focus.Cycle(-1);
            }

            if (GUILayout.Button("›", _inspectionButton, GUILayout.Width(31f), GUILayout.Height(31f)))
            {
                _focus.Cycle(1);
            }
            GUILayout.EndHorizontal();
        }

        private void DrawAssemblyList(TelemetryFrame frame)
        {
            GUILayout.Label("Components", _inspectionHeading);
            if (_rig == null)
            {
                return;
            }

            for (int i = 0; i < _rig.Avatars.Count; i++)
            {
                ComponentAvatar entry = _rig.Avatars[i];
                ComponentPayload reading = frame?.Component(entry.ComponentId);
                string summary = reading == null ? "Awaiting data"
                    : $"{reading.health:P0}  ·  {StateText(reading)}";
                Color previous = GUI.contentColor;
                if (reading != null)
                {
                    GUI.contentColor = Color.Lerp(Color.white, HealthPalette.ColorFor(reading.health), 0.47f);
                }

                if (GUILayout.Button($"{i + 1}    {entry.Label}\n       {summary}", _inspectionButton,
                        GUILayout.MinHeight(55f), GUILayout.ExpandWidth(true)))
                {
                    _focus.Select(i);
                }
                GUI.contentColor = previous;
                GUILayout.Space(4f);
            }
        }

        private void DrawPartReadings(ComponentAvatar avatar, TelemetryFrame frame)
        {
            ComponentPayload reading = frame?.Component(avatar.ComponentId);
            GUILayout.Label(avatar.Label, _inspectionTitle);
            if (reading == null)
            {
                GUILayout.Label("Awaiting telemetry for this component.", _inspectionText);
                return;
            }

            Color previous = GUI.color;
            GUI.color = Color.Lerp(Color.white, HealthPalette.ColorFor(reading.health), 0.62f);
            GUILayout.Label($"{reading.health:P0} health  ·  {StateText(reading)}", _inspectionHeading);
            GUI.color = previous;

            var meter = GUILayoutUtility.GetRect(1f, 8f, GUILayout.ExpandWidth(true));
            DrawHealthBar(meter, reading.health, HealthPalette.ColorFor(reading.health));
            GUILayout.Space(8f);

            GUILayout.Label($"Vibration  {avatar.VibrationAmplitude:0.00} mm/s", _inspectionText);
            GUILayout.Label($"Health loss since previous sample  {reading.trend:+0.0%;-0.0%;0.0%}", _inspectionText);
            DrawPartForecast(frame.Prediction(avatar.ComponentId));

            GUILayout.Space(9f);
            GUILayout.Label("Signals affecting health", _inspectionHeading);
            bool hasFactors = false;
            foreach (FactorPayload factor in reading.factors ?? Array.Empty<FactorPayload>())
            {
                if (factor == null)
                {
                    continue;
                }

                hasFactors = true;
                GUILayout.BeginVertical(GUI.skin.box);
                GUILayout.Label(factor.signal?.Replace('_', ' ') ?? "Signal", _inspectionHeading);
                GUILayout.Label($"Measured  {factor.value:0.00} {factor.unit}", _inspectionText);
                GUILayout.Label($"Warning  {factor.warn:0.00} {factor.unit}    Critical  {factor.critical:0.00} {factor.unit}",
                    _inspectionMuted);
                GUILayout.Label($"Severity  {factor.severity:P0}    Score contribution  {factor.contribution:P0}",
                    _inspectionMuted);
                GUILayout.EndVertical();
            }

            if (!hasFactors)
            {
                GUILayout.Label("No contributing signals in this frame.", _inspectionMuted);
            }
        }

        private void DrawPartForecast(PredictionPayload prediction)
        {
            GUILayout.Space(6f);
            GUILayout.Label(prediction == null ? "Forecast unavailable" : prediction.DisplayText(), _inspectionText);
            foreach (PredictionEventPayload alert in prediction?.active_events ?? Array.Empty<PredictionEventPayload>())
            {
                if (alert != null && !string.IsNullOrWhiteSpace(alert.message))
                {
                    GUILayout.Label(alert.message, _inspectionText);
                }
            }
        }

        private static string StateText(ComponentPayload component)
        {
            return string.IsNullOrEmpty(component.state)
                ? HealthPalette.StateFor(component.health) : component.state.Replace('_', ' ');
        }

        private void EnsureInspectionStyles()
        {
            if (_inspectionTitle != null)
            {
                return;
            }

            _inspectionTitle = Make(24, FontStyle.Bold, Color.white);
            _inspectionHeading = Make(16, FontStyle.Bold, Color.white);
            _inspectionText = Make(15, FontStyle.Normal, Color.white);
            _inspectionMuted = Make(13, FontStyle.Normal, new Color(0.74f, 0.79f, 0.85f));
            _inspectionText.wordWrap = true;
            _inspectionMuted.wordWrap = true;
            _inspectionHeading.wordWrap = true;
            _inspectionButton = new GUIStyle(GUI.skin.button)
            {
                fontStyle = FontStyle.Bold,
                fontSize = 13,
                wordWrap = true
            };
        }
    }
}
