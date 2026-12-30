using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using Vrar.Bootstrap;
using Vrar.Turbine;

namespace Vrar.Presentation
{
    /// <summary>
    /// The bridge between walking the site and inspecting a machine.
    ///
    /// Walk close to a turbine and a plate appears: press P to look at it the way
    /// the MVP scene does — the component readout on the right, Tab cycling the
    /// parts, the camera flying to whichever component is focused, everything else
    /// fading to a shell. Escape gives the body and the mouse back.
    ///
    /// Inspection uses the operator's camera. It opens on the rotor side and
    /// orbits a focused part when dragged. Walking is suspended until inspection
    /// returns the lens to the operator.
    ///
    /// Proximity is measured from the operator to the tower foot in the horizontal
    /// plane. The site's own "Go to" already stands them inside that radius, so
    /// the prompt is waiting after the teleport rather than after a long walk; the
    /// spawn point is further out, so the world does not open with a prompt.
    /// </summary>
    public sealed class TurbineInspection : MonoBehaviour
    {
        [Header("Proximity")]
        [Tooltip("Horizontal distance from the operator to a tower foot at which the prompt appears.")]
        [SerializeField, Min(1f)] private float _range = 120f;

        [Header("Camera")]
        [SerializeField, Min(0.1f)] private float _flySpeed = 7.5f;

        [Tooltip("How much of the frame the whole machine fills when the view opens.")]
        [SerializeField, Range(0.3f, 1f)] private float _machineFill = 0.80f;
        [SerializeField, Min(1f)] private float _machineMinDistance = 50f;

        [Tooltip("How much of the frame a single component fills once it is focused.")]
        [SerializeField, Range(0.3f, 1f)] private float _componentFill = 0.77f;
        [SerializeField, Min(1f)] private float _componentMinDistance = 4f;

        private PlayerAvatar _avatar;
        private HudOverlay _hud;
        private IList<TurbineView> _turbines;
        private Action<string> _select;
        private TurbineView _nearby;
        private TurbineView _inspecting;
        private TurbineRig _rig;
        private ComponentFocusIsolation _isolation;
        private Camera _camera;
        private Light _closeupLight;
        private Rect _returnViewport;
        private float _returnFov;
        private Vector3 _framedCenter;
        private float _cameraDistance;
        private bool _snap;

        public bool IsActive => _inspecting != null;
        public bool PromptVisible => !IsActive && _nearby != null;
        public string NearbyTurbineId => _nearby != null ? _nearby.Id : null;
        public string InspectingTurbineId => _inspecting != null ? _inspecting.Id : null;

        /// <summary>Where the inspection camera is aimed this frame.</summary>
        public Vector3 LastTargetPosition { get; private set; }

        /// <summary>What it is aimed at — the focused component, or the whole machine.</summary>
        public Vector3 LastLookPoint { get; private set; }

        /// <summary>Proximity radius, in metres. Exposed for tuning and tests.</summary>
        public float Range
        {
            get => _range;
            set => _range = Mathf.Max(1f, value);
        }

        public void Bind(PlayerAvatar avatar, HudOverlay hud, IList<TurbineView> turbines,
            Action<string> select = null)
        {
            _avatar = avatar;
            _hud = hud;
            _turbines = turbines;
            _select = select;
        }

        private void Update()
        {
            if (_avatar == null || _turbines == null || BackendDialog.IsOpen)
            {
                return;
            }

            Keyboard keyboard = Keyboard.current;

            if (IsActive)
            {
                if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame)
                {
                    Exit();
                }

                return;
            }

            FindNearest();

            if (_nearby != null && keyboard != null && keyboard.pKey.wasPressedThisFrame)
            {
                Enter(_nearby);
            }
        }

        /// <summary>Step through the machines and remember the closest one inside the radius.</summary>
        private void FindNearest()
        {
            Vector3 operatorFeet = _avatar.transform.position;
            float bestSqr = _range * _range;
            TurbineView best = null;

            foreach (TurbineView view in _turbines)
            {
                if (view == null || view.Rig == null)
                {
                    continue;
                }

                float dx = view.WorldPosition.x - operatorFeet.x;
                float dz = view.WorldPosition.z - operatorFeet.z;
                float sqr = dx * dx + dz * dz;
                if (sqr <= bestSqr)
                {
                    bestSqr = sqr;
                    best = view;
                }
            }

            _nearby = best;
        }

