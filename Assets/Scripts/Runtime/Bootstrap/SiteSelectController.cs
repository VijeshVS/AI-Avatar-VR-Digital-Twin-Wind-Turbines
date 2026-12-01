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
    /// The visual language is the MVP HUD's: one dark translucent panel, an amber
    /// accent rule, measured text, health carried by colour rather than by a
    /// paragraph. The scene behind it is the MVP's HDRI sky, so this reads as the
    /// front door of the same product rather than a debug overlay.
    ///
    /// This scene stays loaded while a site is open: entering a world is an
    /// additive load and this object is hidden rather than destroyed, so returning
    /// to the map keeps the scroll position and costs one unload.
    /// </summary>
    public sealed class SiteSelectController : MonoBehaviour
    {
        private const string Title = "WIND FARM";
        private const string Subtitle = "choose a site to enter";
        private const string Notice =
            "Synthetic data demonstrator — every turbine, fault and forecast is simulated by the telemetry service.";
        private const string Controls =
            "ENTER SITE  ·  mouse look  ·  WASD walk  ·  C view  ·  V drone";

        private const float CardWidth = 560f;
        private const float CardHeight = 178f;
        private const float CardGap = 18f;
        private const float Margin = 48f;
        private const float AccentBarHeight = 3f;

        private static readonly Color PanelFill = new Color(0.04f, 0.05f, 0.07f, 0.96f);
        private static readonly Color CardFill = new Color(0.05f, 0.06f, 0.08f, 0.94f);
        private static readonly Color CardHover = new Color(0.10f, 0.12f, 0.16f, 0.96f);
        private static readonly Color Scrim = new Color(0.02f, 0.03f, 0.05f, 0.34f);
        private static readonly Color Accent = new Color(1f, 0.78f, 0.30f);
        private static readonly Color Muted = new Color(0.62f, 0.66f, 0.72f);
        private static readonly Color Faint = new Color(0.42f, 0.46f, 0.52f);
        private static readonly Color PlateFill = new Color(1f, 1f, 1f, 0.08f);

        private AppState _app;
        private Vector2 _scroll;
        private string _status = string.Empty;
        private bool _entering;
        private bool _visible = true;

        private GUIStyle _title;
        private GUIStyle _subtitle;
        private GUIStyle _cardTitle;
        private GUIStyle _cardMeta;
        private GUIStyle _badge;
        private GUIStyle _hint;
        private GUIStyle _button;
        private GUIStyle _buttonQuiet;

        private void Awake()
        {
            _app = AppState.EnsureExists();

            // The map is a menu: the pointer must be visible and free, including
            // when coming back from a world that had captured it.
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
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
            // The live state is read in OnGUI, so a stale "connecting…" can never
            // outlive the connection it describes.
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

            // The sky is bright; a scrim keeps white text legible over it without
            // hiding the landscape the scene is framed against.
            GUI.color = Scrim;
            GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), Texture2D.whiteTexture);
            GUI.color = Color.white;

            float x = Margin;
            float y = Margin;
            float column = CardWidth + 32f;

            // The header, the connection line and the notice share one panel: white
            // text over a bright HDRI is unreadable, and the notice is the one line
            // a first-time visitor must actually read.
            string status = StatusLine();
            float statusHeight = string.IsNullOrEmpty(status) ? 0f : 24f;
            float noticeHeight = HintStyle().CalcHeight(new GUIContent(Notice), CardWidth);
            float headerBottom = y + 46f + 26f + statusHeight + 8f + noticeHeight + 16f;

            DrawHeaderPanel(x - 16f, y - 16f, column, headerBottom - (y - 16f));
            Label(x, y, CardWidth, Title, TitleStyle(), 42f);
            y += 46f;
            Label(x, y, CardWidth, Subtitle, SubtitleStyle());
            y += 26f;

            if (statusHeight > 0f)
            {
                GUI.color = new Color(1f, 0.72f, 0.35f);
                Label(x, y, CardWidth, status, SubtitleStyle());
                GUI.color = Color.white;
                y += statusHeight;
            }

            y += 8f;
            GUI.color = new Color(1f, 1f, 1f, 0.62f);
            GUI.Label(new Rect(x, y, CardWidth, noticeHeight), Notice, HintStyle());
            GUI.color = Color.white;
            y = headerBottom + 14f;

            SiteInfo[] sites = _app.Fleet.SitesPayload?.sites;
            float contentHeight = Mathf.Max(1, sites?.Length ?? 1) * (CardHeight + CardGap);
            // Stop short of the footer plate, not the screen edge: three cards have to
            // fit at 1080p and a view that clips the last card's border reads as a
            // layout bug rather than as a list that scrolls.
            Rect view = new Rect(x, y, CardWidth, Mathf.Max(120f, Screen.height - y - 56f));
            Rect inner = new Rect(0f, 0f, CardWidth, contentHeight);

            // No scrollbars: the default skin's white bar cuts across the cards and
            // there is nothing here to drag that the wheel does not already do.
            _scroll = GUI.BeginScrollView(view, _scroll, inner, false, false,
                GUIStyle.none, GUIStyle.none);
            if (sites != null)
            {
                float cardY = 0f;
                foreach (SiteInfo site in sites)
                {
                    DrawCard(new Rect(0f, cardY, CardWidth, CardHeight), site);
                    cardY += CardHeight + CardGap;
                }
            }

            GUI.EndScrollView();

            DrawFooter(x);
        }

        /// <summary>
        /// What the connection is doing right now, or empty when the list is live.
        /// Computed per frame rather than latched on an event, so the map never keeps
        /// claiming to be connecting after the service has answered.
        /// </summary>
        private string StatusLine()
        {
            if (!string.IsNullOrEmpty(_status))
            {
                return _status;
            }

            if (!_app.Fleet.Online)
            {
                return _app.Fleet.SitesPayload == null
                    ? $"connecting to {_app.Fleet.Endpoint}…"
                    : $"telemetry service unreachable at {_app.Fleet.Endpoint} — retrying";
            }

            SiteInfo[] sites = _app.Fleet.SitesPayload?.sites;
            return sites == null || sites.Length == 0 ? "no sites in the payload" : string.Empty;
        }

        private void DrawHeaderPanel(float x, float y, float width, float height)
        {
            GUI.color = PanelFill;
            GUI.DrawTexture(new Rect(x, y, width, height), Texture2D.whiteTexture);
            GUI.color = Accent;
            GUI.DrawTexture(new Rect(x, y, width, AccentBarHeight), Texture2D.whiteTexture);
            GUI.color = Color.white;
        }

        private void DrawFooter(float x)
        {
            float top = Screen.height - 48f;

            GUI.color = PanelFill;
            GUI.DrawTexture(new Rect(x - 16f, top, CardWidth + 32f, 34f), Texture2D.whiteTexture);
            GUI.color = new Color(1f, 1f, 1f, 0.55f);
            GUI.Label(new Rect(x, top + 7f, CardWidth - 112f, 20f), Controls, HintStyle());
            GUI.color = Color.white;

            if (Chip(new Rect(x + CardWidth - 96f, top + 4f, 96f, 26f), "Retry"))
            {
                _status = string.Empty;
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
            float worst = FleetRisk.WorstHealth(risk, site.id);
            Color health = FleetRisk.ColorForHealth(worst);

            bool hover = card.Contains(Event.current.mousePosition);
            GUI.color = hover ? CardHover : CardFill;
            GUI.DrawTexture(card, Texture2D.whiteTexture);

            // A coloured rail down the left edge: the site's health at a glance,
            // without relying on the badge's minified digits.
            GUI.color = new Color(health.r, health.g, health.b, 0.95f);
            GUI.DrawTexture(new Rect(card.x, card.y, 5f, card.height), Texture2D.whiteTexture);

            // The health band, drawn as a bar under the card title: the noise a
            // percentage adds is not worth the precision it implies.
            var bar = new Rect(card.x + 24f, card.y + 108f, card.width - 48f, 6f);
            GUI.color = new Color(1f, 1f, 1f, 0.10f);
            GUI.DrawTexture(bar, Texture2D.whiteTexture);
            GUI.color = health;
            GUI.DrawTexture(new Rect(bar.x, bar.y, bar.width * Mathf.Clamp01(worst), bar.height),
                Texture2D.whiteTexture);
            GUI.color = Color.white;

            GUI.color = hover ? Accent : new Color(1f, 1f, 1f, 0.05f);
            GUI.DrawTexture(new Rect(card.x, card.y, card.width, 1f), Texture2D.whiteTexture);
            GUI.color = Color.white;

            float textX = card.x + 24f;
            float textWidth = card.width - 48f;

            Label(textX, card.y + 18f, textWidth, site.DisplayName, CardTitleStyle());

            int machines = site.turbine_ids?.Length ?? 0;
            Label(textX, card.y + 56f, textWidth,
                $"{site.turbine_count} turbines  ·  {site.biome}", CardMetaStyle());

            string badge = atRisk > 0 ? $"{atRisk} at risk" : "all healthy";
            GUI.color = atRisk > 0 ? new Color(0.93f, 0.30f, 0.26f) : new Color(0.32f, 0.80f, 0.44f);
            Label(textX, card.y + 80f, textWidth, badge, BadgeStyle());
            GUI.color = Color.white;

            Label(textX, card.y + 124f, textWidth,
                $"lat {site.lat:0.00}   lon {site.lon:0.00}   ·   {machines} machines", HintStyle());

            if (DrawButton(new Rect(card.x + card.width - 24f - 150f, card.y + card.height - 52f,
                    150f, 34f), "Enter site", primary: true))
            {
                StartCoroutine(Enter(site));
            }
        }

        /// <summary>
        /// A button drawn like the HUD's chips: the fill is a colour we control, and
        /// an invisible button carries the click so the default skin's gradient does
        /// not fight the palette.
        /// </summary>
        private bool DrawButton(Rect rect, string label, bool primary)
        {
            bool hover = rect.Contains(Event.current.mousePosition);
            Color fill = primary
                ? (hover ? new Color(1f, 0.86f, 0.48f) : Accent)
                : (hover ? new Color(1f, 1f, 1f, 0.16f) : PlateFill);

            GUI.color = fill;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = Color.white;

            bool pressed = GUI.Button(rect, GUIContent.none, GUIStyle.none);
            GUI.Label(rect, label, primary ? PrimaryButtonStyle() : QuietButtonStyle());
            return pressed;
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

        private static void Label(float x, float y, float width, string text, GUIStyle style,
            float height = 28f)
        {
            GUI.Label(new Rect(x, y, width, height), text, style);
        }

        /// <summary>A small quiet button in the panel's palette.</summary>
        private bool Chip(Rect rect, string label)
        {
            return DrawButton(rect, label, primary: false);
        }

        private GUIStyle TitleStyle()
        {
            return _title ??= Make(34, FontStyle.Bold, Color.white);
        }

        private GUIStyle SubtitleStyle()
        {
            return _subtitle ??= Make(17, FontStyle.Normal, Muted);
        }

        private GUIStyle CardTitleStyle()
        {
            return _cardTitle ??= Make(26, FontStyle.Bold, Color.white);
        }

        private GUIStyle CardMetaStyle()
        {
            return _cardMeta ??= Make(16, FontStyle.Normal, Muted);
        }

        private GUIStyle BadgeStyle()
        {
            return _badge ??= Make(18, FontStyle.Bold, Color.white);
        }

        private GUIStyle HintStyle()
        {
            return _hint ??= Make(13, FontStyle.Normal, Faint);
        }

        private GUIStyle QuietButtonStyle()
        {
            if (_buttonQuiet == null)
            {
                _buttonQuiet = Make(15, FontStyle.Bold, Color.white);
                _buttonQuiet.alignment = TextAnchor.MiddleCenter;
            }

            return _buttonQuiet;
        }

        private GUIStyle PrimaryButtonStyle()
        {
            if (_button == null)
            {
                _button = Make(15, FontStyle.Bold, new Color(0.06f, 0.07f, 0.09f));
                _button.alignment = TextAnchor.MiddleCenter;
            }

            return _button;
        }

        private static GUIStyle Make(int size, FontStyle fontStyle, Color color)
        {
            var style = new GUIStyle(GUI.skin.label) { fontSize = size, fontStyle = fontStyle };
            style.normal.textColor = color;
            return style;
        }
    }
}
