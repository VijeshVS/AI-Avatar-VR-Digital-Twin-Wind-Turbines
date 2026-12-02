using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using Vrar.Fleet;

namespace Vrar.Bootstrap
{
    /// <summary>
    /// The site picker: the front door of the fleet experience.
    ///
    /// The screen is composed like a console rather than a form: a brand bar
    /// across the top, a title band with the fleet roll-up, a full-height list of
    /// sites on the left and a dossier for the highlighted site on the right, with
    /// a control strip pinned to the bottom. The dossier is what makes the empty
    /// sky worth the space: it turns the picker into a live readout of the site the
    /// operator is about to enter — worst health, at-risk count, nearest critical
    /// and the machines sorted worst-first.
    ///
    /// Deliberately IMGUI. The screen needs no assets, no prefab and no scene
    /// wiring, which keeps it reviewable as code and means a layout change is a
    /// one-file diff rather than a scene diff. The palette is the MVP HUD's: one
    /// dark translucent panel per job, an amber accent, health carried by colour
    /// and bars rather than by paragraphs. The scene behind it is the MVP's HDRI
    /// sky, so this reads as the same product rather than a debug overlay.
    ///
    /// This scene stays loaded while a site is open: entering a world is an
    /// additive load and this object is hidden rather than destroyed, so returning
    /// to the map keeps the scroll position and the selected site.
    /// </summary>
    public sealed class SiteSelectController : MonoBehaviour
    {
        private const string Brand = "VRAR";
        private const string BrandLine = "WIND FARM OPERATIONS";
        private const string Title = "Select a site";
        private const string Subtitle = "Live fleet health — pick a wind farm to walk into.";
        private const string Notice =
            "Synthetic data demonstrator — every turbine, fault and forecast is simulated by the telemetry service.";
        private const string Controls =
            "UP/DOWN SELECT  ·  ENTER SITE  ·  B BACKEND  ·  IN WORLD: WASD WALK, C VIEW";
        private const string DossierHeading = "SITE DOSSIER";
        private const string MachinesHeading = "MACHINES BY RISK";
        private const string EnterLabel = "ENTER SITE  ›";
        private const string EnteringLabel = "ENTERING SITE…";

        private const float TopBarHeight = 64f;
        private const float FooterHeight = 46f;
        private const float AccentBarHeight = 3f;
        private const float MinCardHeight = 124f;
        private const float MaxCardHeight = 236f;
        private const float MinCardGap = 14f;
        private const float MaxCardGap = 40f;
        private const float WideBreakpoint = 880f;
        private const float ReferenceHeight = 900f;

        private static readonly Color PanelFill = new Color(0.04f, 0.05f, 0.07f, 0.96f);
        private static readonly Color CardFill = new Color(0.05f, 0.06f, 0.08f, 0.94f);
        private static readonly Color CardHover = new Color(0.12f, 0.14f, 0.18f, 0.97f);
        private static readonly Color CardSelected = new Color(0.09f, 0.11f, 0.15f, 0.97f);
        private static readonly Color Accent = new Color(1f, 0.78f, 0.30f);
        private static readonly Color AccentHover = new Color(1f, 0.86f, 0.48f);
        private static readonly Color Muted = new Color(0.62f, 0.66f, 0.72f);
        private static readonly Color Faint = new Color(0.42f, 0.46f, 0.52f);
        private static readonly Color Hairline = new Color(1f, 1f, 1f, 0.08f);
        private static readonly Color PlateFill = new Color(1f, 1f, 1f, 0.06f);
        private static readonly Color TrackFill = new Color(1f, 1f, 1f, 0.10f);
        private static readonly Color Ink = new Color(0.06f, 0.07f, 0.09f);
        private static readonly Color Healthy = new Color(0.32f, 0.80f, 0.44f);
        private static readonly Color Warning = new Color(0.96f, 0.70f, 0.22f);
        private static readonly Color Critical = new Color(0.93f, 0.30f, 0.26f);

        private AppState _app;
        private Vector2 _scroll;
        private string _status = string.Empty;
        private string _selectedId = string.Empty;
        private bool _entering;
        private bool _visible = true;
        private Texture2D _backdrop;
        private Vector2 _pointer;

        private GUIStyle _brand;
        private GUIStyle _brandSub;
        private GUIStyle _eyebrow;
        private GUIStyle _title;
        private GUIStyle _subtitle;
        private GUIStyle _cardTitle;
        private GUIStyle _cardMeta;
        private GUIStyle _badge;
        private GUIStyle _index;
        private GUIStyle _statValue;
        private GUIStyle _statLabel;
        private GUIStyle _dossierName;
        private GUIStyle _dossierMeta;
        private GUIStyle _healthValue;
        private GUIStyle _state;
        private GUIStyle _machineId;
        private GUIStyle _machineValue;
        private GUIStyle _machineState;
        private GUIStyle _hint;
        private GUIStyle _hintRight;
        private GUIStyle _smallWhite;
        private GUIStyle _button;
        private GUIStyle _buttonQuiet;
        private GUIStyle _emptyTitle;
        private GUIStyle _emptyBody;

