using System.Collections;
using UnityEngine;
using Vrar.Fleet;

namespace Vrar.Bootstrap
{
    /// <summary>
    /// The site picker: a card per site with its name, its turbine count, an
    /// "N at risk" badge and a health colour, all read off the fleet endpoints.
    ///
    /// Deliberately IMGUI again. The cards need no assets, no prefab and no scene
    /// wiring, which keeps the map reviewable as code and means a card layout
    /// change is a one-file diff rather than a scene diff.
    ///
    /// This scene stays loaded while a site is open: entering a world is an
    /// additive load and this object is hidden rather than destroyed, so returning
    /// to the map keeps the scroll position and costs one unload.
    /// </summary>
    public sealed class SiteSelectController : MonoBehaviour
    {
        private const string Title = "WIND FARM";
        private const string Subtitle = "choose a site";
        private const string Notice =
            "Synthetic data demonstrator — every turbine, fault and forecast is simulated by the telemetry service.";

        private const float CardWidth = 520f;
        private const float CardHeight = 176f;
        private const float CardGap = 18f;
        private const float Margin = 40f;

        private AppState _app;
        private Vector2 _scroll;
        private string _status = "connecting…";
        private bool _entering;
        private bool _visible = true;

        private GUIStyle _title;
        private GUIStyle _subtitle;
        private GUIStyle _cardTitle;
        private GUIStyle _cardMeta;
        private GUIStyle _badge;
        private GUIStyle _hint;

        private void Awake()
        {
            _app = AppState.EnsureExists();
        }

        private void Start()
        {
            _app.Fleet.SitesUpdated -= HandleSitesUpdated;
            _app.Fleet.RiskUpdated -= HandleRiskUpdated;
            _app.Fleet.SitesUpdated += HandleSitesUpdated;
            _app.Fleet.RiskUpdated += HandleRiskUpdated;
            _app.Fleet.Refresh();
        }

        private void OnDestroy()
        {
            if (_app == null)
            {
                return;
            }

            _app.Fleet.SitesUpdated -= HandleSitesUpdated;
            _app.Fleet.RiskUpdated -= HandleRiskUpdated;
        }

        /// <summary>Hide while a site is open; restored when the world unloads.</summary>
        public void SetVisible(bool visible)
        {
            _visible = visible;
        }

        private void HandleSitesUpdated()
        {
            _status = _app.Fleet.Online
                ? string.Empty
                : $"service unreachable at {_app.Fleet.Endpoint}";
        }

        private void Update()
        {
            // Returning from a world unloads the site scene and nothing else: this
            // object must come back with the map, or the operator is left with an
            // empty screen and no way to pick a site again.
            if (!_visible && !_app.HasSite)
            {
                SetVisible(true);
            }
        }

        private void HandleRiskUpdated()
        {
            // Cards are drawn from the risk snapshot in OnGUI; nothing to do here
            // beyond keeping the poll alive.
        }

        private void OnGUI()
        {
            if (!_visible || _app.HasSite)
            {
                return;
            }

            float x = Margin;
            float y = Margin;

            Label(x, y, CardWidth, Title, TitleStyle());
            y += 56f;
            Label(x, y, CardWidth, Subtitle, SubtitleStyle());
            y += 30f;

            if (!string.IsNullOrEmpty(_status))
            {
                GUI.color = new Color(1f, 0.72f, 0.35f);
                Label(x, y, CardWidth, _status, SubtitleStyle());
                GUI.color = Color.white;
                y += 24f;
            }

            GUI.color = new Color(1f, 1f, 1f, 0.72f);
            Label(x, y, CardWidth, Notice, HintStyle());
            GUI.color = Color.white;
            y += 32f;

            SiteInfo[] sites = _app.Fleet.SitesPayload?.sites;
            float contentHeight = Mathf.Max(1, sites?.Length ?? 1) * (CardHeight + CardGap);
            Rect view = new Rect(x, y, CardWidth, Mathf.Max(80f, Screen.height - y - 56f));
            Rect inner = new Rect(0f, 0f, CardWidth - 24f, contentHeight);

            _scroll = GUI.BeginScrollView(view, _scroll, inner);
            if (sites != null)
            {
                float cardY = 0f;
                foreach (SiteInfo site in sites)
                {
                    DrawCard(new Rect(0f, cardY, inner.width, CardHeight), site);
                    cardY += CardHeight + CardGap;
                }
            }
            else if (string.IsNullOrEmpty(_status))
            {
                _status = "no sites in the payload";
            }

            GUI.EndScrollView();

            if (GUI.Button(new Rect(x, Screen.height - 34f, 140f, 28f), "Retry"))
            {
                _app.Fleet.Refresh();
            }
        }

