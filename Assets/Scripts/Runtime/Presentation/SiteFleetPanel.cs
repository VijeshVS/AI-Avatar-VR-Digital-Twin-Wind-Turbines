using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using Vrar.Bootstrap;
using Vrar.Environment;
using Vrar.Fleet;
using Vrar.Telemetry;
using Vrar.Turbine;

namespace Vrar.Presentation
{
    /// <summary>One machine as the panel knows it.</summary>
    public sealed class TurbineView
    {
        public TurbineInfo Info;
        public Vector3 WorldPosition;
        public TurbineRig Rig;
        public TurbineClient Client;
        public TurbineBeacon Beacon;
        public FleetRiskRow Row;

        public string Id => Info != null ? Info.id : "?";
        public string SiteId => Info != null ? Info.site_id : string.Empty;
        public float Health => Row != null ? Row.health : 1f;
    }

    /// <summary>The fleet list, selected turbine readings, alerts and site map.</summary>
    public sealed class SiteFleetPanel : MonoBehaviour
    {
        private const float Margin = 18f;
        private const float RowHeight = 75f;
        private const float RowGap = 8f;
        private const float Gutter = 13f;
        private const float ControlsHeight = 36f;

        private enum FleetTab { Turbines, Selected, Alerts }

        private SiteWorldController _world;
        private FleetTab _tab;
        private Vector2 _scroll;
        private bool _fleetVisible = true;
        private readonly List<Rect> _hitRects = new();
        private readonly List<Vector2> _mapPoints = new();

        private Texture2D _mapTexture;
        private Texture2D _turbineIcon;
        private Texture2D _playerIcon;
        private Texture2D _fovCone;
        private Texture2D _disc;
        private Texture2D _softShadow;
        private Texture2D _thinRing;
        private Texture2D _selectionRing;
        private Texture2D _cornerMask;

        public event Action<string> SelectionRequested;
        public bool PointerOver { get; private set; }
        public bool FleetVisible => _fleetVisible;

        public void ToggleFleet()
        {
            _fleetVisible = !_fleetVisible;
        }

        public void SetFleetVisible(bool visible)
        {
            _fleetVisible = visible;
        }

        public void Bind(SiteWorldController world)
        {
            _world = world;
        }

        private void Update()
        {
            if (_world == null || !_world.IsReady || BackendDialog.IsOpen || _world.Inspection?.IsActive == true)
            {
                return;
            }

            Keyboard keyboard = Keyboard.current;
            if (keyboard != null && keyboard.oKey.wasPressedThisFrame)
            {
                ToggleFleet();
            }
        }

        private void OnGUI()
        {
            _hitRects.Clear();
            PointerOver = false;
            if (_world == null || !_world.IsReady || BackendDialog.IsOpen || _world.Inspection?.IsActive == true)
            {
                return;
            }

            Matrix4x4 previousMatrix = GUI.matrix;
            float scale = OperatorPanelTheme.Scale;
            GUI.matrix = previousMatrix * Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            try
            {
                if (_fleetVisible)
                {
                    DrawFleet();
                }
                else
                {
                    DrawFleetToggleChip();
                }

                if (_world.AppState.Settings.minimapEnabled)
                {
                    DrawMinimap();
                }

                DrawControls();
                Vector2 pointer = Event.current.mousePosition;
                foreach (Rect rect in _hitRects)
                {
                    if (rect.Contains(pointer))
                    {
                        PointerOver = true;
                        break;
                    }
                }
            }
            finally
            {
                GUI.matrix = previousMatrix;
            }
        }

        private static float PanelWidth => Mathf.Min(438f, OperatorPanelTheme.Width - Margin * 2f);

        private void DrawFleet()
        {
            const float headerHeight = 184f;
            const float footerHeight = 62f;
            float width = PanelWidth;
            float height = Mathf.Min(780f, OperatorPanelTheme.Height - ControlsHeight - Margin * 2f - 12f);
            if (width < 235f || height < headerHeight + footerHeight + 52f)
            {
                return;
            }

            var panel = new Rect(Margin, Margin, width, height);
            _hitRects.Add(panel);
            OperatorPanelTheme.PanelFrame(panel);
            Rect inner = OperatorPanelTheme.Inset(panel, 16f);
            DrawFleetHeader(inner, _world.Turbines);
            DrawTabs(new Rect(inner.x, inner.y + 121f, inner.width, 39f));

            var view = new Rect(inner.x, panel.y + headerHeight, inner.width, height - headerHeight - footerHeight);
            switch (_tab)
            {
                case FleetTab.Turbines:
                    DrawFleetRows(view);
                    break;
                case FleetTab.Selected:
                    DrawSelected(view);
                    break;
                case FleetTab.Alerts:
                    DrawAlertFeed(view);
                    break;
            }

            OperatorPanelTheme.Fill(new Rect(inner.x, inner.yMax - 40f, inner.width, 1f), OperatorPanelTheme.Border);
            var back = new Rect(inner.x, inner.yMax - 32f, inner.width - 98f, 34f);
            if (OperatorPanelTheme.Button(back, "‹   Return to site map"))
            {
                _world.ReturnToMap();
            }

            if (OperatorPanelTheme.Button(new Rect(back.xMax + 8f, back.y, 90f, back.height), "Backend"))
            {
                BackendDialog.EnsureExists().Open();
            }
        }

        private void DrawFleetToggleChip()
        {
            var chip = new Rect(Margin, Margin, 148f, 38f);
            _hitRects.Add(chip);
            OperatorPanelTheme.PanelFrame(chip);
            bool hover = chip.Contains(Event.current.mousePosition);
            if (hover)
            {
                OperatorPanelTheme.Fill(OperatorPanelTheme.Inset(chip, 1f), OperatorPanelTheme.Raised, 13f);
            }

            OperatorPanelTheme.Label(new Rect(chip.x + 14f, chip.y, chip.width - 52f, chip.height),
                "☰   Fleet", 13, OperatorPanelTheme.Text, true, TextAnchor.MiddleLeft);
            OperatorPanelTheme.Chip(new Rect(chip.xMax - 36f, chip.y + 8f, 26f, 22f),
                "O", OperatorPanelTheme.Accent);
            if (GUI.Button(chip, GUIContent.none, GUIStyle.none))
            {
                SetFleetVisible(true);
            }
        }