        private void Awake()
        {
            _app = AppState.EnsureExists();
            BuildBackdrop();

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
            if (_app != null)
            {
                _app.Fleet.SitesUpdated -= HandleSitesUpdated;
                _app.Fleet.RiskUpdated -= HandleRiskUpdated;
            }

            if (_backdrop != null)
            {
                Destroy(_backdrop);
                _backdrop = null;
            }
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

        private void HandleRiskUpdated()
        {
            // Cards and the dossier are drawn from the risk snapshot in OnGUI;
            // nothing to do here beyond keeping the poll alive.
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

            if (!_visible || _app.HasSite || _entering || BackendDialog.IsOpen)
            {
                return;
            }

            Keyboard keyboard = Keyboard.current;
            if (keyboard != null && keyboard.bKey.wasPressedThisFrame)
            {
                BackendDialog.EnsureExists().Open();
                return;
            }

            SiteInfo[] sites = _app.Fleet.SitesPayload?.sites;
            if (keyboard == null || sites == null || sites.Length == 0)
            {
                return;
            }

            if (keyboard.downArrowKey.wasPressedThisFrame)
            {
                StepSelection(sites, 1);
            }
            else if (keyboard.upArrowKey.wasPressedThisFrame)
            {
                StepSelection(sites, -1);
            }
            else if (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame)
            {
                SiteInfo site = EnsureSelection(sites);
                if (site != null)
                {
                    StartCoroutine(Enter(site));
                }
            }
        }

        private void OnGUI()
        {
            if (!_visible || _app.HasSite || BackendDialog.IsOpen)
            {
                return;
            }

            EnsureStyles();

            // Retina and 4K displays hand IMGUI a backbuffer measured in physical
            // pixels. Lay the screen out against a 1600x900 reference and scale the
            // whole matrix, so the type and the panels keep their proportions
            // instead of shrinking to half size on a high-density display.
            float scale = Mathf.Clamp(Screen.height / ReferenceHeight, 1f, 2.5f);
            _pointer = new Vector2(
                Event.current.mousePosition.x / scale,
                Event.current.mousePosition.y / scale);

            Matrix4x4 previousMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));

            try
            {
                float width = Screen.width / scale;
                float height = Screen.height / scale;
                float margin = Mathf.Clamp(width * 0.04f, 20f, 64f);

                DrawBackdrop(width, height);
                DrawTopBar(width, margin);

                float titleTop = TopBarHeight + 22f;
                float contentTop = titleTop + 62f;
                float contentBottom = height - FooterHeight - 18f;
                float contentHeight = Mathf.Max(200f, contentBottom - contentTop);
                float contentWidth = Mathf.Max(320f, width - margin * 2f);

                SiteInfo[] sites = _app.Fleet.SitesPayload?.sites;
                SiteInfo selected = EnsureSelection(sites);

                DrawTitle(margin, titleTop, contentWidth, sites);

                bool wide = contentWidth >= WideBreakpoint;
                float columnGap = Mathf.Clamp(contentWidth * 0.018f, 16f, 30f);
                float listWidth = wide
                    ? Mathf.Clamp(contentWidth * 0.40f, 340f, 660f)
                    : contentWidth;

                if (wide)
                {
                    float detailWidth = contentWidth - listWidth - columnGap;
                    DrawDossier(
                        new Rect(margin + listWidth + columnGap, contentTop, detailWidth, contentHeight),
                        sites,
                        selected);
                }

                DrawList(new Rect(margin, contentTop, listWidth, contentHeight), sites, selected, wide);
                DrawFooter(width, height, margin);
            }
            finally
            {
                GUI.matrix = previousMatrix;
            }
        }

        // ---------------------------------------------------------------- chrome

        /// <summary>
        /// A three-stop vertical wash over the sky: dark enough at the edges for
        /// the bars to sit on, light enough in the middle that the horizon still
        /// reads as the scene behind the menu.
        /// </summary>
        private void DrawBackdrop(float width, float height)
        {
            if (_backdrop != null)
            {
                GUI.DrawTexture(new Rect(0f, 0f, width, height), _backdrop, ScaleMode.StretchToFill);
            }
            else
            {
                Fill(new Rect(0f, 0f, width, height), new Color(0.03f, 0.04f, 0.06f, 0.82f));
            }
        }