        private void DrawCard(Rect card, SiteInfo site)
        {
            if (site == null)
            {
                return;
            }

            FleetRiskPayload risk = _app.Fleet.RiskPayload;
            int atRisk = FleetRisk.AtRiskCount(risk, site.id);
            Color health = FleetRisk.ColorForHealth(FleetRisk.WorstHealth(risk, site.id));

            // A coloured rail down the left edge: the site's health at a glance,
            // without relying on the badge's minified digits.
            GUI.color = new Color(health.r, health.g, health.b, 0.9f);
            GUI.DrawTexture(new Rect(card.x, card.y, 6f, card.height), Texture2D.whiteTexture);
            GUI.color = new Color(1f, 1f, 1f, 0.06f);
            GUI.DrawTexture(card, Texture2D.whiteTexture);
            GUI.color = Color.white;

            float textX = card.x + 22f;
            float textWidth = card.width - 40f;

            Label(textX, card.y + 14f, textWidth, site.DisplayName, CardTitleStyle());

            int machines = site.turbine_ids?.Length ?? 0;
            string meta = $"{site.turbine_count} turbines · {site.biome}";
            Label(textX, card.y + 52f, textWidth, meta, CardMetaStyle());

            string badge = atRisk > 0 ? $"{atRisk} at risk" : "all healthy";
            GUI.color = atRisk > 0 ? new Color(0.92f, 0.28f, 0.24f) : new Color(0.30f, 0.78f, 0.42f);
            Label(textX, card.y + 78f, textWidth, badge, BadgeStyle());
            GUI.color = Color.white;

            Label(textX, card.y + 104f, textWidth,
                $"lat {site.lat:0.00}  lon {site.lon:0.00}  ·  {machines} machines", HintStyle());

            var enter = new Rect(textX, card.y + 130f, 150f, 34f);
            if (GUI.Button(enter, "Enter site"))
            {
                StartCoroutine(Enter(site));
            }
        }

        private IEnumerator Enter(SiteInfo site)
        {
            if (_entering)
            {
                yield break;
            }

            _entering = true;
            yield return SceneFlow.EnterSite(site, null, error =>
            {
                _status = error;
                _entering = false;
            });

            _entering = false;
            if (_app.HasSite)
            {
                SetVisible(false);
            }
        }

        private static void Label(float x, float y, float width, string text, GUIStyle style)
        {
            GUI.Label(new Rect(x, y, width, 26f), text, style);
        }

        private GUIStyle TitleStyle()
        {
            if (_title == null)
            {
                _title = new GUIStyle(GUI.skin.label) { fontSize = 34, fontStyle = FontStyle.Bold };
            }

            return _title;
        }

        private GUIStyle SubtitleStyle()
        {
            if (_subtitle == null)
            {
                _subtitle = new GUIStyle(GUI.skin.label) { fontSize = 16 };
            }

            return _subtitle;
        }

        private GUIStyle CardTitleStyle()
        {
            if (_cardTitle == null)
            {
                _cardTitle = new GUIStyle(GUI.skin.label) { fontSize = 24, fontStyle = FontStyle.Bold };
            }

            return _cardTitle;
        }

        private GUIStyle CardMetaStyle()
        {
            if (_cardMeta == null)
            {
                _cardMeta = new GUIStyle(GUI.skin.label) { fontSize = 14 };
            }

            return _cardMeta;
        }

        private GUIStyle BadgeStyle()
        {
            if (_badge == null)
            {
                _badge = new GUIStyle(GUI.skin.label) { fontSize = 16, fontStyle = FontStyle.Bold };
            }

            return _badge;
        }

        private GUIStyle HintStyle()
        {
            if (_hint == null)
            {
                _hint = new GUIStyle(GUI.skin.label) { fontSize = 13 };
            }

            return _hint;
        }
    }
}