        private void DrawFleetHeader(Rect inner, List<TurbineView> turbines)
        {
            int known = 0;
            int atRisk = 0;
            float worst = 1f;
            foreach (TurbineView turbine in turbines)
            {
                if (turbine.Row == null)
                {
                    continue;
                }

                known++;
                if (FleetRisk.IsAtRisk(turbine.Row))
                {
                    atRisk++;
                }

                worst = Mathf.Min(worst, turbine.Health);
            }

            bool live = _world.AppState.Fleet.Online;
            var closeButton = new Rect(inner.xMax - 28f, inner.y + 3f, 28f, 28f);
            var chipRect = new Rect(closeButton.x - 90f, inner.y + 5f, 82f, 24f);
            OperatorPanelTheme.Label(new Rect(inner.x, inner.y, chipRect.x - inner.x - 8f, 35f),
                _world.Site?.DisplayName ?? "Wind farm", 26, OperatorPanelTheme.Text, true);
            OperatorPanelTheme.Chip(chipRect,
                live ? "●  LIVE" : "OFFLINE", live ? OperatorPanelTheme.Healthy : OperatorPanelTheme.Warning);
            if (OperatorPanelTheme.Button(closeButton, "×"))
            {
                SetFleetVisible(false);
            }
            OperatorPanelTheme.Label(new Rect(inner.x, inner.y + 36f, inner.width, 18f),
                "Wind farm fleet", 13, OperatorPanelTheme.Muted);

            float tileWidth = (inner.width - 16f) / 3f;
            float top = inner.y + 60f;
            Metric(new Rect(inner.x, top, tileWidth, 52f), "Turbines", turbines.Count.ToString(), OperatorPanelTheme.Text);
            Metric(new Rect(inner.x + tileWidth + 8f, top, tileWidth, 52f), "At risk",
                known == 0 ? "—" : atRisk.ToString(), atRisk > 0 ? OperatorPanelTheme.Warning : OperatorPanelTheme.Text);
            Metric(new Rect(inner.x + (tileWidth + 8f) * 2f, top, tileWidth, 52f), "Lowest health",
                known == 0 ? "—" : $"{worst:P0}", known > 0 ? OperatorPanelTheme.Health(worst) : OperatorPanelTheme.Muted);
        }

        private void DrawTabs(Rect rect)
        {
            OperatorPanelTheme.Fill(rect, OperatorPanelTheme.Card, 9f);
            Rect inner = OperatorPanelTheme.Inset(rect, 3f);
            float width = (inner.width - 8f) / 3f;
            DrawTab(new Rect(inner.x, inner.y, width, inner.height), "Turbines", FleetTab.Turbines);
            DrawTab(new Rect(inner.x + width + 4f, inner.y, width, inner.height), "Details", FleetTab.Selected);
            DrawTab(new Rect(inner.x + (width + 4f) * 2f, inner.y, width, inner.height),
                $"Alerts ({_world.RecentAlerts.Count})", FleetTab.Alerts);
        }

        private void DrawTab(Rect rect, string label, FleetTab tab)
        {
            if (_tab == tab)
            {
                OperatorPanelTheme.Fill(rect, OperatorPanelTheme.Raised, 7f);
            }

            OperatorPanelTheme.Label(rect, label, 13, _tab == tab ? OperatorPanelTheme.Accent : OperatorPanelTheme.Muted,
                true, TextAnchor.MiddleCenter);
            if (GUI.Button(rect, GUIContent.none, GUIStyle.none) && _tab != tab)
            {
                OpenTab(tab);
            }
        }

        private void OpenTab(FleetTab tab)
        {
            _tab = tab;
            _scroll = Vector2.zero;
        }

        private void DrawFleetRows(Rect view)
        {
            float width = view.width - Gutter;
            var turbines = _world.Sorted(_world.Turbines);
            _scroll = OperatorPanelTheme.BeginScroll(view, _scroll,
                new Rect(0f, 0f, width, 27f + turbines.Count * (RowHeight + RowGap)));
            OperatorPanelTheme.Label(new Rect(0f, 0f, width, 21f),
                "Lowest health first", 12, OperatorPanelTheme.Muted);
            float y = 27f;
            foreach (TurbineView turbine in turbines)
            {
                DrawRow(new Rect(0f, y, width, RowHeight), turbine);
                y += RowHeight + RowGap;
            }

            GUI.EndScrollView();
        }

        private void DrawRow(Rect row, TurbineView turbine)
        {
            bool selected = turbine.Id == _world.SelectedTurbineId;
            FleetRiskRow data = turbine.Row;
            Color health = data != null ? OperatorPanelTheme.Health(data.health) : OperatorPanelTheme.Muted;
            Color card = selected || row.Contains(Event.current.mousePosition)
                ? OperatorPanelTheme.Raised : OperatorPanelTheme.Card;
            OperatorPanelTheme.Fill(row, selected ? OperatorPanelTheme.Accent : OperatorPanelTheme.Border, 10f);
            OperatorPanelTheme.Fill(OperatorPanelTheme.Inset(row, 1f), card, 9f);

            Rect inner = OperatorPanelTheme.Inset(row, 12f);
            var go = new Rect(inner.xMax - 61f, inner.y + 8f, 61f, 34f);
            float readingsWidth = go.x - inner.x - 12f;
            if (GUI.Button(new Rect(row.x, row.y, go.x - row.x - 5f, row.height), GUIContent.none, GUIStyle.none))
            {
                SelectionRequested?.Invoke(turbine.Id);
                OpenTab(FleetTab.Selected);
            }

            OperatorPanelTheme.Label(new Rect(inner.x, inner.y - 2f, readingsWidth - 53f, 24f),
                turbine.Id, 19, OperatorPanelTheme.Text, true);
            OperatorPanelTheme.Label(new Rect(inner.x + readingsWidth - 57f, inner.y - 2f, 57f, 24f),
                data != null ? $"{data.health:P0}" : "—", 18, health, true, TextAnchor.MiddleRight);
            string status = data == null ? "Awaiting telemetry" : OperatorPanelTheme.Readable(data.health_state);
            if (data?.event_count > 0 && readingsWidth >= 155f)
            {
                status += $"  ·  {data.event_count} {(data.event_count == 1 ? "event" : "events")}";
            }

            OperatorPanelTheme.Label(new Rect(inner.x, inner.y + 23f, readingsWidth, 18f),
                status, 12, OperatorPanelTheme.Muted);
            OperatorPanelTheme.Meter(new Rect(inner.x, inner.y + 46f, readingsWidth, 5f),
                data?.health ?? 0f, health);
            if (OperatorPanelTheme.Button(go, "Go  →"))
            {
                _world.TeleportTo(turbine.Id);
            }
        }

