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
    /// The view is the operator's own camera, not a second one: the body stays
    /// standing where they were (which is also what keeps the operator's side of
    /// the machine the side the camera approaches from), and the walking controls
    /// are switched off in <see cref="PlayerAvatar.SetControlEnabled"/> so nothing
    /// drags the lens back to the boom.
    ///
    /// Proximity is measured from the operator to the tower foot in the horizontal
    /// plane. The site's own "Go to" already stands them inside that radius, so
    /// the prompt is waiting after the teleport rather than after a long walk; the
    /// spawn point is further out, so the world does not open with a prompt.
    /// </summary>
    public sealed class TurbineInspection : MonoBehaviour
    {
        private const float PromptWidth = 476f;
        private const float PromptHeight = 70f;
        private const float PromptBottom = 118f;
        private const float ConservativeAspect = 4f / 3f;

        private static readonly Color PanelFill = new Color(0.04f, 0.05f, 0.07f, 0.94f);
        private static readonly Color Accent = new Color(1f, 0.78f, 0.30f);
        private static readonly Color Muted = new Color(0.68f, 0.72f, 0.78f);

        [Header("Proximity")]
        [Tooltip("Horizontal distance from the operator to a tower foot at which the prompt appears.")]
        [SerializeField, Min(1f)] private float _range = 120f;

        [Header("Camera")]
        [SerializeField, Min(0.1f)] private float _flySpeed = 4.5f;
        [SerializeField, Min(0.1f)] private float _turnSpeed = 6f;

        [Tooltip("How much of the frame the whole machine fills when the view opens.")]
        [SerializeField, Range(0.3f, 1f)] private float _machineFill = 0.80f;
        [SerializeField, Min(1f)] private float _machineMinDistance = 50f;
        [SerializeField, Min(1f)] private float _machineMaxRadius = 70f;

        [Tooltip("How much of the frame a single component fills once it is focused.")]
        [SerializeField, Range(0.3f, 1f)] private float _componentFill = 0.62f;
        [SerializeField, Min(1f)] private float _componentMinDistance = 6f;
        [SerializeField, Min(1f)] private float _componentMaxRadius = 22f;

        private PlayerAvatar _avatar;
        private HudOverlay _hud;
        private IList<TurbineView> _turbines;
        private Action<string> _select;
        private TurbineView _nearby;
        private TurbineView _inspecting;
        private TurbineRig _rig;
        private ComponentFocusIsolation _isolation;
        private Camera _camera;
        private Vector3 _returnPosition;
        private bool _snap;

        private GUIStyle _promptTitle;
        private GUIStyle _promptSubtitle;
        private GUIStyle _key;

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

            // Remember the side the operator approached from; the camera pulls back
            // along it so the machine is seen from where they were standing.
            _camera = _avatar.Camera;
            _returnPosition = _camera != null ? _camera.transform.position : _avatar.EyePosition;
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

        private void LateUpdate()
        {
            if (!IsActive)
            {
                return;
            }

            DriveCamera();
        }

        /// <summary>
        /// Aim at the focused component, or at the whole machine when nothing is
        /// focused, and glide there. The target is recomputed every frame because
        /// the rotor turns: a camera framed once on the blade set drifts off it.
        /// </summary>
        private void DriveCamera()
        {
            if (_camera == null || !TryTarget(out Vector3 position, out Vector3 look))
            {
                return;
            }

            LastTargetPosition = position;
            LastLookPoint = look;

            Transform lens = _camera.transform;
            bool snap = _snap;
            _snap = false;

            Vector3 nextPosition = snap
                ? position
                : Vector3.Lerp(lens.position, position, 1f - Mathf.Exp(-_flySpeed * Time.deltaTime));

            Vector3 forward = look - nextPosition;
            if (forward.sqrMagnitude < 0.0001f)
            {
                return;
            }

            Quaternion wanted = Quaternion.LookRotation(forward.normalized, Vector3.up);
            Quaternion nextRotation = snap
                ? wanted
                : Quaternion.Slerp(lens.rotation, wanted, 1f - Mathf.Exp(-_turnSpeed * Time.deltaTime));

            _avatar.SetExternalCameraPose(nextPosition, nextRotation);
        }

        private bool TryTarget(out Vector3 position, out Vector3 look)
        {
            position = Vector3.zero;
            look = Vector3.zero;

            bool component = _hud != null && _hud.Focus.HasFocus &&
                             _rig.Avatar(_hud.Focus.ComponentId) != null;

            Transform root = component
                ? _rig.Avatar(_hud.Focus.ComponentId).transform
                : _rig.transform;

            if (!TryGetFramingBounds(root, component, out Bounds bounds))
            {
                return false;
            }

            float fov = _camera != null ? _camera.fieldOfView : 60f;
            float distance = component
                ? ComponentFraming.Distance(bounds, fov, _componentFill, _componentMinDistance,
                    _componentMaxRadius, ConservativeAspect)
                : ComponentFraming.Distance(bounds, fov, _machineFill, _machineMinDistance,
                    _machineMaxRadius, ConservativeAspect);

            Vector3 outward = _returnPosition - bounds.center;
            outward.y = 0f;

            if (outward.sqrMagnitude < 0.01f)
            {
                outward = _avatar != null ? _avatar.transform.forward : Vector3.forward;
                outward.y = 0f;
            }

            if (outward.sqrMagnitude < 0.01f)
            {
                outward = Vector3.forward;
            }

            outward.Normalize();
            position = bounds.center + outward * distance;

            // The machine is tall and the camera is already high, but a focused
            // part near the tower foot must not put the lens under the terrain.
            float floor = (_avatar != null ? _avatar.Feet.y : 0f) + 1.6f;
            position.y = Mathf.Max(position.y, floor);

            look = bounds.center;
            return true;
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
                bounds = RotorSweep(rotor);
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

            Bounds sweep = RotorSweep(rotor);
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

        /// <summary>
        /// World bounds of the volume the rotor sweeps. The radius is measured from
        /// each part's mesh to the hub rather than from its current world box, so
        /// turning the rotor cannot change the answer; the disc is perpendicular to
        /// the spin axis, so its world box is the disc's projection plus the parts'
        /// axial thickness.
        /// </summary>
        private static Bounds RotorSweep(Transform rotor)
        {
            Vector3 hub = rotor.position;
            Vector3 axis = rotor.forward.normalized;

            float radius = 0f;
            float halfWidth = 0f;

            foreach (Renderer renderer in rotor.GetComponentsInChildren<Renderer>())
            {
                if (renderer == null)
                {
                    continue;
                }

                Bounds local = renderer.localBounds;
                Vector3 extents = Vector3.Scale(local.extents, renderer.transform.lossyScale);
                Vector3 centre = renderer.transform.TransformPoint(local.center);

                // The part turns about the hub, so the distance from the hub to its
                // farthest point is the same at every rotor angle.
                radius = Mathf.Max(radius, (centre - hub).magnitude + extents.magnitude);

                Bounds world = renderer.bounds;
                halfWidth = Mathf.Max(halfWidth,
                    Mathf.Abs(Vector3.Dot(world.center - hub, axis)) +
                    Mathf.Abs(Vector3.Dot(world.extents, axis)));
            }

            Vector3 disc = new Vector3(
                radius * Mathf.Sqrt(Mathf.Max(0f, 1f - axis.x * axis.x)),
                radius * Mathf.Sqrt(Mathf.Max(0f, 1f - axis.y * axis.y)),
                radius * Mathf.Sqrt(Mathf.Max(0f, 1f - axis.z * axis.z)));

            disc += new Vector3(Mathf.Abs(axis.x), Mathf.Abs(axis.y), Mathf.Abs(axis.z)) * halfWidth;

            return new Bounds(hub, disc * 2f);
        }

        // -- prompt -----------------------------------------------------------

        private void OnGUI()
        {
            if (!PromptVisible)
            {
                return;
            }

            EnsureStyles();

            float width = Mathf.Min(PromptWidth, Screen.width - 32f);
            var plate = new Rect(
                (Screen.width - width) * 0.5f,
                Screen.height - PromptBottom - PromptHeight,
                width,
                PromptHeight);

            Color previous = GUI.color;
            GUI.color = PanelFill;
            GUI.DrawTexture(plate, Texture2D.whiteTexture);

            GUI.color = Accent;
            GUI.DrawTexture(new Rect(plate.x, plate.yMax - 3f, plate.width, 3f), Texture2D.whiteTexture);

            var key = new Rect(plate.x + 18f, plate.y + (PromptHeight - 38f) * 0.5f, 38f, 38f);
            GUI.color = Accent;
            GUI.DrawTexture(key, Texture2D.whiteTexture);
            GUI.color = new Color(0.05f, 0.06f, 0.08f);
            GUI.Label(key, "P", _key);
            GUI.color = previous;

            float textX = key.xMax + 16f;
            float textWidth = plate.xMax - textX - 16f;
            GUI.Label(new Rect(textX, plate.y + 9f, textWidth, 30f),
                "PRESS P FOR TURBINE VIEW", _promptTitle);
            GUI.Label(new Rect(textX, plate.y + 39f, textWidth, 22f),
                $"{_nearby.Id}  ·  components, health and live diagnostics", _promptSubtitle);
        }

        private void EnsureStyles()
        {
            if (_promptTitle != null)
            {
                return;
            }

            _promptTitle = Make(20, FontStyle.Bold, Color.white);
            _promptSubtitle = Make(15, FontStyle.Normal, Muted);
            _key = Make(22, FontStyle.Bold, Color.black);
            _key.alignment = TextAnchor.MiddleCenter;
        }

        private static GUIStyle Make(int size, FontStyle style, Color colour)
        {
            var made = new GUIStyle(GUI.skin.label) { fontSize = size, fontStyle = style };
            made.normal.textColor = colour;
            return made;
        }
    }
}
