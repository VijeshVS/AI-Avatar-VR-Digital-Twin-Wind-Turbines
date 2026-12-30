using System.Collections.Generic;
using UnityEngine;

namespace Vrar.Presentation
{
    /// <summary>Shared layout scale, surfaces and controls for the desktop operator panels.</summary>
    internal static class OperatorPanelTheme
    {
        public static readonly Color Panel = new Color32(13, 24, 36, 251);
        public static readonly Color Card = new Color32(21, 37, 53, 255);
        public static readonly Color Raised = new Color32(30, 51, 70, 255);
        public static readonly Color Border = new Color32(46, 67, 87, 255);
        public static readonly Color Text = new Color32(239, 246, 252, 255);
        public static readonly Color Muted = new Color32(162, 185, 205, 255);
        public static readonly Color Accent = new Color32(110, 218, 242, 255);
        public static readonly Color Healthy = new Color32(109, 224, 172, 255);
        public static readonly Color Warning = new Color32(255, 190, 99, 255);
        public static readonly Color Critical = new Color32(255, 126, 115, 255);

        private static readonly Dictionary<(int, bool, TextAnchor, bool), GUIStyle> Labels = new();
        private static GUIStyle _scrollTrack;
        private static GUIStyle _scrollThumb;

        public static float Scale => Mathf.Clamp(Screen.height / 900f, 0.70f, 1.9f);
        public static float Width => Screen.width / Scale;
        public static float Height => Screen.height / Scale;

        public static Vector2 BeginScroll(Rect view, Vector2 scroll, Rect content)
        {
            float overflow = content.height - view.height;
            if (overflow > 0.5f && view.height >= 25f)
            {
                if (_scrollTrack == null)
                {
                    _scrollTrack = ScrollStyle(SolidTexture(Border));
                    _scrollThumb = ScrollStyle(SolidTexture(new Color32(103, 138, 157, 255)));
                }

                var slider = new Rect(view.xMax - 8f, view.y, 6f, view.height);
                _scrollThumb.fixedHeight = Mathf.Clamp(view.height * view.height / content.height, 24f, view.height);
                scroll.y = GUI.VerticalSlider(slider, Mathf.Clamp(scroll.y, 0f, overflow), 0f, overflow,
                    _scrollTrack, _scrollThumb);
            }

            return GUI.BeginScrollView(view, scroll, content, false, false, GUIStyle.none, GUIStyle.none);
        }

        public static GUIStyle LabelStyle(int size, bool bold = false,
            TextAnchor alignment = TextAnchor.MiddleLeft, bool wrap = false)
        {
            var key = (size, bold, alignment, wrap);
            if (!Labels.TryGetValue(key, out GUIStyle style))
            {
                style = new GUIStyle(GUI.skin.label)
                {
                    fontSize = size,
                    fontStyle = bold ? FontStyle.Bold : FontStyle.Normal,
                    alignment = alignment,
                    wordWrap = wrap,
                    clipping = TextClipping.Clip,
                    padding = new RectOffset()
                };
                style.normal.textColor = Color.white;
                Labels.Add(key, style);
            }

            return style;
        }

        public static void Label(Rect rect, string value, int size, Color color, bool bold = false,
            TextAnchor align = TextAnchor.MiddleLeft, bool wrap = false)
        {
            Color previous = GUI.contentColor;
            GUI.contentColor = color;
            GUI.Label(rect, value, LabelStyle(size, bold, align, wrap));
            GUI.contentColor = previous;
        }

        public static void Fill(Rect rect, Color color, float radius = 0f)
        {
            if (rect.width > 0f && rect.height > 0f && Event.current.type == EventType.Repaint)
            {
                GUI.DrawTexture(rect, Texture2D.whiteTexture, ScaleMode.StretchToFill, true,
                    0f, color, 0f, radius);
            }
        }

        public static void PanelFrame(Rect rect)
        {
            Fill(rect, Border, 15f);
            Fill(Inset(rect, 1f), Panel, 14f);
        }

        public static bool Button(Rect rect, string text, bool primary = false, bool selected = false)
        {
            bool hover = rect.Contains(Event.current.mousePosition);
            Color background = primary ? Accent : selected || hover ? Raised : Card;
            if (primary && hover)
            {
                background = Color.Lerp(Accent, Color.white, 0.16f);
            }

            if (!primary)
            {
                Fill(rect, Border, 8f);
            }

            Fill(primary ? rect : Inset(rect, 1f), background, primary ? 8f : 7f);
            Label(rect, text, 13, primary ? Panel : selected ? Accent : Text, true, TextAnchor.MiddleCenter);
            return GUI.Button(rect, GUIContent.none, GUIStyle.none);
        }

        public static void Chip(Rect rect, string text, Color color)
        {
            Fill(rect, Color.Lerp(Card, color, 0.15f), rect.height * 0.5f);
            Label(rect, text, 12, color, true, TextAnchor.MiddleCenter);
        }

        public static void Meter(Rect rect, float health, Color color)
        {
            Fill(rect, Border, rect.height * 0.5f);
            rect.width *= Mathf.Clamp01(health);
            Fill(rect, color, rect.height * 0.5f);
        }

        public static Color Health(float health)
        {
            return health < 0.55f ? Critical : health < 0.85f ? Warning : Healthy;
        }

        public static string Readable(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "—";
            }

            value = value.Replace('_', ' ');
            return char.ToUpperInvariant(value[0]) + value.Substring(1);
        }

        public static Rect Inset(Rect rect, float padding)
        {
            return new Rect(rect.x + padding, rect.y + padding, rect.width - padding * 2f,
                rect.height - padding * 2f);
        }

        private static Texture2D SolidTexture(Color color)
        {
            var texture = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
            texture.SetPixel(0, 0, color);
            texture.Apply();
            return texture;
        }

        private static GUIStyle ScrollStyle(Texture2D background)
        {
            var style = new GUIStyle { fixedWidth = 6f, stretchHeight = true };
            style.normal.background = background;
            style.hover.background = background;
            style.active.background = background;
            return style;
        }
    }
}