        private void DrawSelected(Rect view)
        {
            TurbineView turbine = _world.Turbines.Find(item => item.Id == _world.SelectedTurbineId);
            if (turbine == null)
            {
                OperatorPanelTheme.Label(view, "Select a turbine to see its readings.", 14, OperatorPanelTheme.Muted,
                    false, TextAnchor.UpperLeft, true);
                return;
            }

            FleetRiskRow risk = turbine.Row;
            TelemetryFrame frame = turbine.Client?.LastFrame;
            EnvironmentPayload environment = frame?.environment;
            bool live = turbine.Client?.Connected == true;
            string status = live ? "Live telemetry" : frame != null ? "Last received readings" : "Awaiting telemetry";
            float? health = risk?.health;
            if (!health.HasValue && frame?.components?.Length > 0)
            {
                health = frame.WorstHealth();
            }

            float width = view.width - Gutter;
            bool twoColumns = width >= 290f;
            float contentHeight = 133f + 3f * 28f + (twoColumns ? 7f : 14f) * 69f;
            _scroll = OperatorPanelTheme.BeginScroll(view, _scroll, new Rect(0f, 0f, width, contentHeight));
            OperatorPanelTheme.Fill(new Rect(0f, 0f, width, 120f), OperatorPanelTheme.Card, 11f);
            OperatorPanelTheme.Label(new Rect(13f, 9f, width - 110f, 34f),
                $"Turbine {turbine.Id}", 23, OperatorPanelTheme.Text, true);
            if (health.HasValue)
            {
                OperatorPanelTheme.Chip(new Rect(width - 91f, 14f, 78f, 26f), $"{health.Value:P0}",
                    OperatorPanelTheme.Health(health.Value));
            }

            OperatorPanelTheme.Label(new Rect(13f, 44f, width - 26f, 22f),
                status, 13, live ? OperatorPanelTheme.Healthy : OperatorPanelTheme.Muted);
            float actionWidth = (width - 34f) / 2f;
            if (OperatorPanelTheme.Button(new Rect(13f, 74f, actionWidth, 34f), "Go to turbine"))
            {
                _world.TeleportTo(turbine.Id);
            }

            if (OperatorPanelTheme.Button(new Rect(actionWidth + 21f, 74f, actionWidth, 34f), "Inspect  →", primary: true)
                && _world.TeleportTo(turbine.Id))
            {
                _world.Inspection?.Enter(turbine.Id);
            }

            float y = 131f;
            DrawMetrics(width, twoColumns, ref y, "Condition",
                ("Health state", OperatorPanelTheme.Readable(risk?.health_state)),
                ("Failure forecast", risk?.days_to_critical > 0f
                    ? $"{risk.days_to_critical:0.0} days" : OperatorPanelTheme.Readable(risk?.ttf_band)),
                ("Risk score", risk != null ? $"{risk.risk_score:P0}" : "—"),
                ("Fleet rank", risk?.rank > 0 ? risk.rank.ToString() : "—"),
                ("Active events", risk != null ? risk.event_count.ToString() : "—"),
                ("Distance", $"{Vector3.Distance(_world.AvatarPosition, turbine.WorldPosition):N0} m"));
            DrawMetrics(width, twoColumns, ref y, "Operating readings",
                ("Wind speed", environment == null ? "—" : $"{environment.wind_speed_ms:0.0} m/s"),
                ("Rotor speed", environment == null ? "—" : $"{environment.rotor_rpm:0.0} rpm"),
                ("Active power", environment == null ? "—" : $"{environment.active_power_kw:N0} kW"),
                ("Rated power", turbine.Info?.rated_power > 0f ? $"{turbine.Info.rated_power:N0} kW" : "—"),
                ("Ambient temperature", environment == null ? "—" : $"{environment.ambient_temp_c:0.0} °C"),
                ("Yaw", environment == null ? "—" : $"{environment.yaw_deg:0.0}°"));
            DrawMetrics(width, twoColumns, ref y, "Telemetry",
                ("Asset time", frame == null ? "—" : $"{frame.asset_time_h:N0} h"),
                ("Sample", frame == null ? "—" : frame.tick.ToString()));
            GUI.EndScrollView();
        }

        private static void DrawMetrics(float width, bool twoColumns, ref float y, string heading,
            params (string Label, string Value)[] readings)
        {
            OperatorPanelTheme.Label(new Rect(0f, y, width, 24f), heading, 15, OperatorPanelTheme.Text, true);
            y += 28f;
            float tileWidth = twoColumns ? (width - 8f) * 0.5f : width;
            for (int i = 0; i < readings.Length; i++)
            {
                float x = twoColumns && i % 2 == 1 ? tileWidth + 8f : 0f;
                Metric(new Rect(x, y, tileWidth, 61f), readings[i].Label, readings[i].Value, OperatorPanelTheme.Text);
                if (!twoColumns || i % 2 == 1 || i == readings.Length - 1)
                {
                    y += 69f;
                }
            }
        }

        private static void Metric(Rect rect, string caption, string value, Color color)
        {
            OperatorPanelTheme.Fill(rect, OperatorPanelTheme.Card, 8f);
            OperatorPanelTheme.Label(new Rect(rect.x + 10f, rect.y + 5f, rect.width - 20f, 19f),
                caption, 12, OperatorPanelTheme.Muted);
            OperatorPanelTheme.Label(new Rect(rect.x + 10f, rect.y + 23f, rect.width - 20f, rect.height - 26f),
                value, 19, color, true);
        }

        private void DrawAlertFeed(Rect view)
        {
            IReadOnlyList<FleetAlert> alerts = _world.RecentAlerts;
            if (alerts.Count == 0)
            {
                var empty = new Rect(view.x, view.y, view.width, 62f);
                OperatorPanelTheme.Fill(empty, OperatorPanelTheme.Card, 9f);
                OperatorPanelTheme.Label(OperatorPanelTheme.Inset(empty, 13f),
                    "No recent alerts", 15, OperatorPanelTheme.Muted);
                return;
            }

            float width = view.width - Gutter;
            GUIStyle wrapped = OperatorPanelTheme.LabelStyle(14, wrap: true);
            float height = 0f;
            foreach (FleetAlert alert in alerts)
            {
                height += wrapped.CalcHeight(new GUIContent(alert.Headline), width - 28f) + 51f;
            }

            _scroll = OperatorPanelTheme.BeginScroll(view, _scroll, new Rect(0f, 0f, width, height));
            float y = 0f;
            foreach (FleetAlert alert in alerts)
            {
                float lineHeight = wrapped.CalcHeight(new GUIContent(alert.Headline), width - 28f);
                OperatorPanelTheme.Fill(new Rect(0f, y, width, lineHeight + 43f), OperatorPanelTheme.Card, 9f);
                OperatorPanelTheme.Label(new Rect(14f, y + 7f, width - 28f, 22f),
                    $"Turbine {alert.turbine_id}", 14, OperatorPanelTheme.Warning, true);
                OperatorPanelTheme.Label(new Rect(14f, y + 31f, width - 28f, lineHeight),
                    alert.Headline, 14, OperatorPanelTheme.Text, wrap: true);
                y += lineHeight + 51f;
            }

            GUI.EndScrollView();
        }

