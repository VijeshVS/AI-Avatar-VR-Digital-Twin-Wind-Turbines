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
    /// </summary>
    public sealed class SiteFleetPanel : MonoBehaviour
    {
        private const float RowHeight = 30f;
        private const float ListWidth = 330f;
        private const float MapSize = 190f;
        private const float Margin = 20f;

        private static readonly Color PanelFill = new Color(0.05f, 0.06f, 0.08f, 0.82f);
        private static readonly Color TrackFill = new Color(1f, 1f, 1f, 0.10f);

        private SiteWorldController _world;
        private Vector2 _scroll;
        private GUIStyle _row;
        private GUIStyle _rowSelected;
        private GUIStyle _header;
        private GUIStyle _small;
        private GUIStyle _alert;

        /// <summary>Called when the operator picks a machine that is not selected.</summary>
        public event Action<string> SelectionRequested;

        public void Bind(SiteWorldController world)
        {
            _world = world;
        }

        private void OnGUI()
        {
            if (_world == null || !_world.IsReady)
            {
                return;
            }

            DrawList();
            if (_world.AppState.Settings.minimapEnabled)
            {
                DrawMinimap();
            }

            DrawAlerts();
            DrawReturn();
        }

        private void DrawList()
        {
            List<TurbineView> turbines = _world.Turbines;
            float height = Mathf.Min(340f, turbines.Count * (RowHeight + 6f) + 40f);
            var panel = new Rect(Margin, Margin, ListWidth + 20f, height);
            GUI.color = PanelFill;
            GUI.DrawTexture(panel, Texture2D.whiteTexture);
            GUI.color = Color.white;

            Label(Margin + 12f, Margin + 10f, ListWidth,
                $"{_world.Site?.DisplayName ?? "site"} · {turbines.Count} turbines", HeaderStyle());

            int atRisk = turbines.Count(view => FleetRisk.IsAtRisk(view.Row));
            Label(Margin + 12f, Margin + 30f, ListWidth, $"{atRisk} at risk", SmallStyle());

            var view = new Rect(Margin + 12f, Margin + 52f, ListWidth, height - 62f);
            float content = turbines.Count * (RowHeight + 6f);
            _scroll = GUI.BeginScrollView(view, _scroll, new Rect(0f, 0f, ListWidth - 18f, content));

            float y = 0f;
            foreach (TurbineView turbine in _world.Sorted(turbines))
            {
                DrawRow(new Rect(0f, y, ListWidth - 18f, RowHeight), turbine);
                y += RowHeight + 6f;
            }

            GUI.EndScrollView();
        }

        private void DrawRow(Rect row, TurbineView turbine)
        {
            bool selected = turbine.Id == _world.SelectedTurbineId;
            FleetRiskRow data = turbine.Row;

            GUI.color = selected ? new Color(1f, 0.78f, 0.30f, 0.16f) : TrackFill;
            GUI.DrawTexture(row, Texture2D.whiteTexture);
            GUI.color = Color.white;

            float health = turbine.Health;
            GUI.color = FleetRisk.ColorFor(data);
            GUI.DrawTexture(new Rect(row.x, row.y + 3f, 4f, row.height - 6f), Texture2D.whiteTexture);
            GUI.color = Color.white;

            string worst = data != null && !string.IsNullOrEmpty(data.ttf_band) ? data.ttf_band : string.Empty;
            string label = $"{turbine.Id,-5} {(int)(health * 100f),3}%  {worst}";

            var click = new Rect(row.x + 12f, row.y, row.width - 96f, row.height);
            if (GUI.Button(click, label, selected ? SelectedRowStyle() : RowStyle()) && !selected)
            {
                SelectionRequested?.Invoke(turbine.Id);
            }

            if (GUI.Button(new Rect(row.x + row.width - 92f, row.y + 3f, 84f, row.height - 6f), "Go to"))
            {
                _world.TeleportTo(turbine.Id);
            }
        }

        private void DrawMinimap()
        {
            Vector3 center = _world.SiteCenter;
            float extent = Mathf.Max(60f, _world.SiteExtent);
            var panel = new Rect(Screen.width - MapSize - Margin, Screen.height - MapSize - Margin,
                MapSize, MapSize);

            GUI.color = PanelFill;
            GUI.DrawTexture(panel, Texture2D.whiteTexture);
            GUI.color = Color.white;

            Label(panel.x + 10f, panel.y + 6f, MapSize - 20f, "MINIMAP", HeaderStyle());

            float inset = 26f;
            var map = new Rect(panel.x + inset, panel.y + inset, panel.width - inset * 2f,
                panel.height - inset - 12f);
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

        private void DrawAlerts()
        {
            IReadOnlyList<FleetAlert> alerts = _world.RecentAlerts;
            if (alerts.Count == 0)
            {
                return;
            }

            var panel = new Rect(Screen.width - 420f - Margin, Margin, 420f,
                28f + Mathf.Min(alerts.Count, 3) * 24f);
            GUI.color = PanelFill;
            GUI.DrawTexture(panel, Texture2D.whiteTexture);
            GUI.color = Color.white;

            Label(panel.x + 12f, panel.y + 8f, 400f, "ALERTS", HeaderStyle());

            float y = panel.y + 32f;
            for (int i = 0; i < Mathf.Min(alerts.Count, 3); i++)
            {
                FleetAlert alert = alerts[i];
                GUI.color = new Color(1f, 0.72f, 0.35f);
                Label(panel.x + 12f, y, 400f, $"{alert.turbine_id} · {alert.Headline}", AlertStyle());
                GUI.color = Color.white;
                y += 24f;
            }
        }

        private void DrawReturn()
        {
            var button = new Rect(Screen.width - 190f - Margin, Screen.height - MapSize - Margin - 34f, 190f, 28f);
            if (GUI.Button(button, "Return to map"))
            {
                _world.ReturnToMap();
            }
        }

        private static void Label(float x, float y, float width, string text, GUIStyle style)
        {
            GUI.Label(new Rect(x, y, width, 24f), text, style);
        }

        private GUIStyle RowStyle()
        {
            if (_row == null)
            {
                _row = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft };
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
                    fontStyle = FontStyle.Bold
                };
            }

            return _rowSelected;
        }

        private GUIStyle HeaderStyle()
        {
            if (_header == null)
            {
                _header = new GUIStyle(GUI.skin.label) { fontSize = 15, fontStyle = FontStyle.Bold };
            }

            return _header;
        }

        private GUIStyle SmallStyle()
        {
            if (_small == null)
            {
                _small = new GUIStyle(GUI.skin.label) { fontSize = 12 };
            }

            return _small;
        }

        private GUIStyle AlertStyle()
        {
            if (_alert == null)
            {
                _alert = new GUIStyle(GUI.skin.label) { fontSize = 12 };
            }

            return _alert;
        }
    }
}