        private void DrawTopBar(float width, float margin)
        {
            Fill(new Rect(0f, 0f, width, TopBarHeight), PanelFill);
            Fill(new Rect(0f, TopBarHeight - 1f, width, 1f), Hairline);

            Fill(new Rect(margin, (TopBarHeight - 20f) * 0.5f, 4f, 20f), Accent);
            Label(new Rect(margin + 14f, 18f, 90f, 28f), Brand, _brand);

            float brandWidth = _brand.CalcSize(new GUIContent(Brand)).x;
            float dividerX = margin + 14f + brandWidth + 14f;
            Fill(new Rect(dividerX, 22f, 1f, 20f), Hairline);
            Label(new Rect(dividerX + 14f, 24f, 280f, 16f), BrandLine, _brandSub);

            Connection(out string statusText, out Color statusColor);
            string sitesText = $"{_app.Fleet.SitesPayload?.sites?.Length ?? 0} SITES";

            float right = width - margin;
            float sitesWidth = _hint.CalcSize(new GUIContent(sitesText)).x;
            Label(new Rect(right - sitesWidth, 25f, sitesWidth + 1f, 16f), sitesText, _hint);

            float dividerRight = right - sitesWidth - 16f;
            Fill(new Rect(dividerRight, 22f, 1f, 20f), Hairline);

            float statusWidth = _hint.CalcSize(new GUIContent(statusText)).x;
            float statusX = dividerRight - 14f - statusWidth;
            Fill(new Rect(statusX - 14f, 28f, 7f, 7f), statusColor);
            LabelTinted(new Rect(statusX, 25f, statusWidth + 1f, 16f), statusText, _smallWhite, statusColor);
        }

        private void DrawTitle(float x, float y, float width, SiteInfo[] sites)
        {
            Label(new Rect(x, y, Mathf.Max(220f, width - 340f), 40f), Title, _title);
            Label(new Rect(x, y + 34f, Mathf.Max(220f, width - 340f), 20f), Subtitle, _subtitle);

            int atRisk = 0;
            int total = 0;
            foreach (FleetRiskRow row in _app.Fleet.RiskPayload?.turbines ?? Array.Empty<FleetRiskRow>())
            {
                if (row == null)
                {
                    continue;
                }

                total++;
                if (FleetRisk.IsAtRisk(row))
                {
                    atRisk++;
                }
            }

            string summary = total > 0
                ? $"{atRisk} OF {total} TURBINES AT RISK"
                : sites != null && sites.Length > 0 ? "RISK FEED PENDING" : string.Empty;
            if (string.IsNullOrEmpty(summary))
            {
                return;
            }

            float summaryWidth = _hint.CalcSize(new GUIContent(summary)).x;
            float summaryX = x + width - summaryWidth;
            Label(new Rect(summaryX, y + 10f, summaryWidth + 1f, 16f), summary, _hint);
            Fill(new Rect(summaryX - 14f, y + 16f, 6f, 6f), atRisk > 0 ? Critical : Healthy);
        }

        private void DrawFooter(float width, float height, float margin)
        {
            float top = height - FooterHeight;
            Fill(new Rect(0f, top, width, FooterHeight), PanelFill);
            Fill(new Rect(0f, top, width, 1f), Hairline);

            var retry = new Rect(width - margin - 78f, top + (FooterHeight - 26f) * 0.5f, 78f, 26f);
            var backend = new Rect(retry.x - 8f - 92f, retry.y, 92f, 26f);
            bool retryPressed = Chip(retry, "Retry");
            bool backendPressed = Chip(backend, "Backend");

            Label(new Rect(margin, top + 15f, 480f, 16f), Controls, _hint);

            float noticeX = margin + 490f;
            float noticeWidth = backend.x - noticeX - 24f;
            if (noticeWidth > 240f)
            {
                bool hasError = !string.IsNullOrEmpty(_status);
                LabelTinted(
                    new Rect(noticeX, top + 15f, noticeWidth, 16f),
                    hasError ? _status : Notice,
                    _hint,
                    hasError ? Warning : Faint);
            }

            if (retryPressed)
            {
                _status = string.Empty;
                _app.Fleet.Refresh();
            }

            if (backendPressed)
            {
                BackendDialog.EnsureExists().Open();
            }
        }

        // ------------------------------------------------------------------ list