        private void DrawMinimap()
        {
            const float header = 44f;
            const float footer = 32f;
            const float pad = 12f;
            const float cornerRadius = 10f;

            float right = OperatorPanelTheme.Width - Margin;
            float leftReserved = _fleetVisible ? PanelWidth : 148f;
            float available = right - (Margin + leftReserved + 16f);
            float maxPanelHeight = OperatorPanelTheme.Height - Margin * 2f;
            float width = Mathf.Min(344f, Mathf.Min(available, maxPanelHeight - header - footer + pad * 2f));
            if (width < 180f)
            {
                return;
            }

            float inner = width - pad * 2f;
            float height = header + inner + footer;
            var panel = new Rect(right - width, Margin, width, height);
            _hitRects.Add(panel);

            OperatorPanelTheme.PanelFrame(panel);

            // Header: title + compact mode / fleet badge.
            OperatorPanelTheme.Label(new Rect(panel.x + 14f, panel.y + 8f, width - 140f, 26f),
                "Site map", 16, OperatorPanelTheme.Text, true);

            bool drone = _world.Avatar != null && _world.Avatar.IsDrone;
            string modeLabel = drone ? "DRONE" : $"{_world.Turbines.Count} TURBINES";
            Color modeColour = drone ? OperatorPanelTheme.Accent : OperatorPanelTheme.Muted;
            OperatorPanelTheme.Chip(new Rect(panel.xMax - 112f, panel.y + 10f, 98f, 22f), modeLabel, modeColour);

            EnsureMapTextures();

            var map = new Rect(panel.x + pad, panel.y + header, inner, inner);
            Vector2 center = new Vector2(_world.SiteCenter.x, _world.SiteCenter.y);
            float extent = Mathf.Max(60f, _world.SiteExtent);

            if (_mapTexture != null)
            {
                GUI.color = Color.white;
                GUI.DrawTexture(map, _mapTexture, ScaleMode.StretchToFill, false);
            }
            else
            {
                OperatorPanelTheme.Fill(map, OperatorPanelTheme.Card);
            }

            // Softly round the terrain corners into the panel background, then outline.
            DrawRoundedCorners(map, cornerRadius, OperatorPanelTheme.Panel);
            if (Event.current.type == EventType.Repaint)
            {
                GUI.DrawTexture(map, Texture2D.whiteTexture, ScaleMode.StretchToFill, true,
                    0f, OperatorPanelTheme.Border, 1f, cornerRadius);
            }

            // Reserve overlay bounds before placing markers & selected badge.
            var scaleRect = new Rect(map.x + 8f, map.yMax - 28f, 84f, 20f);
            var compassRect = new Rect(map.xMax - 30f, map.y + 8f, 22f, 22f);

            Vector2 pointer = Event.current.mousePosition;
            _mapPoints.Clear();
            Vector2? selectedPoint = null;
            TurbineView selectedTurbine = null;
            Vector2? hoveredPoint = null;
            TurbineView hoveredTurbine = null;
            float bestHoverSqr = 18f * 18f;

            // Compute positions & hover target first so interaction stays predictable.
            foreach (TurbineView turbine in _world.Turbines)
            {
                Vector2 point = MapPoint(turbine.WorldPosition, center, extent, map);
                _mapPoints.Add(point);

                float distSqr = (pointer - point).sqrMagnitude;
                if (distSqr <= bestHoverSqr)
                {
                    bestHoverSqr = distSqr;
                    hoveredPoint = point;
                    hoveredTurbine = turbine;
                }

                if (turbine.Id == _world.SelectedTurbineId)
                {
                    selectedPoint = point;
                    selectedTurbine = turbine;
                }
            }

            // Handle click-to-select and double-click-to-teleport on turbine markers.
            if (hoveredTurbine != null && Event.current.type == EventType.MouseDown && Event.current.button == 0)
            {
                if (Event.current.clickCount >= 2)
                {
                    _world.TeleportTo(hoveredTurbine.Id);
                }
                else
                {
                    SelectionRequested?.Invoke(hoveredTurbine.Id);
                }

                Event.current.Use();
            }

            // Draw player FOV / heading cone beneath the markers for clean layering.
            Vector3 avatar = _world.AvatarPosition;
            Vector2 self = MapPoint(avatar, center, extent, map);
            Vector2 drawn = ClearOfMarkers(self, map, 16f);
            float yaw = _world.Avatar != null ? _world.Avatar.transform.eulerAngles.y : 0f;

            DrawFovCone(drawn, yaw, drone ? 54f : 42f);

            // Draw turbine markers with soft shadow, dark pill backing, health ring and crisp glyph.
            for (int i = 0; i < _world.Turbines.Count; i++)
            {
                TurbineView turbine = _world.Turbines[i];
                Vector2 point = _mapPoints[i];
                bool selected = turbine == selectedTurbine;
                bool hovered = turbine == hoveredTurbine;
                Color status = turbine.Row == null
                    ? OperatorPanelTheme.Muted
                    : OperatorPanelTheme.Health(turbine.Row.health);

                if (selected)
                {
                    float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 3.2f);
                    GUI.color = new Color(OperatorPanelTheme.Accent.r, OperatorPanelTheme.Accent.g,
                        OperatorPanelTheme.Accent.b, 0.22f + 0.22f * pulse);
                    float haloSize = 38f + 6f * pulse;
                    GUI.DrawTexture(new Rect(point.x - haloSize * 0.5f, point.y - haloSize * 0.5f,
                        haloSize, haloSize), _softShadow);

                    GUI.color = new Color(OperatorPanelTheme.Accent.r, OperatorPanelTheme.Accent.g,
                        OperatorPanelTheme.Accent.b, 0.60f + 0.35f * pulse);
                    GUI.DrawTexture(new Rect(point.x - 18f, point.y - 18f, 36f, 36f), _selectionRing);
                }
                else if (hovered)
                {
                    GUI.color = new Color(1f, 1f, 1f, 0.40f);
                    GUI.DrawTexture(new Rect(point.x - 16f, point.y - 16f, 32f, 32f), _selectionRing);
                }

                // Soft grounding shadow.
                GUI.color = new Color(0f, 0f, 0f, 0.55f);
                GUI.DrawTexture(new Rect(point.x - 16f, point.y - 15f, 32f, 32f), _softShadow);

                // Dark navy badge disc.
                float badge = selected || hovered ? 30f : 27f;
                GUI.color = new Color(0.035f, 0.07f, 0.09f, 0.96f);
                GUI.DrawTexture(new Rect(point.x - badge * 0.5f, point.y - badge * 0.5f, badge, badge), _disc);

                // Health status ring around the disc.
                float ring = badge + 1f;
                GUI.color = new Color(status.r, status.g, status.b, selected ? 1f : 0.86f);
                GUI.DrawTexture(new Rect(point.x - ring * 0.5f, point.y - ring * 0.5f, ring, ring), _thinRing);

                // Crisp anti-aliased turbine silhouette inside.
                float glyph = selected || hovered ? 22f : 20f;
                GUI.color = new Color(0.96f, 0.98f, 0.94f);
                GUI.DrawTexture(new Rect(point.x - glyph * 0.5f, point.y - glyph * 0.5f, glyph, glyph),
                    _turbineIcon, ScaleMode.StretchToFill, true);
                GUI.color = Color.white;
            }

            // Tie nudged player marker back to its exact world coordinate.
            if ((drawn - self).sqrMagnitude > 1f)
            {
                DrawGuide(self, drawn, new Color(0.43f, 0.85f, 0.95f, 0.52f));
                GUI.color = new Color(0.43f, 0.85f, 0.95f, 0.92f);
                GUI.DrawTexture(new Rect(self.x - 2.5f, self.y - 2.5f, 5f, 5f), _disc);
                GUI.color = Color.white;
            }

            // Player marker: shadow, dark backing with accent rim, rotated chevron.
            GUI.color = new Color(0f, 0f, 0f, 0.60f);
            GUI.DrawTexture(new Rect(drawn.x - 14f, drawn.y - 13f, 28f, 28f), _softShadow);