        /// <summary>Enter the view for the machine with this id, if the world knows it.</summary>
        public bool Enter(string turbineId)
        {
            if (_turbines == null)
            {
                return false;
            }

            foreach (TurbineView view in _turbines)
            {
                if (view != null && view.Id == turbineId)
                {
                    return Enter(view);
                }
            }

            return false;
        }

        /// <summary>
        /// Open the MVP-style inspection for one machine: bind the readout and the
        /// focus isolation to it, hand the camera over and frame the whole turbine.
        /// </summary>
        public bool Enter(TurbineView view)
        {
            if (IsActive || view == null || view.Rig == null || _avatar == null || _hud == null)
            {
                return false;
            }

            _inspecting = view;
            _rig = view.Rig;
            _nearby = view;

            // The readout describes the machine being inspected, not whichever one
            // the fleet list happened to select. Selecting it also keeps the beacon
            // and the frame budget pointed at the right machine.
            _select?.Invoke(view.Id);

            _hud.SetRig(_rig);
            _hud.Focus.Clear();
            _hud.SetOperatorView(true);
            _hud.SetPanelEnabled(true);

            _isolation = _rig.GetComponent<ComponentFocusIsolation>();
            if (_isolation == null)
            {
                _isolation = _rig.gameObject.AddComponent<ComponentFocusIsolation>();
            }

            _isolation.Bind(_rig, _hud.Focus);
            _isolation.SetHideContext(true);
            _hud.BindInspection(Exit, visible => _isolation?.SetHideContext(!visible));

            _camera = _avatar.Camera;
            if (_camera != null)
            {
                _returnViewport = _camera.rect;
                _returnFov = _camera.fieldOfView;
            }

            _avatar.SetControlEnabled(false);
            _avatar.SetCursorCaptured(false);

            _snap = true;
            DriveCamera();

            return true;
        }

        /// <summary>Close the view, restore the machine's materials and give control back.</summary>
        public bool Exit()
        {
            if (!IsActive)
            {
                return false;
            }

            _hud?.Focus.Clear();
            _hud?.SetPanelEnabled(false);
            _hud?.BindInspection(null, null);
            if (_camera != null)
            {
                _camera.rect = _returnViewport;
                _camera.fieldOfView = _returnFov;
            }

            if (_isolation != null)
            {
                if (Application.isPlaying)
                {
                    Destroy(_isolation);
                }
                else
                {
                    DestroyImmediate(_isolation);
                }

                _isolation = null;
            }

            if (_closeupLight != null)
            {
                _closeupLight.enabled = false;
            }

            _rig = null;
            _inspecting = null;
            _camera = null;

            if (_avatar != null)
            {
                _avatar.SetControlEnabled(true);
                _avatar.SetCursorCaptured(true);
            }

            return true;
        }

        private void OnDisable()
        {
            Exit();
        }

        private void LateUpdate()
        {
            if (!IsActive)
            {
                return;
            }

            DriveCamera();
        }

