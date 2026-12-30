using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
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

    /// <summary>
    /// The operator's window: a risk-sorted list of the site's machines with a
    /// teleport button each, the fleet alert feed, a minimap and the way back to
    /// the map.
    ///
    /// Sorting is by risk (worst first) and always is: the fleet is only worth
    /// listing if the top row is the problem.
    ///
    /// Drawn in the same language as <see cref="HudOverlay"/> — one translucent
    /// panel per job, an amber accent rule, health expressed as a bar and a rail
    /// rather than a number in a box — because the two are on screen together and
    /// a fleet list that looked like a different program would read as a debug
    /// leftover.
    /// </summary>
    public sealed class SiteFleetPanel : MonoBehaviour
    {
        private const float RowHeight = 60f;
        private const float RowGap = 8f;
        private const float ListWidth = 460f;
        private const float ListMaxHeight = 420f;
        private const float MapSize = 420f;
        private const float Margin = 20f;
        private const float AccentBarHeight = 3f;
        private const float FooterHeight = 50f;
        private const float HeaderHeight = 161f;
        private const float GoWidth = 68f;
        private const float StatTileGap = 8f;
        private const float ReadingHeight = 36f;

        /// <summary>
        /// Space kept clear at the bottom of the window for the control hint, so
        /// a tall panel gives up list rows rather than growing over it.
        /// </summary>
        private const float BottomClearance = 48f;

        private static readonly Color PanelFill = new Color(0.04f, 0.05f, 0.07f, 0.96f);
        private static readonly Color Accent = new Color(1f, 0.78f, 0.30f);
        private static readonly Color Muted = new Color(0.62f, 0.66f, 0.72f);
        private static readonly Color Faint = new Color(0.44f, 0.48f, 0.54f);
        private static readonly Color TrackFill = new Color(1f, 1f, 1f, 0.10f);
        private static readonly Color PlateFill = new Color(1f, 1f, 1f, 0.08f);

        private SiteWorldController _world;
        private enum FleetTab { Turbines, Selected, Alerts }

        private FleetTab _tab;
        private Vector2 _scroll;
        private GUIStyle _header;
        private GUIStyle _section;
        private GUIStyle _small;
        private GUIStyle _chip;
        private GUIStyle _faint;
        private GUIStyle _mapLabel;
        private GUIStyle _eyebrow;
        private GUIStyle _statCaption;
        private GUIStyle _statValue;
        private GUIStyle _rowId;
        private GUIStyle _rowBand;
        private GUIStyle _rowPercent;
        private GUIStyle _go;
        private readonly List<Rect> _hitRects = new List<Rect>();
        private readonly List<Vector2> _mapPoints = new List<Vector2>();
        private GUIStyle _wrapped;
        private GUIStyle _value;

        private Texture2D _mapTexture;
        private Texture2D _turbineIcon;
        private Texture2D _playerIcon;
        private Texture2D _disc;
        private Texture2D _selectionRing;

        /// <summary>Called when the operator picks a machine that is not selected.</summary>
        public event Action<string> SelectionRequested;

        /// <summary>True when the pointer is over this panel, so clicks belong to it.</summary>
        public bool PointerOver { get; private set; }

        public void Bind(SiteWorldController world)
        {
            _world = world;

            // Bake the map while the world is still loading rather than on the
            // first OnGUI pass, where the cost would show up as a hitch on the
            // frame the operator starts walking.
            EnsureMapTextures();
        }

        private void OnGUI()
        {
            _hitRects.Clear();
            PointerOver = false;

            if (_world == null || !_world.IsReady || BackendDialog.IsOpen || _world.Inspection?.IsActive == true)
            {
                return;
            }

            DrawFleet();

            if (_world.AppState.Settings.minimapEnabled)
            {
                DrawMinimap();
            }

            DrawReturn();

            Vector2 pointer = Event.current.mousePosition;
            foreach (Rect rect in _hitRects)
            {
                if (rect.Contains(pointer))
                {
                    PointerOver = true;
                    return;
                }
            }
        }

        /// <summary>
        /// Panel width, capped so it never runs off a narrow Game view. The map
        /// measures its own space against this rather than the authored constant.
        /// </summary>
        private float PanelWidth => Mathf.Min(ListWidth, Mathf.Max(280f, Screen.width - Margin * 2f));

        private void DrawFleet()
        {
            List<TurbineView> turbines = _world.Turbines;
            int atRisk = turbines.Count(view => FleetRisk.IsAtRisk(view.Row));
            int known = turbines.Count(view => view.Row != null);
            float worst = turbines.Where(view => view.Row != null).Select(view => view.Health).DefaultIfEmpty(1f).Min();
            Color worstColour = known > 0 ? FleetRisk.ColorForHealth(worst) : Muted;

            float width = PanelWidth;
            float inner = width - 28f;
            float height = Mathf.Min(HeaderHeight + FooterHeight + ListMaxHeight,
                Screen.height - Margin - BottomClearance);
            if (height <= HeaderHeight + FooterHeight)
            {
                return;
            }

            var panel = new Rect(Margin, Margin, width, height);
            _hitRects.Add(panel);
            Fill(panel, PanelFill);
            Fill(new Rect(panel.x, panel.y, panel.width, AccentBarHeight), Accent);

            float x = panel.x + 14f;
            GUI.Label(new Rect(x, panel.y + 10f, inner, 16f), "SITE FLEET", EyebrowStyle());
            GUI.Label(new Rect(x, panel.y + 27f, inner, 31f), _world.Site?.DisplayName ?? "Wind farm", HeaderStyle());

            float tileWidth = (inner - StatTileGap * 2f) / 3f;
            float tileY = panel.y + 60f;
            DrawStatTile(new Rect(x, tileY, tileWidth, 45f), "TURBINES", turbines.Count.ToString(), Color.white);
            DrawStatTile(new Rect(x + tileWidth + StatTileGap, tileY, tileWidth, 45f), "AT RISK",
                known > 0 ? atRisk.ToString() : "—", atRisk > 0 ? worstColour : Muted);
            DrawStatTile(new Rect(x + (tileWidth + StatTileGap) * 2f, tileY, tileWidth, 45f),
                "WORST HEALTH", known > 0 ? $"{worst * 100f:0}%" : "—", worstColour);

            DrawTab(new Rect(x, panel.y + 117f, tileWidth, 33f), "Turbines", FleetTab.Turbines);
            DrawTab(new Rect(x + tileWidth + StatTileGap, panel.y + 117f, tileWidth, 33f), "Selected", FleetTab.Selected);
            DrawTab(new Rect(x + (tileWidth + StatTileGap) * 2f, panel.y + 117f, tileWidth, 33f),
                $"Alerts ({_world.RecentAlerts.Count})", FleetTab.Alerts);

            var view = new Rect(x, panel.y + HeaderHeight, inner, height - HeaderHeight - FooterHeight);
            switch (_tab)
            {
                case FleetTab.Turbines:
                    DrawFleetRows(view, turbines);
                    break;
                case FleetTab.Selected:
                    DrawSelected(view, turbines.Find(turbine => turbine.Id == _world.SelectedTurbineId));
                    break;
                case FleetTab.Alerts:
                    DrawAlertFeed(view);
                    break;
            }

            const float backendWidth = 90f;
            var back = new Rect(x, panel.yMax - 41f, inner - backendWidth - 8f, 32f);
            if (Chip(back, "←  Return to map", Accent))
            {
                _world.ReturnToMap();
            }

            if (Chip(new Rect(back.xMax + 8f, back.y, backendWidth, back.height), "Backend", Accent))
            {
                BackendDialog.EnsureExists().Open();
            }
        }

        private void DrawTab(Rect rect, string label, FleetTab tab)
        {
            if (Chip(rect, label, _tab == tab ? Accent : Color.white) && _tab != tab)
            {
                _tab = tab;
                _scroll = Vector2.zero;
            }

            if (_tab == tab)
            {
                Fill(new Rect(rect.x, rect.yMax - 2f, rect.width, 2f), Accent);
            }
        }

        private void DrawFleetRows(Rect view, List<TurbineView> turbines)
        {
            float width = view.width - 16f;
            _scroll = GUI.BeginScrollView(view, _scroll,
                new Rect(0f, 0f, width, 24f + turbines.Count * (RowHeight + RowGap)), false, true);
            GUI.Label(new Rect(0f, 0f, width, 20f), "Health · Lowest first", SmallStyle());

            float y = 24f;
            foreach (TurbineView turbine in _world.Sorted(turbines))
            {
                DrawRow(new Rect(0f, y, width, RowHeight), turbine);
                y += RowHeight + RowGap;
            }

            GUI.EndScrollView();
        }

        private void DrawSelected(Rect view, TurbineView turbine)
        {
            float width = view.width - 16f;
            if (turbine == null)
            {
                GUI.Label(view, "Select a turbine from the list.", SmallStyle());
                return;
            }

            FleetRiskRow risk = turbine.Row;
            TelemetryFrame frame = turbine.Client?.LastFrame;
            EnvironmentPayload environment = frame?.environment;
            string status = turbine.Client?.Connected == true ? "Live telemetry"
                : frame != null ? "Offline · last received readings" : "Awaiting telemetry";
            string health = risk != null ? $"{risk.health:P0}  ·  {Readable(risk.health_state)}"
                : frame?.components?.Length > 0 ? $"{frame.WorstHealth():P0}" : "—";

            const float headerHeight = 55f;
            const float contentHeight = headerHeight + 14 * ReadingHeight + 4f;
            _scroll = GUI.BeginScrollView(view, _scroll, new Rect(0f, 0f, width, contentHeight), false, true);
            GUI.Label(new Rect(0f, 0f, width - 76f, 27f), turbine.Id, HeaderStyle());
            GUI.Label(new Rect(0f, 28f, width, 22f), status, SmallStyle());
            if (Chip(new Rect(width - 72f, 0f, 72f, 29f), "Go  →", Accent))
            {
                _world.TeleportTo(turbine.Id);
            }

            float y = headerHeight;
            DrawReading(width, ref y, "Health", health);
            string forecast = risk?.days_to_critical > 0f
                ? $"{risk.days_to_critical:0.0} days" : Readable(risk?.ttf_band);
            DrawReading(width, ref y, "Failure forecast", forecast);
            DrawReading(width, ref y, "Risk score", risk == null ? "—" : $"{risk.risk_score:P0}");
            DrawReading(width, ref y, "Fleet rank", risk?.rank > 0 ? risk.rank.ToString() : "—");
            DrawReading(width, ref y, "Active events", risk == null ? "—" : risk.event_count.ToString());
            DrawReading(width, ref y, "Wind speed", environment == null ? "—" : $"{environment.wind_speed_ms:0.0} m/s");
            DrawReading(width, ref y, "Rotor speed", environment == null ? "—" : $"{environment.rotor_rpm:0.0} rpm");
            DrawReading(width, ref y, "Active power", environment == null ? "—" : $"{environment.active_power_kw:N0} kW");
            DrawReading(width, ref y, "Rated power", turbine.Info?.rated_power > 0f ? $"{turbine.Info.rated_power:N0} kW" : "—");
            DrawReading(width, ref y, "Ambient temperature", environment == null ? "—" : $"{environment.ambient_temp_c:0.0} °C");
            DrawReading(width, ref y, "Yaw", environment == null ? "—" : $"{environment.yaw_deg:0.0}°");
            DrawReading(width, ref y, "Asset time", frame == null ? "—" : $"{frame.asset_time_h:N0} h");
            DrawReading(width, ref y, "Telemetry tick", frame != null ? frame.tick.ToString() : "—");
            DrawReading(width, ref y, "Distance", $"{Vector3.Distance(_world.AvatarPosition, turbine.WorldPosition):N0} m");
            GUI.EndScrollView();
        }

        private void DrawReading(float width, ref float y, string label, string value)
        {
            Fill(new Rect(0f, y, width, 1f), TrackFill);
            GUI.Label(new Rect(3f, y + 2f, width * 0.52f, 29f), label, SmallStyle());
            GUI.Label(new Rect(width * 0.53f, y + 2f, width * 0.47f - 3f, 29f), value,
                ValueStyle());
            y += ReadingHeight;
        }

        private void DrawAlertFeed(Rect view)
        {
            IReadOnlyList<FleetAlert> alerts = _world.RecentAlerts;
            if (alerts.Count == 0)
            {
                GUI.Label(view, "No recent alerts.", SmallStyle());
                return;
            }

            if (_wrapped == null)
            {
                _wrapped = Make(14, FontStyle.Normal, Color.white);
                _wrapped.wordWrap = true;
            }

            float width = view.width - 16f;
            float height = 0f;
            foreach (FleetAlert alert in alerts)
            {
                height += 34f + _wrapped.CalcHeight(new GUIContent(alert.Headline), width - 20f);
            }

            _scroll = GUI.BeginScrollView(view, _scroll, new Rect(0f, 0f, width, height), false, true);
            float y = 0f;
            foreach (FleetAlert alert in alerts)
            {
                var headline = new GUIContent(alert.Headline);
                float lineHeight = _wrapped.CalcHeight(headline, width - 20f);
                Fill(new Rect(0f, y, width, 28f + lineHeight), PlateFill);
                GUI.Label(new Rect(10f, y + 5f, width - 20f, 17f), alert.turbine_id, EyebrowStyle());
                GUI.Label(new Rect(10f, y + 22f, width - 20f, lineHeight), headline, _wrapped);
                y += 34f + lineHeight;
            }

            GUI.EndScrollView();
        }

        private static string Readable(string value)
        {
            return string.IsNullOrEmpty(value) ? "—" : value.Replace('_', ' ');
        }

        private static void Fill(Rect rect, Color colour)
        {
            Color previous = GUI.color;
            GUI.color = colour;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = previous;
        }

        /// <summary>A small labelled figure in the header, with a coloured rule.</summary>
        private void DrawStatTile(Rect tile, string caption, string value, Color colour)
        {
            GUI.color = PlateFill;
            GUI.DrawTexture(tile, Texture2D.whiteTexture);
            GUI.color = new Color(colour.r, colour.g, colour.b, 0.85f);
            GUI.DrawTexture(new Rect(tile.x, tile.yMax - 2f, tile.width, 2f), Texture2D.whiteTexture);
            GUI.color = Color.white;

            GUI.Label(new Rect(tile.x + 10f, tile.y + 6f, tile.width - 20f, 14f), caption, StatCaptionStyle());
            GUI.color = colour;
            GUI.Label(new Rect(tile.x + 10f, tile.y + 19f, tile.width - 20f, 22f), value, StatValueStyle());
            GUI.color = Color.white;
        }

        private void DrawRow(Rect row, TurbineView turbine)
        {
            bool selected = turbine.Id == _world.SelectedTurbineId;
            FleetRiskRow data = turbine.Row;
            bool known = data != null;
            float health = turbine.Health;
            Color colour = known ? FleetRisk.ColorFor(data) : Muted;
            bool hover = row.Contains(Event.current.mousePosition);

            GUI.color = selected
                ? new Color(1f, 0.78f, 0.30f, 0.16f)
                : hover ? new Color(1f, 1f, 1f, 0.11f) : TrackFill;
            GUI.DrawTexture(row, Texture2D.whiteTexture);

            // Healthy rows stay neutral; a machine in trouble gets a faint wash
            // of its risk colour so the eye lands on it before reading a number.
            if (known && FleetRisk.IsAtRisk(data))
            {
                GUI.color = new Color(colour.r, colour.g, colour.b, selected ? 0.16f : 0.11f);
                GUI.DrawTexture(row, Texture2D.whiteTexture);
            }

            GUI.color = colour;
            GUI.DrawTexture(new Rect(row.x, row.y, 4f, row.height), Texture2D.whiteTexture);

            // A hairline between the row and its Go button, so the two click
            // targets read as separate things before the pointer lands on either.
            GUI.color = new Color(1f, 1f, 1f, 0.08f);
            GUI.DrawTexture(new Rect(row.xMax - GoWidth, row.y + 8f, 1f, row.height - 16f),
                Texture2D.whiteTexture);
            GUI.color = Color.white;

            if (selected)
            {
                GUI.color = new Color(1f, 0.78f, 0.30f, 0.55f);
                GUI.DrawTexture(new Rect(row.x, row.y, row.width, 1f), Texture2D.whiteTexture);
                GUI.DrawTexture(new Rect(row.x, row.yMax - 1f, row.width, 1f), Texture2D.whiteTexture);
                GUI.color = Color.white;
            }

            float contentRight = row.xMax - GoWidth;
            var click = new Rect(row.x + 4f, row.y, contentRight - row.x - 4f, row.height);
            if (GUI.Button(click, GUIContent.none, GUIStyle.none) && !selected)
            {
                SelectionRequested?.Invoke(turbine.Id);
            }

            GUI.Label(new Rect(row.x + 14f, row.y + 4f, contentRight - row.x - 94f, 24f),
                selected ? $"{turbine.Id}  ·  Selected" : turbine.Id, RowIdStyle());

            string detail = !known ? "Awaiting telemetry"
                : $"{Readable(data.health_state)}  ·  {data.event_count} events";
            GUI.Label(new Rect(row.x + 14f, row.y + 26f, contentRight - row.x - 24f, 17f),
                detail, RowBandStyle());

            GUI.color = colour;
            GUI.Label(new Rect(contentRight - 78f, row.y + 5f, 68f, 26f),
                known ? $"{health * 100f:0}%" : "—", RowPercentStyle());
            GUI.color = Color.white;

            DrawRowBar(new Rect(row.x + 16f, row.y + 48f, contentRight - row.x - 32f, 5f),
                known ? health : 0f, colour);

            var go = new Rect(row.xMax - GoWidth, row.y, GoWidth, row.height);
            bool goHover = go.Contains(Event.current.mousePosition);
            if (goHover)
            {
                GUI.color = new Color(1f, 1f, 1f, 0.16f);
                GUI.DrawTexture(go, Texture2D.whiteTexture);
            }

            if (GUI.Button(go, GUIContent.none, GUIStyle.none))
            {
                _world.TeleportTo(turbine.Id);
            }

            GUI.color = goHover || selected ? Color.white : Muted;
            GUI.Label(go, "GO  →", GoStyle());
            GUI.color = Color.white;
        }

        /// <summary>A health bar with its watch and alarm thresholds ticked.</summary>
        private static void DrawRowBar(Rect bar, float health, Color colour)
        {
            Color previous = GUI.color;
            GUI.color = TrackFill;
            GUI.DrawTexture(bar, Texture2D.whiteTexture);
            GUI.color = colour;
            GUI.DrawTexture(new Rect(bar.x, bar.y, bar.width * Mathf.Clamp01(health), bar.height),
                Texture2D.whiteTexture);

            GUI.color = new Color(0f, 0f, 0f, 0.45f);
            foreach (float threshold in new[] { 0.55f, FleetRisk.AtRiskHealth })
            {
                float x = bar.x + bar.width * threshold;
                GUI.DrawTexture(new Rect(x - 1f, bar.y - 2f, 2f, bar.height + 4f), Texture2D.whiteTexture);
            }

            GUI.color = previous;
        }

        private void DrawMinimap()
        {
            // The map is the operator's sense of place, so it sits in the
            // top-right corner where the eye goes once the list on the left has
            // said which machine to walk to. In the inspection view the component
            // readout owns that corner, so the map shrinks to fit between the list
            // and the readout rather than sitting underneath either.
            float right = Screen.width - Margin;
            HudOverlay hud = _world.Hud;
            if (hud != null && hud.PanelEnabled)
            {
                right = Mathf.Min(right, hud.PanelLeft - 16f);
            }

            float available = right - (Margin + PanelWidth + 16f);
            float size = Mathf.Min(MapSize, Mathf.Min(available, Screen.height - Margin * 2f));
            if (size < 140f)
            {
                return;
            }

            Vector2 center = new Vector2(_world.SiteCenter.x, _world.SiteCenter.y);
            float extent = Mathf.Max(60f, _world.SiteExtent);
            var panel = new Rect(right - size, Margin, size, size);
            _hitRects.Add(panel);

            GUI.color = PanelFill;
            GUI.DrawTexture(panel, Texture2D.whiteTexture);
            GUI.color = Accent;
            GUI.DrawTexture(new Rect(panel.x, panel.y, panel.width, AccentBarHeight), Texture2D.whiteTexture);
            GUI.color = Color.white;

            GUI.Label(new Rect(panel.x + 12f, panel.y + 7f, size - 24f, 18f), "SITE MAP", SectionStyle());

            EnsureMapTextures();

            const float header = 30f;
            const float footer = 12f;
            float inner = size - header - footer;
            var map = new Rect(panel.x + (size - inner) * 0.5f, panel.y + header, inner, inner);

            if (_mapTexture != null)
            {
                GUI.color = Color.white;
                GUI.DrawTexture(map, _mapTexture, ScaleMode.StretchToFill, false);
            }
            else
            {
                GUI.color = new Color(1f, 1f, 1f, 0.06f);
                GUI.DrawTexture(map, Texture2D.whiteTexture);
                GUI.color = Color.white;
            }

            GUI.color = new Color(1f, 1f, 1f, 0.14f);
            GUI.DrawTexture(new Rect(map.x, map.y, map.width, 1f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(map.x, map.yMax - 1f, map.width, 1f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(map.x, map.y, 1f, map.height), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(map.xMax - 1f, map.y, 1f, map.height), Texture2D.whiteTexture);
            GUI.color = Color.white;

            GUI.color = new Color(1f, 1f, 1f, 0.78f);
            GUI.Label(new Rect(map.xMax - 20f, map.y + 3f, 17f, 15f), "N", MapLabelStyle());
            GUI.color = Color.white;

            _mapPoints.Clear();
            Vector2? selectedPoint = null;
            string selectedId = null;

            foreach (TurbineView turbine in _world.Turbines)
            {
                Vector2 point = MapPoint(turbine.WorldPosition, center, extent, map);
                _mapPoints.Add(point);
                bool selected = turbine.Id == _world.SelectedTurbineId;
                if (selected)
                {
                    selectedPoint = point;
                    selectedId = turbine.Id;
                }

                if (selected)
                {
                    float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 3.4f);
                    GUI.color = new Color(1f, 0.78f, 0.30f, 0.35f + 0.45f * pulse);
                    GUI.DrawTexture(new Rect(point.x - 17f, point.y - 17f, 34f, 34f), _selectionRing);
                }

                // Dark badge under the glyph so it reads over both the pale rock
                // and the dark canopy patches.
                GUI.color = new Color(0.02f, 0.03f, 0.04f, 0.78f);
                GUI.DrawTexture(new Rect(point.x - 15f, point.y - 15f, 30f, 30f), _disc);

                GUI.color = FleetRisk.ColorFor(turbine.Row);
                GUI.DrawTexture(new Rect(point.x - 13f, point.y - 13f, 26f, 26f),
                    _turbineIcon, ScaleMode.StretchToFill, true);
                GUI.color = Color.white;
            }

            Vector3 avatar = _world.AvatarPosition;
            Vector2 self = MapPoint(avatar, center, extent, map);

            // The avatar spawns beside a machine, and at this scale the player
            // arrow would sit on the turbine glyph and swallow it. Nudge the
            // arrow clear of the icons, then tie it back to the true position
            // with a hairline so the offset cannot be read as the real place.
            Vector2 drawn = ClearOfMarkers(self, map, 14f);
            if ((drawn - self).sqrMagnitude > 1f)
            {
                DrawGuide(self, drawn, new Color(0.55f, 0.90f, 1f, 0.45f));
            }

            float yaw = _world.Avatar != null ? _world.Avatar.transform.eulerAngles.y : 0f;

            GUI.color = new Color(0.02f, 0.03f, 0.04f, 0.82f);
            GUI.DrawTexture(new Rect(drawn.x - 11f, drawn.y - 11f, 22f, 22f), _disc);

            GUI.color = new Color(0.55f, 0.90f, 1f);
            Matrix4x4 previous = GUI.matrix;
            // The arrow is drawn pointing north; the body's yaw is clockwise from
            // +z, which is also clockwise on a north-up map.
            GUIUtility.RotateAroundPivot(yaw, drawn);
            GUI.DrawTexture(new Rect(drawn.x - 13f, drawn.y - 13f, 26f, 26f),
                _playerIcon, ScaleMode.StretchToFill, true);
            GUI.matrix = previous;
            GUI.color = Color.white;

            // The selected machine's name goes on last, clear of both glyphs, so
            // it is never buried under the arrow that stands next to it.
            if (selectedId != null)
            {
                DrawMapBadge(selectedPoint.Value, selectedId, drawn, map);
            }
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

        /// <summary>The selected machine's name plate, placed where it collides with nothing.</summary>
        private void DrawMapBadge(Vector2 point, string id, Vector2 player, Rect map)
        {
            float width = Mathf.Max(46f, 14f + id.Length * 7f);
            const float height = 18f;
            float x = Mathf.Clamp(point.x - width * 0.5f, map.x + 2f, map.xMax - width - 2f);

            float below = point.y + 20f;
            float above = point.y - 20f - height;
            bool roomBelow = below + height <= map.yMax - 2f;
            float y = roomBelow ? below : above;

            var playerZone = new Rect(player.x - 14f, player.y - 14f, 28f, 28f);
            if (new Rect(x, y, width, height).Overlaps(playerZone))
            {
                float alternate = roomBelow ? above : below;
                var flipped = new Rect(x, alternate, width, height);
                if (alternate >= map.y + 2f && alternate + height <= map.yMax - 2f &&
                    !flipped.Overlaps(playerZone))
                {
                    y = alternate;
                }
                else
                {
                    // Neither side of the glyph is free, so stand beside it.
                    float side = point.x + 20f;
                    if (side + width > map.xMax - 2f)
                    {
                        side = point.x - 20f - width;
                    }

                    x = Mathf.Clamp(side, map.x + 2f, map.xMax - width - 2f);
                }
            }

            var rect = new Rect(x, y, width, height);
            GUI.color = new Color(0.02f, 0.03f, 0.04f, 0.86f);
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(rect, id, MapLabelStyle());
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
            GUIUtility.RotateAroundPivot(angle, from);
            GUI.color = colour;
            GUI.DrawTexture(new Rect(from.x, from.y - 0.5f, length, 1f), Texture2D.whiteTexture);
            GUI.matrix = previousMatrix;
            GUI.color = previousColour;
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
                _disc = BuildDisc(32);
            }

            if (_turbineIcon == null)
            {
                _turbineIcon = BuildTurbineGlyph(32);
            }

            if (_playerIcon == null)
            {
                _playerIcon = BuildPlayerArrow(28);
            }

            if (_selectionRing == null)
            {
                _selectionRing = BuildRing(40);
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

            _mapTexture = SiteMap.Build(_world.Site, positions,
                new Vector2(_world.SiteCenter.x, _world.SiteCenter.y),
                Mathf.Max(60f, _world.SiteExtent));
        }

        private static readonly Color32 GlyphWhite = new Color32(255, 255, 255, 255);
        private static readonly Color32 GlyphClear = new Color32(255, 255, 255, 0);

        private static Texture2D BuildDisc(int size)
        {
            var pixels = ClearPixels(size);
            float centre = (size - 1) * 0.5f;
            float radius = size * 0.5f - 0.5f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x - centre;
                    float dy = y - centre;
                    if (dx * dx + dy * dy <= radius * radius)
                    {
                        pixels[y * size + x] = GlyphWhite;
                    }
                }
            }

            return MakeTexture(pixels, size, "MapDisc");
        }

        private static Texture2D BuildRing(int size)
        {
            var pixels = ClearPixels(size);
            float centre = (size - 1) * 0.5f;
            float outer = size * 0.5f - 1f;
            float inner = outer - 2.4f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x - centre;
                    float dy = y - centre;
                    float distance = Mathf.Sqrt(dx * dx + dy * dy);
                    if (distance <= outer && distance >= inner)
                    {
                        pixels[y * size + x] = GlyphWhite;
                    }
                }
            }

            return MakeTexture(pixels, size, "MapRing");
        }

        /// <summary>A tower and a three-bladed rotor, drawn as a white mask.</summary>
        private static Texture2D BuildTurbineGlyph(int size)
        {
            var pixels = ClearPixels(size);
            float centre = (size - 1) * 0.5f;
            float hubY = size * 0.60f;
            float baseY = size * 0.12f;

            DrawLine(pixels, size, centre, baseY, centre, hubY, 1.6f);
            for (int blade = 0; blade < 3; blade++)
            {
                float angle = (90f + blade * 120f) * Mathf.Deg2Rad;
                float bx = centre + Mathf.Cos(angle) * size * 0.33f;
                float by = hubY + Mathf.Sin(angle) * size * 0.33f;
                DrawLine(pixels, size, centre, hubY, bx, by, 1.7f);
            }

            DrawDisc(pixels, size, centre, hubY, 2.1f);
            return MakeTexture(pixels, size, "MapTurbine");
        }

        /// <summary>An arrowhead pointing up; the map rotates it by the body's yaw.</summary>
        private static Texture2D BuildPlayerArrow(int size)
        {
            var pixels = ClearPixels(size);
            var top = new Vector2((size - 1) * 0.5f, size - 2f);
            var left = new Vector2(2f, 2f);
            var right = new Vector2(size - 2f, 2f);

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    if (InsideTriangle(x + 0.5f, y + 0.5f, top, left, right))
                    {
                        pixels[y * size + x] = GlyphWhite;
                    }
                }
            }

            return MakeTexture(pixels, size, "MapPlayer");
        }

        private static void DrawDisc(Color32[] pixels, int size, float cx, float cy, float radius)
        {
            int minX = Mathf.Max(0, Mathf.FloorToInt(cx - radius));
            int maxX = Mathf.Min(size - 1, Mathf.CeilToInt(cx + radius));
            int minY = Mathf.Max(0, Mathf.FloorToInt(cy - radius));
            int maxY = Mathf.Min(size - 1, Mathf.CeilToInt(cy + radius));

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    float dx = x + 0.5f - cx;
                    float dy = y + 0.5f - cy;
                    if (dx * dx + dy * dy <= radius * radius)
                    {
                        pixels[y * size + x] = GlyphWhite;
                    }
                }
            }
        }

        private static void DrawLine(Color32[] pixels, int size,
            float x0, float y0, float x1, float y1, float width)
        {
            int minX = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(x0, x1) - width));
            int maxX = Mathf.Min(size - 1, Mathf.CeilToInt(Mathf.Max(x0, x1) + width));
            int minY = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(y0, y1) - width));
            int maxY = Mathf.Min(size - 1, Mathf.CeilToInt(Mathf.Max(y0, y1) + width));

            float dx = x1 - x0;
            float dy = y1 - y0;
            float lengthSqr = dx * dx + dy * dy;
            float half = width * 0.5f;

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    float t = lengthSqr <= 0f
                        ? 0f
                        : Mathf.Clamp01(((x + 0.5f - x0) * dx + (y + 0.5f - y0) * dy) / lengthSqr);
                    float ex = x0 + t * dx - (x + 0.5f);
                    float ey = y0 + t * dy - (y + 0.5f);
                    if (ex * ex + ey * ey <= half * half)
                    {
                        pixels[y * size + x] = GlyphWhite;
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
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i] = GlyphClear;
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
            DestroyTexture(_disc);
            DestroyTexture(_selectionRing);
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

        private void DrawReturn()
        {
            Vector3 eye = _world.AvatarPosition;

            // The hint sits over grass and sky in roughly equal measure, so it gets
            // the same plate as every other panel: white-on-green at this size is
            // unreadable, and the plate is what keeps the bottom edge consistent
            // with the list above it.
            var plate = new Rect(Margin - 10f, Screen.height - 40f, Mathf.Min(610f, Screen.width - 20f), 28f);
            _hitRects.Add(plate);
            GUI.color = PanelFill;
            GUI.DrawTexture(plate, Texture2D.whiteTexture);
            GUI.color = Color.white;

            GUI.Label(new Rect(plate.x + 12f, plate.y + 6f, Mathf.Min(470f, plate.width - 24f), 18f),
                _world.Avatar != null && _world.Avatar.IsDrone
                    ? "WASD fly  ·  Shift fast  ·  Option up  ·  Ctrl down  ·  V land  ·  Esc frees it"
                    : "mouse look  ·  WASD walk  ·  Shift run  ·  C view  ·  V drone  ·  Esc frees it",
                SmallStyle());
            if (plate.width >= 570f)
            {
                GUI.Label(new Rect(plate.x + 486f, plate.y + 6f, plate.width - 498f, 18f),
                    $"{eye.x:0}, {eye.z:0}", FaintStyle());
            }
        }

        private GUIStyle ValueStyle()
        {
            if (_value == null)
            {
                _value = Make(14, FontStyle.Bold, Color.white);
                _value.alignment = TextAnchor.MiddleRight;
            }

            return _value;
        }

        private GUIStyle FaintStyle()
        {
            if (_faint == null)
            {
                _faint = Make(13, FontStyle.Normal, Faint);
                _faint.alignment = TextAnchor.MiddleRight;
            }

            return _faint;
        }

        private GUIStyle MapLabelStyle()
        {
            if (_mapLabel == null)
            {
                _mapLabel = Make(10, FontStyle.Bold, Color.white);
                _mapLabel.alignment = TextAnchor.MiddleCenter;
            }

            return _mapLabel;
        }

        /// <summary>
        /// A small button in the panel's own palette: a coloured plate, a label, and
        /// an invisible button carrying the click so the default skin never draws
        /// over it.
        /// </summary>
        private bool Chip(Rect rect, string label, Color textColour)
        {
            bool hover = rect.Contains(Event.current.mousePosition);
            GUI.color = hover ? new Color(1f, 1f, 1f, 0.18f) : PlateFill;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = Color.white;

            bool pressed = GUI.Button(rect, GUIContent.none, GUIStyle.none);
            GUI.Label(rect, label, ChipStyle(textColour));
            return pressed;
        }

        private GUIStyle RowIdStyle()
        {
            if (_rowId == null)
            {
                _rowId = Make(19, FontStyle.Bold, Color.white);
            }

            return _rowId;
        }

        private GUIStyle RowBandStyle()
        {
            return _rowBand ??= Make(13, FontStyle.Normal, new Color(0.72f, 0.76f, 0.82f));
        }

        private GUIStyle RowPercentStyle()
        {
            if (_rowPercent == null)
            {
                _rowPercent = Make(18, FontStyle.Bold, Color.white);
                _rowPercent.alignment = TextAnchor.MiddleRight;
            }

            return _rowPercent;
        }

        private GUIStyle GoStyle()
        {
            if (_go == null)
            {
                _go = Make(13, FontStyle.Bold, Color.white);
                _go.alignment = TextAnchor.MiddleCenter;
            }

            return _go;
        }

        private GUIStyle EyebrowStyle()
        {
            return _eyebrow ??= Make(11, FontStyle.Bold, Accent);
        }

        private GUIStyle StatCaptionStyle()
        {
            return _statCaption ??= Make(11, FontStyle.Bold, Muted);
        }

        private GUIStyle StatValueStyle()
        {
            return _statValue ??= Make(20, FontStyle.Bold, Color.white);
        }

        private GUIStyle HeaderStyle()
        {
            return _header ??= Make(23, FontStyle.Bold, Color.white);
        }

        private GUIStyle SectionStyle()
        {
            return _section ??= Make(12, FontStyle.Bold, Muted);
        }

        private GUIStyle SmallStyle()
        {
            return _small ??= Make(13, FontStyle.Normal, Muted);
        }

        private GUIStyle ChipStyle(Color colour)
        {
            if (_chip == null)
            {
                _chip = Make(13, FontStyle.Bold, colour);
                _chip.alignment = TextAnchor.MiddleCenter;
            }

            _chip.normal.textColor = colour;
            return _chip;
        }

        private static GUIStyle Make(int size, FontStyle style, Color colour)
        {
            var made = new GUIStyle(GUI.skin.label) { fontSize = size, fontStyle = style };
            made.normal.textColor = colour;
            return made;
        }
    }
}