            GUI.color = new Color(0.03f, 0.35f, 0.58f, 1f);
            GUI.DrawTexture(new Rect(drawn.x - 12f, drawn.y - 12f, 24f, 24f), _disc);

            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(drawn.x - 13f, drawn.y - 13f, 26f, 26f), _thinRing);

            GUI.color = Color.white;
            Matrix4x4 previous = GUI.matrix;
            // The arrow is drawn pointing north; the body's yaw is clockwise from
            // +z, which is also clockwise on a north-up map.
            RotateAroundPivot(yaw, drawn);
            GUI.DrawTexture(new Rect(drawn.x - 9f, drawn.y - 9f, 18f, 18f),
                _playerIcon, ScaleMode.StretchToFill, true);
            GUI.matrix = previous;
            GUI.color = Color.white;

            // Overlays drawn cleanly above FOV cone and markers.
            DrawCompassBadge(compassRect);
            DrawScaleBar(scaleRect, extent, map.width);

            // Selected turbine name pill drawn above glyphs.
            if (selectedTurbine != null && selectedPoint.HasValue)
            {
                Color selectedStatus = selectedTurbine.Row == null
                    ? OperatorPanelTheme.Muted
                    : OperatorPanelTheme.Health(selectedTurbine.Row.health);
                DrawMapBadge(selectedPoint.Value, selectedTurbine.Id, selectedStatus, drawn, map, scaleRect);
            }

            // Hover tooltip with health and distance.
            if (hoveredTurbine != null && hoveredPoint.HasValue && hoveredTurbine != selectedTurbine)
            {
                float distance = Vector3.Distance(avatar, hoveredTurbine.WorldPosition);
                string healthText = hoveredTurbine.Row != null ? $"{hoveredTurbine.Row.health:P0}" : "—";
                string tip = $"{hoveredTurbine.Id}  ·  {healthText}  ·  {distance:N0} m";
                Color tipStatus = hoveredTurbine.Row == null
                    ? OperatorPanelTheme.Muted
                    : OperatorPanelTheme.Health(hoveredTurbine.Row.health);
                DrawMapTooltip(hoveredPoint.Value, tip, tipStatus, map);
            }