        private void DrawList(Rect view, SiteInfo[] sites, SiteInfo selected, bool wide)
        {
            if (sites == null || sites.Length == 0)
            {
                DrawEmptyState(view);
                return;
            }

            int count = sites.Length;
            float minGap = count > 1 ? MinCardGap : 0f;
            float cardHeight = Mathf.Clamp(
                (view.height - minGap * (count - 1)) / count,
                MinCardHeight,
                MaxCardHeight);
            float gap = count > 1
                ? Mathf.Clamp((view.height - count * cardHeight) / (count - 1), MinCardGap, MaxCardGap)
                : 0f;

            float contentHeight = count * cardHeight + gap * (count - 1);
            float offset = contentHeight < view.height ? (view.height - contentHeight) * 0.5f : 0f;
            bool scroll = contentHeight > view.height + 0.5f;

            Vector2 pointer = _pointer;
            Vector2 origin = view.position;
            if (scroll)
            {
                // No scrollbars: the default skin's white bar cuts across the cards
                // and there is nothing here to drag that the wheel does not do.
                _scroll = GUI.BeginScrollView(
                    view,
                    _scroll,
                    new Rect(0f, 0f, view.width, contentHeight),
                    false,
                    false,
                    GUIStyle.none,
                    GUIStyle.none);
                pointer = pointer - view.position + _scroll;
                origin = Vector2.zero;
            }

            for (int i = 0; i < count; i++)
            {
                SiteInfo site = sites[i];
                if (site == null)
                {
                    continue;
                }

                var card = new Rect(
                    origin.x,
                    origin.y + offset + i * (cardHeight + gap),
                    view.width,
                    cardHeight);
                DrawCard(card, site, i + 1, selected, pointer, wide);
            }

            if (scroll)
            {
                GUI.EndScrollView();
            }
        }

        private void DrawCard(Rect card, SiteInfo site, int index, SiteInfo selected, Vector2 pointer, bool wide)
        {
            FleetRiskPayload risk = _app.Fleet.RiskPayload;
            int atRisk = FleetRisk.AtRiskCount(risk, site.id);
            float worst = FleetRisk.WorstHealth(risk, site.id);
            List<FleetRiskRow> rows = RiskRows(risk, site.id);
            bool hasRisk = rows.Count > 0;
            Color health = hasRisk ? FleetRisk.ColorForHealth(worst) : Faint;
            FleetRiskRow worstRow = hasRisk ? rows[0] : null;

            bool isSelected = selected != null && selected.id == site.id;
            bool hover = card.Contains(pointer);

            Fill(card, isSelected ? CardSelected : hover ? CardHover : CardFill);
            Fill(new Rect(card.x, card.y, card.width, 1f), Hairline);
            if (isSelected)
            {
                Outline(card, new Color(Accent.r, Accent.g, Accent.b, 0.85f));
            }

            // A coloured rail down the left edge: the site's health at a glance,
            // without relying on the badge's minified digits.
            Fill(new Rect(card.x, card.y, 4f, card.height), health);

            float pad = 22f;
            LabelTinted(
                new Rect(card.xMax - pad - 40f, card.y + 14f, 40f, 18f),
                index.ToString("00"),
                _index,
                isSelected ? Accent : Faint);

            // Name and metadata sit in the upper half; the worst machine and the
            // at-risk badge anchor the lower edge, so a card reads the same at the
            // minimum height and when the list stretches to fill the column.
            float textY = card.y + card.height * 0.5f - 48f;
            LabelTinted(
                new Rect(card.x + pad, textY, card.width - pad * 2f - 44f, 30f),
                site.DisplayName,
                _cardTitle,
                Color.white);
            Label(
                new Rect(card.x + pad, textY + 30f, card.width - pad * 2f, 18f),
                $"{site.biome}  ·  {site.turbine_count} turbines",
                _cardMeta);
            Label(
                new Rect(card.x + pad, textY + 50f, card.width - pad * 2f, 16f),
                $"LAT {site.lat:0.00}   LON {site.lon:0.00}",
                _hint);

            float bottomY = card.yMax - 42f;

            // When the list stretches to fill the column there is room for one more
            // read: a segmented ribbon of every machine, worst first. It turns the
            // card from a label into a small health profile.
            float ribbonTop = Mathf.Max(textY + 88f, card.y + card.height * 0.60f);
            if (ribbonTop + 24f < bottomY)
            {
                Label(new Rect(card.x + pad, ribbonTop - 14f, card.width - pad * 2f, 12f),
                    "TURBINE HEALTH", _eyebrow);
                LabelTinted(
                    new Rect(card.xMax - pad - 120f, ribbonTop - 14f, 120f, 12f),
                    $"{rows.Count} MACHINES",
                    _hintRight,
                    Faint);
                DrawHealthRibbon(
                    new Rect(card.x + pad, ribbonTop, card.width - pad * 2f, 8f),
                    rows);
            }

            // The narrow layout has no dossier, so the card itself is the way in and
            // says so instead of relying on the cursor.
            float badgeRight = wide ? card.xMax - pad : card.xMax - pad - 112f;
            if (!wide)
            {
                var enter = new Rect(card.xMax - pad - 96f, bottomY - 6f, 96f, 26f);
                Fill(enter, Accent);
                LabelTinted(enter, "ENTER  ›", _buttonQuiet, Ink);
            }

            string worstLine = worstRow == null
                ? "no risk data yet"
                : $"WORST {worstRow.turbine_id}  ·  {Mathf.RoundToInt(worstRow.health * 100f)}%";
            float worstWidth = card.width - pad * 2f - (wide ? 132f : 268f);
            if (worstWidth > 120f)
            {
                LabelTinted(
                    new Rect(card.x + pad, bottomY, worstWidth, 16f),
                    worstLine,
                    _hint,
                    Faint);
            }

            string badge = !hasRisk ? "NO DATA" : atRisk > 0 ? $"{atRisk} AT RISK" : "ALL HEALTHY";
            LabelTinted(
                new Rect(badgeRight - 128f, bottomY, 128f, 16f),
                badge,
                _badge,
                !hasRisk ? Faint : atRisk > 0 ? health : Healthy);

            var track = new Rect(card.x + pad, card.yMax - 16f, card.width - pad * 2f, 4f);
            Fill(track, TrackFill);
            if (hasRisk)
            {
                Fill(new Rect(track.x, track.y, track.width * Mathf.Clamp01(worst), track.height), health);
            }

            if (GUI.Button(card, GUIContent.none, GUIStyle.none))
            {
                if (wide)
                {
                    _selectedId = site.id;
                }
                else if (!_entering)
                {
                    // Narrow layouts have no dossier, so a card is also the way in.
                    StartCoroutine(Enter(site));
                }
            }
        }

