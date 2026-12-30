using UnityEngine;
using Vrar.Avatar;
using Vrar.Turbine;

namespace Vrar.Presentation
{
    /// <summary>Frames and orbits the selected component in the legacy MVP scene.</summary>
    [DisallowMultipleComponent]
    public sealed class ComponentFocusFlight : MonoBehaviour
    {
        [SerializeField, Range(0.3f, 1f)] private float _fill = 0.76f;
        [SerializeField, Min(1f)] private float _minDistance = 4f;

        private TurbineRig _rig;
        private SimulatedHmdRig _viewer;
        private Camera _camera;
        private Light _closeupLight;
        private HudOverlay _hud;
        private ComponentFocus _focus;
        private bool _returning;
        private SimulatedHmdRig.CameraPose? _returnPose;
        private float _returnFov;

        public bool IsActive => _focus != null && _focus.HasFocus && _viewer != null;
        public SimulatedHmdRig Viewer => _viewer;
        public int LateUpdateTicks { get; private set; }
        public bool Returning => _returning;
        public Vector3 LastBoundsCenter { get; private set; }
        public float LastFramingDistance { get; private set; }
        public Vector3 LastTargetPosition { get; private set; }

        public void Bind(TurbineRig rig, HudOverlay hud)
        {
            if (_focus != null)
            {
                _focus.Changed -= OnFocusChanged;
            }

            _rig = rig;
            _hud = hud;
            _focus = hud?.Focus;
            _viewer = FindAnyObjectByType<SimulatedHmdRig>();
            _camera = Camera.main;
            if (_focus != null)
            {
                _focus.Changed += OnFocusChanged;
                OnFocusChanged();
            }
        }

        private void OnDestroy()
        {
            if (_focus != null)
            {
                _focus.Changed -= OnFocusChanged;
            }

            if (_returnPose.HasValue && _camera != null)
            {
                _camera.fieldOfView = _returnFov;
            }

            if (_viewer != null)
            {
                _viewer.EndInspectionPose();
            }
        }

        private void OnFocusChanged()
        {
            if (_focus == null || _viewer == null || _camera == null)
            {
                return;
            }

            if (_focus.HasFocus)
            {
                if (_returnPose == null)
                {
                    _returnPose = _viewer.CapturePose();
                    _returnFov = _camera.fieldOfView;
                }

                _returning = false;
                return;
            }

            _viewer.EndInspectionPose();
            if (_closeupLight != null)
            {
                _closeupLight.enabled = false;
            }

            if (_returnPose.HasValue)
            {
                _camera.fieldOfView = _returnFov;
                _viewer.AutoFlyTo(_returnPose.Value.Position, _returnPose.Value.LookAt);
                _returning = true;
            }
            else
            {
                _viewer.EndAutoFly();
            }
        }

        private void LateUpdate()
        {
            if (_returning)
            {
                TickReturn();
                return;
            }

            if (!IsActive || _rig == null || _camera == null)
            {
                return;
            }

            ComponentAvatar part = _rig.Avatar(_focus.ComponentId);
            if (part == null)
            {
                return;
            }

            Bounds bounds;
            bool blades = part.ComponentId == "blade_set" && _rig.Rotor != null;
            if (blades)
            {
                bounds = ComponentFraming.RotorSweep(_rig.Rotor);
            }
            else if (!ComponentFraming.TryGetBounds(part.transform, out bounds))
            {
                return;
            }

            Vector3 front = ComponentFraming.FrontAxis(_rig);
            Vector3 outward = _hud.InspectionDirection(front);
            float minimum = Mathf.Max(_minDistance,
                ComponentFraming.FrontClearance(_rig.Rotor, bounds.center, front));
            float fov = blades ? _returnFov
                : ComponentFraming.CloseupFov(bounds, front, _camera, minimum, _fill, _returnFov);
            ComponentFraming.LightCloseup(transform, ref _closeupLight, !blades, bounds.center, outward);
            float distance = ComponentFraming.ViewDistance(bounds, outward, _camera, fov, _fill, minimum);
            LastBoundsCenter = bounds.center;
            LastFramingDistance = distance;
            LastTargetPosition = ComponentFraming.OrbitPosition(bounds.center, outward, distance,
                _rig.transform.position.y);

            _camera.fieldOfView = fov;
            _viewer.SetInspectionPose(LastTargetPosition, (bounds.center - LastTargetPosition).normalized);
            LateUpdateTicks++;
        }

        private void TickReturn()
        {
            if (_viewer == null || !_viewer.IsAutoFlying ||
                Vector3.Distance(_viewer.transform.position, _returnPose.Value.Position) < 0.5f)
            {
                _viewer?.EndAutoFly();
                _returnPose = null;
                _returning = false;
            }
        }
    }
}