        private void DriveCamera()
        {
            if (_camera == null)
            {
                return;
            }

            var viewport = new Rect(0f, 0f, _hud.PanelLeft / Mathf.Max(1f, Screen.width), 1f);
            if (_camera.rect != viewport)
            {
                _camera.rect = viewport;
            }

            Avatar.ComponentAvatar part = _hud.Focus.HasFocus ? _rig.Avatar(_hud.Focus.ComponentId) : null;
            bool focused = part != null;
            Transform root = focused ? part.transform : _rig.transform;
            if (!TryGetFramingBounds(root, focused, out Bounds bounds))
            {
                return;
            }

            Transform rotor = _rig.Rotor;
            Vector3 front = ComponentFraming.FrontAxis(_rig);
            Vector3 outward = focused ? _hud.InspectionDirection(front) : front;
            bool closeup = focused && part.ComponentId != "blade_set";
            float clearance = ComponentFraming.FrontClearance(rotor, bounds.center, front);
            float minimum = Mathf.Max(clearance, focused ? _componentMinDistance : _machineMinDistance);
            float fill = focused ? _componentFill : _machineFill;
            float fov = closeup
                ? ComponentFraming.CloseupFov(bounds, front, _camera, minimum, fill, _returnFov) : _returnFov;
            float distance = ComponentFraming.ViewDistance(bounds, outward, _camera, fov, fill, minimum);
            ComponentFraming.LightCloseup(transform, ref _closeupLight, closeup, bounds.center, outward);

            LastLookPoint = bounds.center;
            LastTargetPosition = ComponentFraming.OrbitPosition(bounds.center, outward, distance,
                _rig.transform.position.y);

            // Ease the target and framing as parts change. Mouse input changes
            // the orbit angle directly, so the view keeps up with the drag.
            float blend = _snap ? 1f : 1f - Mathf.Exp(-_flySpeed * Time.deltaTime);
            _snap = false;
            _framedCenter = Vector3.Lerp(_framedCenter, bounds.center, blend);
            _cameraDistance = Mathf.Lerp(_cameraDistance, distance, blend);
            float radius = Mathf.Max(_cameraDistance,
                ComponentFraming.FrontClearance(rotor, _framedCenter, front));
            Vector3 position = ComponentFraming.OrbitPosition(_framedCenter, outward, radius, _rig.transform.position.y);
            _camera.fieldOfView = Mathf.Lerp(_camera.fieldOfView, fov, blend);
            _avatar.SetExternalCameraPose(position, Quaternion.LookRotation(_framedCenter - position, Vector3.up));
        }

        /// <summary>
        /// The bounds to frame, with the rotor's swept volume standing in for
        /// wherever its blades happen to be. The blades turn every frame, so the
        /// union of their renderers moves with them; a camera framed on that swings
        /// around the hub with the rotor instead of watching the machine. The swept
        /// disc is the same shape at every angle, so the shot stays still.
        /// </summary>
        private bool TryGetFramingBounds(Transform root, bool component, out Bounds bounds)
        {
            Transform rotor = _rig != null ? _rig.Rotor : null;
            if (rotor == null)
            {
                return ComponentFraming.TryGetBounds(root, out bounds);
            }

            if (component && (root == rotor || root.IsChildOf(rotor)))
            {
                bounds = ComponentFraming.RotorSweep(rotor);
                return true;
            }

            if (!component)
            {
                return TryGetStaticBounds(rotor, out bounds);
            }

            return ComponentFraming.TryGetBounds(root, out bounds);
        }

        /// <summary>Everything that does not turn, plus the rotor's swept disc.</summary>
        private bool TryGetStaticBounds(Transform rotor, out Bounds bounds)
        {
            bounds = new Bounds(rotor.position, Vector3.zero);
            bool any = false;

            foreach (Renderer renderer in _rig.GetComponentsInChildren<Renderer>())
            {
                if (renderer == null || renderer.transform.IsChildOf(rotor))
                {
                    continue;
                }

                if (!any)
                {
                    bounds = renderer.bounds;
                    any = true;
                }
                else
                {
                    bounds.Encapsulate(renderer.bounds);
                }
            }

            Bounds sweep = ComponentFraming.RotorSweep(rotor);
            if (any)
            {
                bounds.Encapsulate(sweep);
            }
            else
            {
                bounds = sweep;
            }

            return true;
        }

        private void OnGUI()
        {
            if (!PromptVisible || BackendDialog.IsOpen)
            {
                return;
            }

            Matrix4x4 previousMatrix = GUI.matrix;
            float scale = OperatorPanelTheme.Scale;
            GUI.matrix = previousMatrix * Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            try
            {
                float width = Mathf.Min(298f, OperatorPanelTheme.Width - 36f);
                var plate = new Rect((OperatorPanelTheme.Width - width) * 0.5f,
                    OperatorPanelTheme.Height - 109f, width, 51f);
                OperatorPanelTheme.PanelFrame(plate);
                OperatorPanelTheme.Chip(new Rect(plate.x + 11f, plate.y + 11f, 30f, 29f), "P", OperatorPanelTheme.Accent);
                OperatorPanelTheme.Label(new Rect(plate.x + 53f, plate.y + 6f, width - 64f, 39f),
                    $"Inspect turbine {_nearby.Id}", 15, OperatorPanelTheme.Text, true);
            }
            finally
            {
                GUI.matrix = previousMatrix;
            }
        }
    }
}
