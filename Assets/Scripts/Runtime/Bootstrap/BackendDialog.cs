using System;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Vrar.Bootstrap
{
    /// <summary>
    /// The one modal that asks where the telemetry service is. Boot opens it when
    /// the device has no saved endpoint; the map and the in-world fleet panel open
    /// it again when the operator wants a different service.
    ///
    /// Deliberately IMGUI, like the rest of the client: no prefab, no assets and no
    /// scene wiring, so the exportable build asks the question on any machine
    /// without a scene edit. It lives on the persistent <see cref="AppState"/> so
    /// it survives the map/world round trip, and it draws at the lowest GUI depth
    /// so it sits over whatever screen opened it.
    /// </summary>
    public sealed class BackendDialog : MonoBehaviour
    {
        private const string FieldName = "vrar-backend-url";
        private const int MaxLength = 220;

        private static readonly Color Dim = new Color(0.01f, 0.015f, 0.02f, 0.74f);
        private static readonly Color PanelFill = new Color(0.04f, 0.05f, 0.07f, 0.98f);
        private static readonly Color PlateFill = new Color(1f, 1f, 1f, 0.07f);
        private static readonly Color Accent = new Color(1f, 0.78f, 0.30f);
        private static readonly Color AccentHover = new Color(1f, 0.86f, 0.48f);
        private static readonly Color Muted = new Color(0.62f, 0.66f, 0.72f);
        private static readonly Color Faint = new Color(0.42f, 0.46f, 0.52f);
        private static readonly Color Warning = new Color(0.96f, 0.70f, 0.22f);
        private static readonly Color Ink = new Color(0.06f, 0.07f, 0.09f);

        private static BackendDialog _instance;

        private AppState _app;
        private bool _open;
        private bool _cancellable;
        private bool _focusPending;
        private string _draft = string.Empty;
        private string _error = string.Empty;
        private Vector2 _pointer;

        private GUIStyle _eyebrow;
        private GUIStyle _title;
        private GUIStyle _body;
        private GUIStyle _field;
        private GUIStyle _hint;
        private GUIStyle _button;
        private GUIStyle _quiet;

        /// <summary>True while the modal owns the screen and the keyboard.</summary>
        public static bool IsOpen => _instance != null && _instance._open;

        /// <summary>True when the modal was closed by a successful Connect.</summary>
        public bool Connected { get; private set; }

        /// <summary>The persistent dialog, created on the app state if needed.</summary>
        public static BackendDialog EnsureExists()
        {
            if (_instance != null)
            {
                return _instance;
            }

            AppState app = AppState.EnsureExists(pollImmediately: false);
            _instance = app.GetComponent<BackendDialog>();
            if (_instance == null)
            {
                _instance = app.gameObject.AddComponent<BackendDialog>();
            }

            return _instance;
        }

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(this);
                return;
            }

            _instance = this;
            _app = GetComponent<AppState>();
        }

        private void OnDestroy()
        {
            if (_instance == this)
            {
                _instance = null;
            }
        }

        /// <summary>
        /// Show the URL field. Boot passes <c>cancellable: false</c> so the app
        /// cannot fall through to the map without an answer; the edit paths leave
        /// Escape and Cancel available.
        /// </summary>
        public void Open(bool cancellable = true)
        {
            if (_open)
            {
                return;
            }

            _app = _app != null ? _app : AppState.Instance;
            _draft = _app != null ? _app.Endpoint : BackendEndpoint.Default;
            _error = string.Empty;
            _cancellable = cancellable;
            _focusPending = true;
            Connected = false;
            _open = true;

            // The modal is typed into, so the pointer must be free even when the
            // operator opened it from a world that had captured the mouse.
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        public void Close()
        {
            _open = false;
            _error = string.Empty;
        }

        private void OnGUI()
        {
            if (!_open)
            {
                return;
            }

            // Lower depth draws on top: this must cover the map or the fleet panel.
            GUI.depth = -1000;
            EnsureStyles();

            float scale = Mathf.Clamp(Screen.height / 900f, 1f, 2.5f);

            // Manual hit tests below use reference pixels; the event arrives in
            // screen pixels. Controls drawn through GUI.matrix do their own inverse.
            _pointer = Event.current.mousePosition / scale;

            Matrix4x4 previousMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));

            try
            {
                float width = Screen.width / scale;
                float height = Screen.height / scale;

                Fill(new Rect(0f, 0f, width, height), Dim);

                float panelWidth = Mathf.Clamp(width * 0.5f, 520f, 720f);
                const float panelHeight = 356f;
                var panel = new Rect(
                    (width - panelWidth) * 0.5f,
                    (height - panelHeight) * 0.5f,
                    panelWidth,
                    panelHeight);

                Fill(panel, PanelFill);
                Fill(new Rect(panel.x, panel.y, panel.width, 3f), Accent);

                float pad = 36f;
                float x = panel.x + pad;
                float inner = panel.width - pad * 2f;
                float y = panel.y + 32f;

                Label(new Rect(x, y, inner, 14f), "TELEMETRY SERVICE", _eyebrow);
                y += 22f;
                Label(new Rect(x, y, inner, 38f), "Connect to the backend", _title);
                y += 46f;
                Label(
                    new Rect(x, y, inner, 44f),
                    "Enter the URL of the running telemetry service. It is saved on this device, "
                    + "so the next launch opens straight into the fleet.",
                    _body);
                y += 56f;

                Fill(new Rect(x, y, inner, 46f), PlateFill);
                GUI.SetNextControlName(FieldName);
                _draft = GUI.TextField(new Rect(x, y, inner, 46f), _draft, MaxLength, _field);
                if (_focusPending)
                {
                    GUI.FocusControl(FieldName);
                    _focusPending = false;
                }

                if (string.IsNullOrEmpty(_draft) && Event.current.type == EventType.Repaint)
                {
                    LabelTinted(
                        new Rect(x, y, inner, 46f),
                        "http://192.168.1.20:8000",
                        _field,
                        Faint);
                }

                y += 58f;
                LabelTinted(
                    new Rect(x, y, inner, 18f),
                    string.IsNullOrEmpty(_error)
                        ? "http:// or https://  ·  host and port  ·  no query string"
                        : _error,
                    _hint,
                    string.IsNullOrEmpty(_error) ? Faint : Warning);

                float buttonY = panel.yMax - 36f - 46f;
                var connect = new Rect(panel.xMax - pad - 160f, buttonY, 160f, 46f);
                bool submit = Button(connect, "CONNECT", primary: true);

                if (_cancellable)
                {
                    var cancel = new Rect(connect.x - 12f - 110f, buttonY, 110f, 46f);
                    if (Button(cancel, "CANCEL", primary: false))
                    {
                        Close();
                        return;
                    }
                }

                Event current = Event.current;
                bool enter = current.type == EventType.KeyDown
                    && (current.keyCode == KeyCode.Return || current.keyCode == KeyCode.KeypadEnter);
                bool escape = current.type == EventType.KeyDown && current.keyCode == KeyCode.Escape;

                // The TextField may consume Return before the event reaches us;
                // the device is the reliable source either way.
                Keyboard keyboard = Keyboard.current;
                if (keyboard != null)
                {
                    enter |= keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame;
                    escape |= keyboard.escapeKey.wasPressedThisFrame;
                }

                if (submit || enter)
                {
                    if (current.type == EventType.KeyDown)
                    {
                        current.Use();
                    }

                    Submit();
                    return;
                }

                if (_cancellable && escape)
                {
                    if (current.type == EventType.KeyDown)
                    {
                        current.Use();
                    }

                    Close();
                }
            }
            finally
            {
                GUI.matrix = previousMatrix;
            }
        }

        private void Submit()
        {
            if (_app == null)
            {
                _app = AppState.Instance;
            }

            if (_app == null)
            {
                _error = "The app is not ready yet.";
                return;
            }

            if (!_app.SetEndpoint(_draft, out string error))
            {
                _error = error;
                return;
            }

            Connected = true;
            Close();
        }

        private void EnsureStyles()
        {
            if (_title != null)
            {
                return;
            }

            _eyebrow = Make(10, FontStyle.Bold, Faint);
            _title = Make(30, FontStyle.Bold, Color.white);
            _body = Make(13, FontStyle.Normal, Muted, wrap: true);
            _hint = Make(11, FontStyle.Normal, Faint);

            _field = new GUIStyle(GUI.skin.textField)
            {
                fontSize = 17,
                alignment = TextAnchor.MiddleLeft,
                padding = new RectOffset(15, 15, 10, 10),
                clipping = TextClipping.Clip
            };
            _field.normal.background = null;
            _field.focused.background = null;
            _field.hover.background = null;
            _field.active.background = null;
            _field.normal.textColor = Color.white;
            _field.focused.textColor = Color.white;
            _field.hover.textColor = Color.white;
            _field.active.textColor = Color.white;

            _button = Make(15, FontStyle.Bold, Ink, TextAnchor.MiddleCenter);
            _quiet = Make(13, FontStyle.Bold, Color.white, TextAnchor.MiddleCenter);
        }

        private bool Button(Rect rect, string label, bool primary)
        {
            bool hover = rect.Contains(_pointer);
            Fill(rect, primary
                ? (hover ? AccentHover : Accent)
                : (hover ? new Color(1f, 1f, 1f, 0.16f) : PlateFill));

            bool pressed = GUI.Button(rect, GUIContent.none, GUIStyle.none);
            GUI.Label(rect, label, primary ? _button : _quiet);
            return pressed;
        }

        private static void Fill(Rect rect, Color color)
        {
            Color previous = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = previous;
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