            // Compact legend footer.
            DrawMapLegend(new Rect(panel.x + pad, map.yMax + 2f, inner, footer - 4f));
        }

        private void DrawRoundedCorners(Rect rect, float radius, Color colour)
        {
            if (_cornerMask == null || Event.current.type != EventType.Repaint)
            {
                return;
            }

            Color previous = GUI.color;
            GUI.color = colour;
            GUI.DrawTextureWithTexCoords(new Rect(rect.x, rect.y, radius, radius),
                _cornerMask, new Rect(0f, 1f, 1f, -1f), true);
            GUI.DrawTextureWithTexCoords(new Rect(rect.xMax - radius, rect.y, radius, radius),
                _cornerMask, new Rect(1f, 1f, -1f, -1f), true);
            GUI.DrawTextureWithTexCoords(new Rect(rect.x, rect.yMax - radius, radius, radius),
                _cornerMask, new Rect(0f, 0f, 1f, 1f), true);
            GUI.DrawTextureWithTexCoords(new Rect(rect.xMax - radius, rect.yMax - radius, radius, radius),
                _cornerMask, new Rect(1f, 0f, -1f, 1f), true);
            GUI.color = previous;
        }

        private void DrawCompassBadge(Rect rect)
        {
            OperatorPanelTheme.Fill(rect, new Color(0.04f, 0.08f, 0.12f, 0.80f), rect.width * 0.5f);
            if (Event.current.type == EventType.Repaint)
            {
                GUI.DrawTexture(rect, Texture2D.whiteTexture, ScaleMode.StretchToFill, true,
                    0f, new Color(1f, 1f, 1f, 0.16f), 1f, rect.width * 0.5f);
            }

            GUI.color = OperatorPanelTheme.Accent;
            GUI.DrawTexture(new Rect(rect.center.x - 1.5f, rect.y + 3f, 3f, 3f), _disc);
            GUI.color = Color.white;
            OperatorPanelTheme.Label(new Rect(rect.x, rect.y + 4f, rect.width, rect.height - 4f),
                "N", 10, OperatorPanelTheme.Text, true, TextAnchor.MiddleCenter);
        }

        private static void DrawScaleBar(Rect rect, float extent, float mapWidth)
        {
            float metresPerPixel = (extent * 2f) / Mathf.Max(1f, mapWidth);
            float targetMetres = 52f * metresPerPixel;
            float niceMetres = NiceScaleDistance(targetMetres);
            float barWidth = Mathf.Clamp(niceMetres / Mathf.Max(0.001f, metresPerPixel), 26f, rect.width - 14f);
            string label = niceMetres >= 1000f ? $"{niceMetres / 1000f:0.#} km" : $"{niceMetres:0} m";

            float pillWidth = Mathf.Max(barWidth + 14f, 52f);
            var pill = new Rect(rect.x, rect.y, pillWidth, rect.height);
            OperatorPanelTheme.Fill(pill, new Color(0.04f, 0.08f, 0.12f, 0.78f), 6f);

            float barX = pill.x + (pill.width - barWidth) * 0.5f;
            float barY = pill.yMax - 5f;
            Color barColour = new Color(0.86f, 0.93f, 0.97f, 0.80f);
            OperatorPanelTheme.Fill(new Rect(barX, barY, barWidth, 1.5f), barColour);
            OperatorPanelTheme.Fill(new Rect(barX, barY - 2.5f, 1.5f, 4f), barColour);
            OperatorPanelTheme.Fill(new Rect(barX + barWidth - 1.5f, barY - 2.5f, 1.5f, 4f), barColour);

            OperatorPanelTheme.Label(new Rect(pill.x, pill.y + 1f, pill.width, pill.height - 7f),
                label, 10, new Color(0.88f, 0.94f, 0.98f, 0.90f), true, TextAnchor.MiddleCenter);
        }

        private static float NiceScaleDistance(float raw)
        {
            float[] steps = { 25f, 50f, 100f, 200f, 250f, 500f, 1000f, 2000f };
            float chosen = steps[0];
            foreach (float step in steps)
            {
                if (step <= raw * 1.25f)
                {
                    chosen = step;
                }
            }

            return chosen;
        }

        private void DrawFovCone(Vector2 origin, float yaw, float radius)
        {
            if (_fovCone == null || Event.current.type != EventType.Repaint)
            {
                return;
            }

            Matrix4x4 previous = GUI.matrix;
            Color previousColour = GUI.color;
            RotateAroundPivot(yaw, origin);
            GUI.color = new Color(OperatorPanelTheme.Accent.r, OperatorPanelTheme.Accent.g,
                OperatorPanelTheme.Accent.b, 0.36f);
            GUI.DrawTexture(new Rect(origin.x - radius, origin.y - radius, radius * 2f, radius * 2f),
                _fovCone, ScaleMode.StretchToFill, true);
            GUI.matrix = previous;
            GUI.color = previousColour;
        }

        private void DrawMapLegend(Rect rect)
        {
            float gap = rect.width < 235f ? 7f : 11f;
            float x = rect.x + 2f;
            float cy = rect.center.y;
            x = DrawLegendItem(x, cy, rect.xMax, gap, OperatorPanelTheme.Healthy, "Healthy", false);
            x = DrawLegendItem(x, cy, rect.xMax, gap, OperatorPanelTheme.Warning, "Warn", false);
            x = DrawLegendItem(x, cy, rect.xMax, gap, OperatorPanelTheme.Critical, "Crit", false);
            DrawLegendItem(x, cy, rect.xMax, gap, OperatorPanelTheme.Accent, "You", true);
        }

        private float DrawLegendItem(float x, float cy, float maxX, float gap, Color colour, string label, bool isArrow)
        {
            float textWidth = OperatorPanelTheme.LabelStyle(11).CalcSize(new GUIContent(label)).x + 2f;
            if (x + 11f + textWidth > maxX)
            {
                return x;
            }

            if (isArrow && _playerIcon != null)
            {
                GUI.color = colour;
                GUI.DrawTexture(new Rect(x, cy - 4.5f, 9f, 9f), _playerIcon, ScaleMode.StretchToFill, true);
                GUI.color = Color.white;
            }
            else if (_disc != null)
            {
                GUI.color = colour;
                GUI.DrawTexture(new Rect(x, cy - 3.5f, 7f, 7f), _disc);
                GUI.color = Color.white;
            }

            OperatorPanelTheme.Label(new Rect(x + 11f, cy - 8f, textWidth, 16f),
                label, 11, OperatorPanelTheme.Muted, false, TextAnchor.MiddleLeft);
            return x + 11f + textWidth + gap;
        }

        /// <summary>
        /// Push a marker clear of the turbine glyphs while keeping it inside the
        /// map. Two overlapping badges at this scale read as one blob, so the
        /// arrow is moved outwards rather than drawn on top of the icon.
        /// </summary>
        private Vector2 ClearOfMarkers(Vector2 marker, Rect map, float inset)
        {
            const float clearance = 30f;
            Vector2 moved = marker;

            foreach (Vector2 other in _mapPoints)
            {
                Vector2 delta = moved - other;
                float distance = delta.magnitude;
                if (distance >= clearance)
                {
                    continue;
                }

                if (distance < 0.01f)
                {
                    delta = Vector2.down;
                    distance = 1f;
                }

                moved = other + delta / distance * clearance;
            }

            return new Vector2(
                Mathf.Clamp(moved.x, map.x + inset, map.xMax - inset),
                Mathf.Clamp(moved.y, map.y + inset, map.yMax - inset));
        }

        /// <summary>The selected machine's name pill, placed where it collides with nothing.</summary>
        private void DrawMapBadge(Vector2 point, string id, Color status, Vector2 player, Rect map, Rect scaleRect)
        {
            float width = Mathf.Max(52f, 26f + id.Length * 7f);
            const float height = 21f;
            float x = Mathf.Clamp(point.x - width * 0.5f, map.x + 6f, map.xMax - width - 6f);

            float below = point.y + 19f;
            float above = point.y - 19f - height;
            bool roomAbove = above >= map.y + 6f;
            bool roomBelow = below + height <= map.yMax - 6f;
            float y = roomAbove ? above : below;

            var playerZone = new Rect(player.x - 14f, player.y - 14f, 28f, 28f);
            var candidate = new Rect(x, y, width, height);
            if (candidate.Overlaps(playerZone) || candidate.Overlaps(scaleRect))
            {
                float alternate = roomAbove ? below : above;
                var flipped = new Rect(x, alternate, width, height);
                if (alternate >= map.y + 6f && alternate + height <= map.yMax - 6f &&
                    !flipped.Overlaps(playerZone) && !flipped.Overlaps(scaleRect))
                {
                    y = alternate;
                }
                else
                {
                    float side = point.x + 20f;
                    if (side + width > map.xMax - 6f)
                    {
                        side = point.x - 20f - width;
                    }

                    x = Mathf.Clamp(side, map.x + 6f, map.xMax - width - 6f);
                    y = roomBelow ? below : above;
                }
            }

            var rect = new Rect(x, y, width, height);
            OperatorPanelTheme.Fill(rect, new Color(0.04f, 0.08f, 0.12f, 0.94f), height * 0.5f);
            if (Event.current.type == EventType.Repaint)
            {
                GUI.DrawTexture(rect, Texture2D.whiteTexture, ScaleMode.StretchToFill, true,
                    0f, new Color(OperatorPanelTheme.Accent.r, OperatorPanelTheme.Accent.g,
                        OperatorPanelTheme.Accent.b, 0.72f), 1f, height * 0.5f);
            }

            if (_disc != null)
            {
                GUI.color = status;
                GUI.DrawTexture(new Rect(rect.x + 8f, rect.center.y - 3f, 6f, 6f), _disc);
                GUI.color = Color.white;
            }

            OperatorPanelTheme.Label(new Rect(rect.x + 17f, rect.y, rect.width - 23f, rect.height),
                id, 11, OperatorPanelTheme.Text, true, TextAnchor.MiddleCenter);
        }

        private void DrawMapTooltip(Vector2 point, string text, Color status, Rect map)
        {
            float width = OperatorPanelTheme.LabelStyle(11, true).CalcSize(new GUIContent(text)).x + 28f;
            const float height = 22f;
            float x = Mathf.Clamp(point.x - width * 0.5f, map.x + 6f, map.xMax - width - 6f);
            float y = point.y - 20f - height;
            if (y < map.y + 6f)
            {
                y = point.y + 20f;
            }

            var rect = new Rect(x, y, width, height);
            OperatorPanelTheme.Fill(rect, new Color(0.04f, 0.08f, 0.12f, 0.95f), 7f);
            if (Event.current.type == EventType.Repaint)
            {
                GUI.DrawTexture(rect, Texture2D.whiteTexture, ScaleMode.StretchToFill, true,
                    0f, new Color(status.r, status.g, status.b, 0.65f), 1f, 7f);
            }

            if (_disc != null)
            {
                GUI.color = status;
                GUI.DrawTexture(new Rect(rect.x + 8f, rect.center.y - 3f, 6f, 6f), _disc);
                GUI.color = Color.white;
            }

            OperatorPanelTheme.Label(new Rect(rect.x + 18f, rect.y, rect.width - 24f, rect.height),
                text, 11, OperatorPanelTheme.Text, true, TextAnchor.MiddleLeft);
        }

        /// <summary>A one-pixel hairline between two points on the map.</summary>
        private static void DrawGuide(Vector2 from, Vector2 to, Color colour)
        {
            Vector2 delta = to - from;
            float length = delta.magnitude;
            if (length < 0.5f)
            {
                return;
            }

            float angle = Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg;
            Matrix4x4 previousMatrix = GUI.matrix;
            Color previousColour = GUI.color;
            RotateAroundPivot(angle, from);
            GUI.color = colour;
            GUI.DrawTexture(new Rect(from.x, from.y - 0.5f, length, 1f), Texture2D.whiteTexture);
            GUI.matrix = previousMatrix;
            GUI.color = previousColour;
        }

        /// <summary>
        /// Rotate around a pivot in the current (scaled) GUI space. Unlike
        /// <see cref="GUIUtility.RotateAroundPivot"/>, this keeps the pivot aligned
        /// when <see cref="GUI.matrix"/> carries a layout scale.
        /// </summary>
        private static void RotateAroundPivot(float angle, Vector2 pivot)
        {
            GUI.matrix *= Matrix4x4.Translate(new Vector3(pivot.x, pivot.y, 0f))
                          * Matrix4x4.Rotate(Quaternion.Euler(0f, 0f, angle))
                          * Matrix4x4.Translate(new Vector3(-pivot.x, -pivot.y, 0f));
        }

        private static Vector2 MapPoint(Vector3 world, Vector2 center, float extent, Rect map)
        {
            float u = Mathf.InverseLerp(center.x - extent, center.x + extent, world.x);
            // North (+z) is up, and GUI y grows down, so the north end maps to the
            // top of the rect.
            float v = Mathf.InverseLerp(center.y - extent, center.y + extent, world.z);
            return new Vector2(map.x + u * map.width, map.y + (1f - v) * map.height);
        }

        /// <summary>
        /// Build the baked terrain image and the map glyphs the first time the
        /// panel draws. Everything is generated from the same site data as the
        /// world, so there is no second asset to keep in sync.
        /// </summary>
        private void EnsureMapTextures()
        {
            if (_disc == null)
            {
                _disc = BuildDisc(64);
            }

            if (_softShadow == null)
            {
                _softShadow = BuildSoftShadow(64);
            }

            if (_thinRing == null)
            {
                _thinRing = BuildRing(64, 3.6f);
            }

            if (_selectionRing == null)
            {
                _selectionRing = BuildRing(64, 4.2f);
            }

            if (_turbineIcon == null)
            {
                _turbineIcon = BuildTurbineGlyph(64);
            }

            if (_playerIcon == null)
            {
                _playerIcon = BuildPlayerArrow(64);
            }

            if (_fovCone == null)
            {
                _fovCone = BuildFovCone(96);
            }

            if (_cornerMask == null)
            {
                _cornerMask = BuildCornerMask(24);
            }

            if (_mapTexture != null || _world.Site == null)
            {
                return;
            }

            var positions = new List<Vector2>(_world.Turbines.Count);
            foreach (TurbineView view in _world.Turbines)
            {
                positions.Add(new Vector2(view.WorldPosition.x, view.WorldPosition.z));
            }

            var trees = new List<Vector3>();
            for (int i = 0; i < ObstacleField.Count; i++)
            {
                // Conifer footprints are larger than the boulder footprints.
                if (ObstacleField.Radius(i) > 2f)
                {
                    trees.Add(ObstacleField.Position(i));
                }
            }

            _mapTexture = SiteMap.Build(_world.Site, positions,
                new Vector2(_world.SiteCenter.x, _world.SiteCenter.y),
                Mathf.Max(60f, _world.SiteExtent), trees);
        }

        private static Texture2D BuildDisc(int size)
        {
            var pixels = ClearPixels(size);
            float centre = (size - 1) * 0.5f;
            float radius = size * 0.5f - 1.5f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float distance = Vector2.Distance(new Vector2(x, y), new Vector2(centre, centre));
                    float alpha = Mathf.Clamp01(radius - distance + 0.5f);
                    if (alpha > 0f)
                    {
                        pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                    }
                }
            }

            return MakeTexture(pixels, size, "MapDisc");
        }

        private static Texture2D BuildSoftShadow(int size)
        {
            var pixels = ClearPixels(size);
            float centre = (size - 1) * 0.5f;
            float radius = size * 0.5f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float t = Mathf.Clamp01(Vector2.Distance(new Vector2(x, y), new Vector2(centre, centre)) / radius);
                    float alpha = Mathf.Pow(1f - t, 2.2f);
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }

            return MakeTexture(pixels, size, "MapSoftShadow");
        }

        private static Texture2D BuildRing(int size, float thickness)
        {
            var pixels = ClearPixels(size);
            float centre = (size - 1) * 0.5f;
            float mid = size * 0.5f - thickness * 0.5f - 1.5f;
            float half = thickness * 0.5f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float distance = Vector2.Distance(new Vector2(x, y), new Vector2(centre, centre));
                    float alpha = Mathf.Clamp01(half - Mathf.Abs(distance - mid) + 0.6f);
                    if (alpha > 0f)
                    {
                        pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                    }
                }
            }

            return MakeTexture(pixels, size, "MapRing");
        }

        /// <summary>A smooth anti-aliased tower and three-bladed rotor mask.</summary>
        private static Texture2D BuildTurbineGlyph(int size)
        {
            var coverage = new float[size * size];
            float centre = (size - 1) * 0.5f;
            float hubY = size * 0.61f;
            float baseY = size * 0.12f;

            DrawLineAA(coverage, size, centre, baseY, centre, hubY, size * 0.052f);
            DrawLineAA(coverage, size, centre - size * 0.13f, baseY, centre + size * 0.13f, baseY, size * 0.045f);
            for (int blade = 0; blade < 3; blade++)
            {
                float angle = (90f + blade * 120f) * Mathf.Deg2Rad;
                float bx = centre + Mathf.Cos(angle) * size * 0.34f;
                float by = hubY + Mathf.Sin(angle) * size * 0.34f;
                DrawTaperedLineAA(coverage, size, centre, hubY, bx, by, size * 0.062f, size * 0.028f);
            }

            DrawDiscAA(coverage, size, centre, hubY, size * 0.072f);

            var pixels = new Color32[size * size];
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(Mathf.Clamp01(coverage[i]) * 255f));
            }

            return MakeTexture(pixels, size, "MapTurbine");
        }

        /// <summary>A sleek anti-aliased navigation chevron pointing north.</summary>
        private static Texture2D BuildPlayerArrow(int size)
        {
            var pixels = ClearPixels(size);
            var tip = new Vector2((size - 1) * 0.5f, size * 0.90f);
            var left = new Vector2(size * 0.14f, size * 0.14f);
            var right = new Vector2(size * 0.86f, size * 0.14f);
            var notch = new Vector2((size - 1) * 0.5f, size * 0.31f);

            const int samples = 3;
            const float inv = 1f / samples;
            const float weight = 1f / (samples * samples);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float hit = 0f;
                    for (int sy = 0; sy < samples; sy++)
                    {
                        for (int sx = 0; sx < samples; sx++)
                        {
                            float px = x + (sx + 0.5f) * inv;
                            float py = y + (sy + 0.5f) * inv;
                            if (InsideTriangle(px, py, tip, left, notch) ||
                                InsideTriangle(px, py, tip, notch, right))
                            {
                                hit += weight;
                            }
                        }
                    }

                    if (hit > 0f)
                    {
                        pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(hit * 255f));
                    }
                }
            }

            return MakeTexture(pixels, size, "MapPlayer");
        }

        /// <summary>A soft directional field-of-view cone pointing north (+y).</summary>
        private static Texture2D BuildFovCone(int size)
        {
            var pixels = ClearPixels(size);
            float centre = (size - 1) * 0.5f;
            float radius = size * 0.5f;
            const float halfCone = 34f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x - centre;
                    float dy = y - centre;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);
                    if (dist <= 0.5f || dist >= radius)
                    {
                        continue;
                    }

                    // Angle measured from straight north (+y).
                    float angle = Mathf.Abs(Mathf.Atan2(dx, dy) * Mathf.Rad2Deg);
                    float angular = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(halfCone - 12f, halfCone, angle));
                    float radial = Mathf.Pow(1f - dist / radius, 1.85f);
                    float innerFade = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(2f, 10f, dist));
                    float alpha = angular * radial * innerFade;
                    if (alpha > 0.002f)
                    {
                        pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                    }
                }
            }

            return MakeTexture(pixels, size, "MapFovCone");
        }

        /// <summary>An anti-aliased bottom-left inverse rounded corner cutout.</summary>
        private static Texture2D BuildCornerMask(int size)
        {
            var pixels = ClearPixels(size);
            float r = size;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x + 0.5f) - r;
                    float dy = (y + 0.5f) - r;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);
                    float alpha = Mathf.Clamp01(dist - r + 0.5f);
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }

            return MakeTexture(pixels, size, "MapCornerMask");
        }

        private static void DrawDiscAA(float[] coverage, int size, float cx, float cy, float radius)
        {
            int minX = Mathf.Max(0, Mathf.FloorToInt(cx - radius - 1.5f));
            int maxX = Mathf.Min(size - 1, Mathf.CeilToInt(cx + radius + 1.5f));
            int minY = Mathf.Max(0, Mathf.FloorToInt(cy - radius - 1.5f));
            int maxY = Mathf.Min(size - 1, Mathf.CeilToInt(cy + radius + 1.5f));

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    float dx = x + 0.5f - cx;
                    float dy = y + 0.5f - cy;
                    float a = Mathf.Clamp01(radius - Mathf.Sqrt(dx * dx + dy * dy) + 0.5f);
                    int idx = y * size + x;
                    if (a > coverage[idx])
                    {
                        coverage[idx] = a;
                    }
                }
            }
        }

        private static void DrawLineAA(float[] coverage, int size,
            float x0, float y0, float x1, float y1, float width)
        {
            DrawTaperedLineAA(coverage, size, x0, y0, x1, y1, width, width);
        }

        private static void DrawTaperedLineAA(float[] coverage, int size,
            float x0, float y0, float x1, float y1, float startWidth, float endWidth)
        {
            float maxWidth = Mathf.Max(startWidth, endWidth);
            int minX = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(x0, x1) - maxWidth - 1.5f));
            int maxX = Mathf.Min(size - 1, Mathf.CeilToInt(Mathf.Max(x0, x1) + maxWidth + 1.5f));
            int minY = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(y0, y1) - maxWidth - 1.5f));
            int maxY = Mathf.Min(size - 1, Mathf.CeilToInt(Mathf.Max(y0, y1) + maxWidth + 1.5f));

            float dx = x1 - x0;
            float dy = y1 - y0;
            float lengthSqr = dx * dx + dy * dy;

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    float t = lengthSqr <= 0f
                        ? 0f
                        : Mathf.Clamp01(((x + 0.5f - x0) * dx + (y + 0.5f - y0) * dy) / lengthSqr);
                    float ex = x0 + t * dx - (x + 0.5f);
                    float ey = y0 + t * dy - (y + 0.5f);
                    float half = Mathf.Lerp(startWidth, endWidth, t) * 0.5f;
                    float a = Mathf.Clamp01(half - Mathf.Sqrt(ex * ex + ey * ey) + 0.5f);
                    int idx = y * size + x;
                    if (a > coverage[idx])
                    {
                        coverage[idx] = a;
                    }
                }
            }
        }

        private static bool InsideTriangle(float px, float py, Vector2 a, Vector2 b, Vector2 c)
        {
            float d1 = Edge(px, py, a, b);
            float d2 = Edge(px, py, b, c);
            float d3 = Edge(px, py, c, a);
            bool negative = d1 < 0f || d2 < 0f || d3 < 0f;
            bool positive = d1 > 0f || d2 > 0f || d3 > 0f;
            return !(negative && positive);
        }

        private static float Edge(float px, float py, Vector2 a, Vector2 b)
        {
            return (px - b.x) * (a.y - b.y) - (a.x - b.x) * (py - b.y);
        }

        private static Color32[] ClearPixels(int size)
        {
            var pixels = new Color32[size * size];
            var clear = new Color32(255, 255, 255, 0);
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i] = clear;
            }

            return pixels;
        }

        private static Texture2D MakeTexture(Color32[] pixels, int size, string name)
        {
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = name,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            texture.SetPixels32(pixels);
            texture.Apply(false, false);
            return texture;
        }

        private void OnDestroy()
        {
            DestroyTexture(_mapTexture);
            DestroyTexture(_turbineIcon);
            DestroyTexture(_playerIcon);
            DestroyTexture(_fovCone);
            DestroyTexture(_disc);
            DestroyTexture(_softShadow);
            DestroyTexture(_thinRing);
            DestroyTexture(_selectionRing);
            DestroyTexture(_cornerMask);
        }

        private static void DestroyTexture(Texture2D texture)
        {
            if (texture == null)
            {
                return;
            }

            if (Application.isPlaying)
            {
                Destroy(texture);
            }
            else
            {
                DestroyImmediate(texture);
            }
        }

        private void DrawControls()
        {
            bool drone = _world.Avatar != null && _world.Avatar.IsDrone;
            string controls = drone
                ? "WASD Fly   ·   Shift Boost   ·   Alt Rise   ·   Ctrl Descend   ·   V Land   ·   O Fleet"
                : "WASD Move   ·   Shift Run   ·   C Camera   ·   V Drone   ·   O Fleet   ·   Esc Release pointer";
            if (OperatorPanelTheme.Width < 580f)
            {
                controls = drone ? "WASD Fly   ·   V Land   ·   O Fleet"
                    : "WASD Move   ·   V Drone   ·   O Fleet";
            }

            float width = Mathf.Min(OperatorPanelTheme.Width - Margin * 2f,
                OperatorPanelTheme.LabelStyle(13).CalcSize(new GUIContent(controls)).x + 26f);
            var plate = new Rect(Margin, OperatorPanelTheme.Height - Margin - ControlsHeight, width, ControlsHeight);
            _hitRects.Add(plate);
            OperatorPanelTheme.PanelFrame(plate);
            OperatorPanelTheme.Label(OperatorPanelTheme.Inset(plate, 9f), controls, 13, OperatorPanelTheme.Text,
                false, TextAnchor.MiddleCenter);
        }
    }
}