        private void DrawEmptyState(Rect view)
        {
            Fill(view, PanelFill);
            Fill(new Rect(view.x, view.y, view.width, AccentBarHeight), Accent);

            float y = view.y + view.height * 0.5f - 66f;
            Label(new Rect(view.x + 28f, y, view.width - 56f, 30f), "WAITING FOR FLEET DATA", _emptyTitle);
            Label(new Rect(view.x + 28f, y + 34f, view.width - 56f, 44f), StatusLine(), _emptyBody);

            if (Chip(new Rect(view.x + 28f, y + 88f, 90f, 28f), "Retry"))
            {
                _status = string.Empty;
                _app.Fleet.Refresh();
            }
        }

        // --------------------------------------------------------------- dossier

        private void DrawDossier(Rect panel, SiteInfo[] sites, SiteInfo site)
        {
            Fill(panel, PanelFill);
            Fill(new Rect(panel.x, panel.y, panel.width, AccentBarHeight), Accent);

            if (site == null)
            {
                Label(
                    new Rect(panel.x + 28f, panel.y + panel.height * 0.5f - 20f, panel.width - 56f, 40f),
                    "No site selected",
                    _emptyTitle);
                return;
            }

            float pad = Mathf.Clamp(panel.width * 0.05f, 22f, 34f);
            float innerWidth = panel.width - pad * 2f;
            int index = IndexOf(sites, site) + 1;
            int count = sites?.Length ?? 0;

            FleetRiskPayload risk = _app.Fleet.RiskPayload;
            float worst = FleetRisk.WorstHealth(risk, site.id);
            int atRisk = FleetRisk.AtRiskCount(risk, site.id);
            List<FleetRiskRow> rows = RiskRows(risk, site.id);
            bool hasRisk = rows.Count > 0;
            Color health = hasRisk ? FleetRisk.ColorForHealth(worst) : Faint;

            float y = panel.y + pad;
            Label(new Rect(panel.x + pad, y, innerWidth - 130f, 16f), DossierHeading, _eyebrow);
            LabelTinted(
                new Rect(panel.xMax - pad - 130f, y, 130f, 16f),
                $"{index:00} / {count:00}",
                _hintRight,
                Faint);
            y += 26f;

            Label(new Rect(panel.x + pad, y, innerWidth, 44f), site.DisplayName, _dossierName);
            y += 46f;

            string biome = string.IsNullOrEmpty(site.biome) ? "site" : site.biome;
            Label(
                new Rect(panel.x + pad, y, innerWidth, 18f),
                $"{biome.ToUpperInvariant()}   ·   LAT {site.lat:0.00}   LON {site.lon:0.00}",
                _dossierMeta);
            y += 30f;

            Fill(new Rect(panel.x + pad, y, innerWidth, 1f), Hairline);
            y += 20f;

            Label(new Rect(panel.x + pad, y, innerWidth, 16f), "FLEET HEALTH", _eyebrow);
            y += 18f;
            LabelTinted(
                new Rect(panel.x + pad, y, 180f, 52f),
                hasRisk ? $"{Mathf.RoundToInt(worst * 100f)}%" : "—",
                _healthValue,
                health);
            LabelTinted(
                new Rect(panel.xMax - pad - 220f, y + 18f, 220f, 20f),
                hasRisk ? StateText(atRisk, worst) : "NO DATA",
                _state,
                health);
            y += 52f;

            var bar = new Rect(panel.x + pad, y, innerWidth, 8f);
            Fill(bar, TrackFill);
            if (hasRisk)
            {
                Fill(new Rect(bar.x, bar.y, bar.width * Mathf.Clamp01(worst), bar.height), health);
            }

            y += 24f;

            // The call to action is pinned to the bottom so the dossier reads the
            // same at every window size; the sections above it give up space first.
            const float ctaHeight = 52f;
            var cta = new Rect(panel.x + pad, panel.yMax - pad - ctaHeight, innerWidth, ctaHeight);

            const float statsHeight = 66f;
            if (y + statsHeight + 24f < cta.y - 96f)
            {
                DrawStats(new Rect(panel.x + pad, y, innerWidth, statsHeight), site, rows, atRisk);
                y += statsHeight + 24f;
            }

            Label(new Rect(panel.x + pad, y, innerWidth - 120f, 16f), MachinesHeading, _eyebrow);
            LabelTinted(
                new Rect(panel.xMax - pad - 120f, y, 120f, 16f),
                "worst first",
                _hintRight,
                Faint);
            y += 22f;

            const float pitch = 32f;
            float rowsBottom = cta.y - 28f;
            int visible = Mathf.FloorToInt((rowsBottom - y) / pitch);
            if (rows.Count > 0 && visible > 0)
            {
                int shown = Mathf.Min(visible, rows.Count);
                for (int i = 0; i < shown; i++)
                {
                    DrawMachineRow(
                        new Rect(panel.x + pad, y + i * pitch, innerWidth, pitch - 6f),
                        rows[i]);
                }

                if (rows.Count > shown)
                {
                    LabelTinted(
                        new Rect(panel.x + pad, y + shown * pitch, innerWidth, 16f),
                        $"+{rows.Count - shown} more machines",
                        _hint,
                        Faint);
                }
            }
            else if (rows.Count == 0)
            {
                Label(
                    new Rect(panel.x + pad, y, innerWidth, 18f),
                    "no risk data for this site yet",
                    _hint);
            }

            LabelTinted(
                new Rect(panel.x + pad, cta.y - 22f, innerWidth, 16f),
                "or press ENTER",
                _hintRight,
                Faint);

            bool hover = cta.Contains(_pointer);
            Fill(cta, _entering
                ? new Color(0.42f, 0.45f, 0.50f, 0.92f)
                : hover ? AccentHover : Accent);

            if (GUI.Button(cta, GUIContent.none, GUIStyle.none) && !_entering)
            {
                StartCoroutine(Enter(site));
            }

            LabelTinted(
                new Rect(cta.x, cta.y, cta.width, cta.height),
                _entering ? EnteringLabel : EnterLabel,
                _button,
                _entering ? Color.white : Ink);
        }

