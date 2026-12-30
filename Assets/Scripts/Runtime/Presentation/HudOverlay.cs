using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using Vrar.Bootstrap;
using Vrar.Telemetry;
using Vrar.Turbine;

namespace Vrar.Presentation
{
    /// <summary>Component selection and telemetry for both Unity turbine views.</summary>
    public sealed partial class HudOverlay : MonoBehaviour
    {
        [SerializeField] private TurbineRig _rig;
        [SerializeField] private TelemetryFrame _lastFrame;
        [SerializeField] private bool _connected = true;
        [SerializeField] private string _statusLine = string.Empty;
        [SerializeField, Min(240f)] private float _width = 440f;
        [SerializeField] private bool _anchorRight;

        private readonly ComponentFocus _focus = new();
        private readonly List<string> _ids = new();
        private bool _panelEnabled = true;
        private bool _operatorView;

        public ComponentFocus Focus => _focus;
        public bool PanelEnabled => _panelEnabled;
        public bool PointerOver { get; private set; }
        public float PanelLeft => PanelX * OperatorPanelTheme.Scale;

        private float PanelWidth => Mathf.Min(_width,
            Mathf.Min(442f, OperatorPanelTheme.Width * 0.55f));
        private float PanelX => _operatorView ? OperatorPanelTheme.Width - PanelWidth
            : _anchorRight ? OperatorPanelTheme.Width - 16f - PanelWidth : 16f;

        public void SetRig(TurbineRig rig)
        {
            if (_rig != rig)
            {
                _lastFrame = null;
                _inspectionScroll = Vector2.zero;
                ResetInspectionOrbit();
            }

            _rig = rig;
            SyncOrder();
        }

        public void SetAnchorRight(bool anchorRight) => _anchorRight = anchorRight;
        public void SetWidth(float width) => _width = Mathf.Max(240f, width);
        public void SetOperatorView(bool operatorView) => _operatorView = operatorView;

        public void SetPanelEnabled(bool enabled)
        {
            _panelEnabled = enabled;
            if (!enabled)
            {
                _focus.Clear();
                PointerOver = false;
            }
        }

        public void SetFrame(TelemetryFrame frame, bool connected, string statusLine)
        {
            _lastFrame = frame;
            _connected = connected;
            _statusLine = statusLine;
        }

        private void SyncOrder()
        {
            _ids.Clear();
            if (_rig != null)
            {
                foreach (Avatar.ComponentAvatar avatar in _rig.Avatars)
                {
                    if (avatar != null)
                    {
                        _ids.Add(avatar.ComponentId);
                    }
                }
            }

            _focus.SetOrder(_ids);
        }

        private void Update()
        {
            if (!_panelEnabled || BackendDialog.IsOpen)
            {
                return;
            }

            SyncOrder();
            Keyboard keyboard = Keyboard.current;
            if (keyboard == null)
            {
                return;
            }

            if (keyboard.escapeKey.wasPressedThisFrame)
            {
                if (!_operatorView)
                {
                    _focus.Clear();
                }

                return;
            }

            if (keyboard.tabKey.wasPressedThisFrame || keyboard.rightArrowKey.wasPressedThisFrame)
            {
                _focus.Cycle(1);
                return;
            }

            if (keyboard.leftArrowKey.wasPressedThisFrame)
            {
                _focus.Cycle(-1);
                return;
            }

            for (int i = 0; i < _ids.Count && i < 9; i++)
            {
                if (keyboard[(Key)((int)Key.Digit1 + i)].wasPressedThisFrame)
                {
                    _focus.Select(i);
                    return;
                }
            }
        }

        private void OnGUI()
        {
            int orbitControl = GUIUtility.GetControlID(OrbitDragHint, FocusType.Passive);
            if (!_panelEnabled || BackendDialog.IsOpen)
            {
                ReleaseOrbitDrag(orbitControl);
                PointerOver = false;
                return;
            }

            Matrix4x4 previousMatrix = GUI.matrix;
            float scale = OperatorPanelTheme.Scale;
            GUI.matrix = previousMatrix * Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            try
            {
                DrawInspectionPanel(orbitControl);
            }
            finally
            {
                GUI.matrix = previousMatrix;
            }
        }
    }
}
