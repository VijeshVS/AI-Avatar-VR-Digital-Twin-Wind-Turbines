using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Vrar.Bootstrap;
using Vrar.Fleet;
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
        private const float RowHeight = 32f;
        private const float RowGap = 6f;
        private const float ListWidth = 340f;
        private const float MapSize = 200f;
        private const float Margin = 20f;
        private const float AccentBarHeight = 3f;
        private const float FooterHeight = 44f;
        private const float HeaderHeight = 66f;

        private static readonly Color PanelFill = new Color(0.04f, 0.05f, 0.07f, 0.96f);
        private static readonly Color Accent = new Color(1f, 0.78f, 0.30f);
        private static readonly Color Muted = new Color(0.62f, 0.66f, 0.72f);
        private static readonly Color Faint = new Color(0.44f, 0.48f, 0.54f);
        private static readonly Color TrackFill = new Color(1f, 1f, 1f, 0.10f);
        private static readonly Color PlateFill = new Color(1f, 1f, 1f, 0.08f);

        private SiteWorldController _world;
        private Vector2 _scroll;
        private GUIStyle _row;
        private GUIStyle _rowSelected;
        private GUIStyle _header;
        private GUIStyle _section;
        private GUIStyle _small;
        private GUIStyle _alert;
        private GUIStyle _chip;
        private GUIStyle _faint;
        private readonly List<Rect> _hitRects = new List<Rect>();

        /// <summary>Called when the operator picks a machine that is not selected.</summary>
        public event Action<string> SelectionRequested;

        /// <summary>True when the pointer is over this panel, so clicks belong to it.</summary>
        public bool PointerOver { get; private set; }

        public void Bind(SiteWorldController world)
        {
            _world = world;
        }

        private void OnGUI()
        {
            _hitRects.Clear();
            PointerOver = false;

            if (_world == null || !_world.IsReady)
            {
                return;
            }

            float listBottom = DrawList();
            float alertsBottom = DrawAlerts(listBottom + 12f);

            if (_world.AppState.Settings.minimapEnabled)
            {
                DrawMinimap(alertsBottom + 12f);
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

        /// <summary>Draw the fleet list and return the y coordinate it ends at.</summary>
        private float DrawList()
        {
            List<TurbineView> turbines = _world.Turbines;
            int atRisk = turbines.Count(view => FleetRisk.IsAtRisk(view.Row));
            float rows = turbines.Count * (RowHeight + RowGap);
            float height = HeaderHeight + Mathf.Min(rows, 320f) + FooterHeight + 12f;
            var panel = new Rect(Margin, Margin, ListWidth, height);
            _hitRects.Add(panel);

            GUI.color = PanelFill;
            GUI.DrawTexture(panel, Texture2D.whiteTexture);
            GUI.color = Accent;
            GUI.DrawTexture(new Rect(panel.x, panel.y, panel.width, AccentBarHeight), Texture2D.whiteTexture);
            GUI.color = Color.white;

            Label(panel.x + 16f, panel.y + 14f, ListWidth - 32f,
                _world.Site?.DisplayName ?? "site", HeaderStyle());
            Label(panel.x + 16f, panel.y + 42f, ListWidth - 32f,
                $"{turbines.Count} turbines  ·  {(atRisk > 0 ? $"{atRisk} at risk" : "all healthy")}",
                SmallStyle());

            var view = new Rect(panel.x + 12f, panel.y + HeaderHeight, ListWidth - 24f,
                Mathf.Min(rows, 320f));
            _scroll = GUI.BeginScrollView(view, _scroll,
                new Rect(0f, 0f, ListWidth - 40f, turbines.Count * (RowHeight + RowGap)));

            float y = 0f;
            foreach (TurbineView turbine in _world.Sorted(turbines))
            {
                DrawRow(new Rect(0f, y, ListWidth - 40f, RowHeight), turbine);
                y += RowHeight + RowGap;
            }

            GUI.EndScrollView();

            var back = new Rect(panel.x + 12f, panel.yMax - FooterHeight + 2f, ListWidth - 24f, 30f);
            if (Chip(back, "←  Return to map", Accent))
            {
                _world.ReturnToMap();
            }

            return panel.yMax;
        }

        private void DrawRow(Rect row, TurbineView turbine)
        {
            bool selected = turbine.Id == _world.SelectedTurbineId;
            FleetRiskRow data = turbine.Row;
            float health = turbine.Health;
            Color colour = FleetRisk.ColorFor(data);

            GUI.color = selected ? new Color(1f, 0.78f, 0.30f, 0.16f) : TrackFill;
            GUI.DrawTexture(row, Texture2D.whiteTexture);

            // The health band runs the width of the row behind its label, so the
            // list reads as a bar chart first and a table second.
            GUI.color = new Color(1f, 1f, 1f, 0.06f);
            GUI.DrawTexture(row, Texture2D.whiteTexture);
            GUI.color = new Color(colour.r, colour.g, colour.b, 0.28f);
            GUI.DrawTexture(new Rect(row.x, row.y, row.width * Mathf.Clamp01(health), row.height),
                Texture2D.whiteTexture);
            GUI.color = colour;
            GUI.DrawTexture(new Rect(row.x, row.y + 4f, 4f, row.height - 8f), Texture2D.whiteTexture);
            GUI.color = Color.white;

            string band = data != null && !string.IsNullOrEmpty(data.ttf_band) ? data.ttf_band : "";
            string label = $"{turbine.Id,-5} {(int)(health * 100f),3}%   {band}";

            var click = new Rect(row.x + 10f, row.y, row.width - 84f, row.height);
            if (GUI.Button(click, label, selected ? SelectedRowStyle() : RowStyle()) && !selected)
            {
                SelectionRequested?.Invoke(turbine.Id);
            }

            var go = new Rect(row.x + row.width - 70f, row.y + 5f, 64f, row.height - 10f);
            if (Chip(go, "Go to", Color.white))
            {
                _world.TeleportTo(turbine.Id);
            }
        }

        private void DrawMinimap(float top)
        {
            // Bottom-left would put the map under the control hint and the right
            // edge belongs to the component HUD, so the map hangs off the end of
            // the list it describes. At the bottom of a short window there is no
            // room, and the map is the thing that can go.
            if (top + MapSize > Screen.height - 48f)
            {
                return;
            }

            Vector3 center = _world.SiteCenter;
            float extent = Mathf.Max(60f, _world.SiteExtent);
            var panel = new Rect(Margin, top, MapSize, MapSize);
            _hitRects.Add(panel);

            GUI.color = PanelFill;
            GUI.DrawTexture(panel, Texture2D.whiteTexture);
            GUI.color = Accent;
            GUI.DrawTexture(new Rect(panel.x, panel.y, panel.width, AccentBarHeight), Texture2D.whiteTexture);
            GUI.color = Color.white;

            Label(panel.x + 12f, panel.y + 8f, MapSize - 24f, "SITE MAP", SectionStyle());

            float inset = 30f;
            var map = new Rect(panel.x + inset, panel.y + inset, panel.width - inset * 2f,
                panel.height - inset - 14f);
            GUI.color = new Color(1f, 1f, 1f, 0.06f);
            GUI.DrawTexture(map, Texture2D.whiteTexture);
            GUI.color = Color.white;

            foreach (TurbineView turbine in _world.Turbines)
            {
                Vector2 point = MapPoint(turbine.WorldPosition, center, extent, map);
                Color color = FleetRisk.ColorFor(turbine.Row);
                GUI.color = color;
                GUI.DrawTexture(new Rect(point.x - 4f, point.y - 4f, 8f, 8f), Texture2D.whiteTexture);
                GUI.color = Color.white;
            }

            Vector3 avatar = _world.AvatarPosition;
            Vector2 self = MapPoint(avatar, center, extent, map);
            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(self.x - 3f, self.y - 3f, 6f, 6f), Texture2D.whiteTexture);
        }

        private static Vector2 MapPoint(Vector3 world, Vector3 center, float extent, Rect map)
        {
            float u = Mathf.InverseLerp(center.x - extent, center.x + extent, world.x);
            float v = Mathf.InverseLerp(center.z - extent, center.z + extent, world.z);
            return new Vector2(map.x + u * map.width, map.y + v * map.height);
        }

        private float DrawAlerts(float top)
        {
            IReadOnlyList<FleetAlert> alerts = _world.RecentAlerts;
            if (alerts.Count == 0)
            {
                return top - 12f;
            }

            int shown = Mathf.Min(alerts.Count, 3);
            var panel = new Rect(Margin, top, ListWidth, 34f + shown * 24f);
            _hitRects.Add(panel);
            GUI.color = PanelFill;
            GUI.DrawTexture(panel, Texture2D.whiteTexture);
            GUI.color = Accent;
            GUI.DrawTexture(new Rect(panel.x, panel.y, 3f, panel.height), Texture2D.whiteTexture);
            GUI.color = Color.white;

            Label(panel.x + 14f, panel.y + 8f, ListWidth - 28f, "ALERTS", SectionStyle());

            float y = panel.y + 32f;
            for (int i = 0; i < shown; i++)
            {
                FleetAlert alert = alerts[i];
                GUI.color = new Color(1f, 0.72f, 0.35f);
                Label(panel.x + 14f, y, ListWidth - 28f, $"{alert.turbine_id} · {alert.Headline}", AlertStyle());
                GUI.color = Color.white;
                y += 24f;
            }

            return panel.yMax;
        }

        private void DrawReturn()
        {
            Vector3 eye = _world.AvatarPosition;

            // The hint sits over grass and sky in roughly equal measure, so it gets
            // the same plate as every other panel: white-on-green at this size is
            // unreadable, and the plate is what keeps the bottom edge consistent
            // with the list above it.
            var plate = new Rect(Margin - 10f, Screen.height - 40f, 610f, 28f);
            _hitRects.Add(plate);
            GUI.color = PanelFill;
            GUI.DrawTexture(plate, Texture2D.whiteTexture);
            GUI.color = Color.white;

            GUI.Label(new Rect(plate.x + 12f, plate.y + 6f, 470f, 18f),
                _world.Avatar != null && _world.Avatar.IsDrone
                    ? "WASD fly  ·  Shift fast  ·  Option up  ·  Ctrl down  ·  V land  ·  Esc frees it"
                    : "mouse look  ·  WASD walk  ·  Shift run  ·  C view  ·  V drone  ·  Esc frees it",
                SmallStyle());
            GUI.Label(new Rect(plate.x + 486f, plate.y + 6f, plate.width - 498f, 18f),
                $"{eye.x:0}, {eye.z:0}", FaintStyle());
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

        private static void Label(float x, float y, float width, string text, GUIStyle style)
        {
            GUI.Label(new Rect(x, y, width, 24f), text, style);
        }

        private GUIStyle RowStyle()
        {
            if (_row == null)
            {
                _row = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleLeft,
                    fontSize = 14
                };
                _row.normal.textColor = new Color(0.84f, 0.87f, 0.90f);
            }

            return _row;
        }

        private GUIStyle SelectedRowStyle()
        {
            if (_rowSelected == null)
            {
                _rowSelected = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleLeft,
                    fontSize = 14,
                    fontStyle = FontStyle.Bold
                };
                _rowSelected.normal.textColor = Color.white;
            }

            return _rowSelected;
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

        private GUIStyle AlertStyle()
        {
            return _alert ??= Make(13, FontStyle.Normal, Color.white);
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