        private void DrawStats(Rect area, SiteInfo site, List<FleetRiskRow> rows, int atRisk)
        {
            float gap = 10f;
            float tileWidth = (area.width - gap * 2f) / 3f;

            float nearestDays = float.MaxValue;
            foreach (FleetRiskRow row in rows)
            {
                if (row != null && FleetRisk.IsAtRisk(row))
                {
                    nearestDays = Mathf.Min(nearestDays, row.days_to_critical);
                }
            }

            string nearest = "—";
            if (nearestDays < float.MaxValue)
            {
                nearest = nearestDays <= 0f ? "NOW" : $"{nearestDays:0}d";
            }

            string atRiskText = rows.Count > 0 ? atRisk.ToString() : "—";
            StatTile(new Rect(area.x, area.y, tileWidth, area.height), site.turbine_count.ToString(), "TURBINES");
            StatTile(new Rect(area.x + tileWidth + gap, area.y, tileWidth, area.height), atRiskText, "AT RISK");
            StatTile(
                new Rect(area.x + (tileWidth + gap) * 2f, area.y, tileWidth, area.height),
                nearest,
                "NEAREST CRITICAL");
        }

        private void StatTile(Rect rect, string value, string label)
        {
            Fill(rect, PlateFill);
            Label(new Rect(rect.x + 14f, rect.y + 10f, rect.width - 28f, 30f), value, _statValue);
            Label(new Rect(rect.x + 14f, rect.y + 40f, rect.width - 28f, 14f), label, _statLabel);
        }

        /// <summary>One coloured segment per machine, worst first.</summary>
        private static void DrawHealthRibbon(Rect rect, List<FleetRiskRow> rows)
        {
            Fill(rect, TrackFill);
            if (rows.Count == 0)
            {
                return;
            }

            const float gap = 3f;
            float segment = (rect.width - gap * (rows.Count - 1)) / rows.Count;
            if (segment <= 1f)
            {
                return;
            }

            for (int i = 0; i < rows.Count; i++)
            {
                Color color = FleetRisk.ColorFor(rows[i]);
                Fill(
                    new Rect(rect.x + i * (segment + gap), rect.y, segment, rect.height),
                    new Color(color.r, color.g, color.b, 0.92f));
            }
        }

        private void DrawMachineRow(Rect row, FleetRiskRow riskRow)
        {
            Color health = FleetRisk.ColorFor(riskRow);

            Label(new Rect(row.x, row.y, 46f, row.height), riskRow.turbine_id, _machineId);
            LabelTinted(
                new Rect(row.xMax - 104f, row.y, 104f, row.height),
                StateText(riskRow),
                _machineState,
                health);
            LabelTinted(
                new Rect(row.xMax - 158f, row.y, 46f, row.height),
                $"{Mathf.RoundToInt(riskRow.health * 100f)}%",
                _machineValue,
                Color.white);

            float barX = row.x + 50f;
            float barWidth = row.xMax - 170f - barX;
            if (barWidth <= 8f)
            {
                return;
            }

            var bar = new Rect(barX, row.y + row.height * 0.5f - 3f, barWidth, 6f);
            Fill(bar, TrackFill);
            Fill(
                new Rect(bar.x, bar.y, bar.width * Mathf.Clamp01(riskRow.health), bar.height),
                health);
        }

        // ------------------------------------------------------------- behaviour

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

        private SiteInfo EnsureSelection(SiteInfo[] sites)
        {
            if (sites == null || sites.Length == 0)
            {
                return null;
            }

            if (!string.IsNullOrEmpty(_selectedId))
            {
                foreach (SiteInfo site in sites)
                {
                    if (site != null && site.id == _selectedId)
                    {
                        return site;
                    }
                }
            }

            foreach (SiteInfo site in sites)
            {
                if (site != null)
                {
                    _selectedId = site.id;
                    return site;
                }
            }

            return null;
        }

        private void StepSelection(SiteInfo[] sites, int direction)
        {
            int current = -1;
            for (int i = 0; i < sites.Length; i++)
            {
                if (sites[i] != null && sites[i].id == _selectedId)
                {
                    current = i;
                    break;
                }
            }

            if (current < 0)
            {
                current = 0;
            }

            for (int step = 1; step <= sites.Length; step++)
            {
                int next = ((current + direction * step) % sites.Length + sites.Length) % sites.Length;
                if (sites[next] != null)
                {
                    _selectedId = sites[next].id;
                    return;
                }
            }
        }

        private static int IndexOf(SiteInfo[] sites, SiteInfo site)
        {
            if (sites == null || site == null)
            {
                return 0;
            }

            for (int i = 0; i < sites.Length; i++)
            {
                if (sites[i] != null && sites[i].id == site.id)
                {
                    return i;
                }
            }

            return 0;
        }

        private static List<FleetRiskRow> RiskRows(FleetRiskPayload payload, string siteId)
        {
            var rows = new List<FleetRiskRow>();
            foreach (FleetRiskRow row in payload?.turbines ?? Array.Empty<FleetRiskRow>())
            {
                if (row != null && row.site_id == siteId)
                {
                    rows.Add(row);
                }
            }

            rows.Sort((left, right) => left.health.CompareTo(right.health));
            return rows;
        }

        private static string StateText(FleetRiskRow row)
        {
            if (row == null)
            {
                return "—";
            }

            return string.IsNullOrEmpty(row.health_state)
                ? FleetRisk.IsAtRisk(row) ? "AT RISK" : "HEALTHY"
                : row.health_state.ToUpperInvariant();
        }

        private static string StateText(int atRisk, float worst)
        {
            if (atRisk > 0)
            {
                return worst < 0.55f ? "CRITICAL" : "AT RISK";
            }

            return "HEALTHY";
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

        private void Connection(out string text, out Color color)
        {
            if (_app.Fleet.Online)
            {
                text = "LIVE";
                color = Healthy;
                return;
            }

            bool seen = _app.Fleet.SitesPayload != null;
            text = seen ? "SERVICE UNREACHABLE" : "CONNECTING";
            color = seen ? Critical : Warning;
        }

        // ---------------------------------------------------------------- drawing

        private void BuildBackdrop()
        {
            const int steps = 128;
            _backdrop = new Texture2D(1, steps, TextureFormat.RGBA32, false)
            {
                name = "SiteSelectBackdrop",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };

            var top = new Color(0.02f, 0.03f, 0.05f, 0.92f);
            var middle = new Color(0.03f, 0.05f, 0.08f, 0.58f);
            var bottom = new Color(0.02f, 0.03f, 0.05f, 0.88f);

            for (int row = 0; row < steps; row++)
            {
                float t = row / (float)(steps - 1);
                Color color = t > 0.5f
                    ? Color.Lerp(middle, top, (t - 0.5f) * 2f)
                    : Color.Lerp(bottom, middle, t * 2f);
                _backdrop.SetPixel(0, row, color);
            }

            _backdrop.Apply(false, true);
        }

        private void EnsureStyles()
        {
            if (_title != null)
            {
                return;
            }

            _brand = Make(18, FontStyle.Bold, Color.white);
            _brandSub = Make(11, FontStyle.Bold, Muted);
            _eyebrow = Make(10, FontStyle.Bold, Faint);
            _title = Make(30, FontStyle.Bold, Color.white);
            _subtitle = Make(14, FontStyle.Normal, Muted);
            _cardTitle = Make(22, FontStyle.Bold, Color.white);
            _cardMeta = Make(13, FontStyle.Normal, Muted);
            _badge = Make(12, FontStyle.Bold, Color.white, TextAnchor.MiddleRight);
            _index = Make(13, FontStyle.Bold, Color.white, TextAnchor.UpperRight);
            _statValue = Make(24, FontStyle.Bold, Color.white);
            _statLabel = Make(9, FontStyle.Bold, Faint);
            _dossierName = Make(34, FontStyle.Bold, Color.white);
            _dossierMeta = Make(12, FontStyle.Normal, Muted);
            _healthValue = Make(46, FontStyle.Bold, Color.white);
            _state = Make(12, FontStyle.Bold, Color.white, TextAnchor.MiddleRight);
            _machineId = Make(12, FontStyle.Bold, Color.white, TextAnchor.MiddleLeft);
            _machineValue = Make(12, FontStyle.Bold, Color.white, TextAnchor.MiddleRight);
            _machineState = Make(10, FontStyle.Bold, Color.white, TextAnchor.MiddleRight);
            _hint = Make(11, FontStyle.Normal, Faint);
            _hintRight = Make(11, FontStyle.Normal, Faint, TextAnchor.MiddleRight);
            _smallWhite = Make(12, FontStyle.Bold, Color.white);
            _button = Make(16, FontStyle.Bold, Ink, TextAnchor.MiddleCenter);
            _buttonQuiet = Make(13, FontStyle.Bold, Color.white, TextAnchor.MiddleCenter);
            _emptyTitle = Make(20, FontStyle.Bold, Color.white);
            _emptyBody = Make(13, FontStyle.Normal, Muted, TextAnchor.UpperLeft, wrap: true);
        }

        /// <summary>
        /// A button drawn like the HUD's chips: the fill is a colour we control, and
        /// an invisible button carries the click so the default skin's gradient does
        /// not fight the palette.
        /// </summary>
        private bool DrawButton(Rect rect, string label, bool primary)
        {
            bool hover = rect.Contains(_pointer);
            Color fill = primary
                ? (hover ? AccentHover : Accent)
                : (hover ? new Color(1f, 1f, 1f, 0.16f) : PlateFill);

            Fill(rect, fill);
            bool pressed = GUI.Button(rect, GUIContent.none, GUIStyle.none);
            GUI.Label(rect, label, primary ? _button : _buttonQuiet);
            return pressed;
        }

        /// <summary>A small quiet button in the panel's palette.</summary>
        private bool Chip(Rect rect, string label)
        {
            return DrawButton(rect, label, primary: false);
        }

        private static void Fill(Rect rect, Color color)
        {
            Color previous = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = previous;
        }

        private static void Outline(Rect rect, Color color)
        {
            Fill(new Rect(rect.x, rect.y, rect.width, 1f), color);
            Fill(new Rect(rect.x, rect.yMax - 1f, rect.width, 1f), color);
            Fill(new Rect(rect.x, rect.y, 1f, rect.height), color);
            Fill(new Rect(rect.xMax - 1f, rect.y, 1f, rect.height), color);
        }

        private static void Label(Rect rect, string text, GUIStyle style)
        {
            GUI.Label(rect, text, style);
        }

        private static void LabelTinted(Rect rect, string text, GUIStyle style, Color color)
        {
            Color previous = GUI.color;
            GUI.color = color;
            GUI.Label(rect, text, style);
            GUI.color = previous;
        }

        private static GUIStyle Make(
            int size,
            FontStyle fontStyle,
            Color color,
            TextAnchor anchor = TextAnchor.UpperLeft,
            bool wrap = false)
        {
            var style = new GUIStyle(GUI.skin.label)
            {
                fontSize = size,
                fontStyle = fontStyle,
                alignment = anchor,
                wordWrap = wrap,
                clipping = TextClipping.Clip
            };
            style.normal.textColor = color;
            return style;
        }
    }
}
