using System;
using System.Collections.Generic;
using UnityEngine;
using Vrar.Avatar;
using Vrar.Health;
using Vrar.Telemetry;

namespace Vrar.Turbine
{
    /// <summary>
    /// Owns the turbine avatars and applies a telemetry frame to them: rotor
    /// speed from the service's rotor azimuth, blade pitch and imbalance wobble,
    /// and each component's health and vibration amplitude.
    ///
    /// This is the whole point of the PoC in one method - <see cref="Apply"/> is
    /// the seam the PlayMode tests assert against.
    /// </summary>
    public sealed class TurbineRig : MonoBehaviour
    {
        private readonly List<ComponentAvatar> _avatars = new List<ComponentAvatar>();
        private readonly Dictionary<string, ComponentAvatar> _byId = new Dictionary<string, ComponentAvatar>();
        private readonly List<Transform> _blades = new List<Transform>();

        private Transform _rotor;
        private Transform _driveTrain;
        private Transform _nacelle;
        private Transform _bladeSet;
        private Quaternion[] _bladeRestRotations = Array.Empty<Quaternion>();
        private string _identityId;

        /// <summary>
        /// Rotor speed used before this machine has ever received a frame. The
        /// world only streams the selected machine and its neighbours, so a
        /// turbine on the far side of the site would otherwise stand with frozen
        /// blades until the operator walked into range.
        /// </summary>
        private const float IdleRpm = 12.6f;

        private const float RotorSnapThreshold = 45f;
        private const float RotorCorrectionHalfLife = 0.09f;

        private float _visualAzimuth;
        private float _visualYaw;
        private float _targetYaw;
        private bool _hasVisualYaw;
        private float _visualRpm = IdleRpm;
        private float _rotorCorrection;
        private bool _hasVisualAzimuth;

        public IReadOnlyList<ComponentAvatar> Avatars => _avatars;
        public int IndexOfComponent(string componentId)
        {
            return string.IsNullOrEmpty(componentId) ? -1 : _avatars.IndexOf(Avatar(componentId));
        }

        public Transform Rotor => _rotor;
        public TelemetryFrame LastFrame { get; private set; }

        /// <summary>
        /// Ease the rotor toward a telemetry frame instead of snapping to its
        /// azimuth. The live client turns this on: a 4 Hz frame arriving a few
        /// degrees off the dead-reckoned phase is invisible in the wide shot but
        /// reads as a stutter when the inspection camera is close to the blades.
        /// Tests and tooling leave it off and keep the exact one-frame contract.
        /// </summary>
        public bool SmoothRotor { get; set; }

        /// <summary>Degrees of phase the rig is still easing out after a frame.</summary>
        public float PendingRotorCorrection => _rotorCorrection;

        /// <summary>
        /// Identity of the machine this rig is displaying: the id it was built
        /// with, or for a lone rig, whatever the payload says.
        /// </summary>
        public string TurbineId =>
            string.IsNullOrEmpty(_identityId)
                ? (LastFrame?.TurbineIdOr("T1") ?? "T1")
                : _identityId;

        /// <summary>Machine time of the last frame, in asset-hours.</summary>
        public float AssetTimeH => LastFrame?.asset_time_h ?? 0f;

        /// <summary>
        /// Rebuild the lookup tables from the hierarchy.
        ///
        /// A rig built in the Editor has its caches populated by
        /// <see cref="Assign"/>, but those are plain C# collections and are not
        /// serialised: a rig loaded from a scene would come back empty and silently
        /// drop every frame. Resolving from the hierarchy makes scene-loaded and
        /// runtime-built rigs behave identically.
        /// </summary>
        private void Awake()
        {
            ResolveFromHierarchy();
        }

        /// <summary>
        /// Keep the blades turning between telemetry frames, and on machines that
        /// are not streaming at all.
        ///
        /// The service integrates the absolute rotor azimuth, so a frame snaps the
        /// rotor to the right phase. Between frames (and for the distant machines
        /// the world has put to sleep) this dead-reckons from the last known rpm.
        /// Without it a far turbine's blades stood still until the operator came
        /// within 150 m, then jumped into motion.
        /// </summary>
        private void Update()
        {
            if (_rotor == null)
            {
                return;
            }

            if (!_hasVisualAzimuth)
            {
                // A rig that has never seen a frame starts from whatever pose it
                // was built in, so the first spin does not snap the blades.
                _visualAzimuth = _rotor.localEulerAngles.z;
                _hasVisualAzimuth = true;
            }

            float deltaTime = Time.deltaTime;

            if (_visualRpm > 0.01f)
            {
                _visualAzimuth = Mathf.Repeat(_visualAzimuth + _visualRpm * 6f * deltaTime, 360f);
            }

            // The frame's phase is a snapshot: the rotor kept turning while the
            // request was in flight. Rather than snapping back to it, carry the
            // residual error and bleed it out over the next few frames.
            if (Mathf.Abs(_rotorCorrection) > 0.0005f)
            {
                float step = _rotorCorrection * (1f - Mathf.Exp(-deltaTime / RotorCorrectionHalfLife));
                _visualAzimuth = Mathf.Repeat(_visualAzimuth + step, 360f);
                _rotorCorrection -= step;
            }

            if (_hasVisualYaw && SmoothRotor)
            {
                _visualYaw = Mathf.LerpAngle(_visualYaw, _targetYaw, 1f - Mathf.Exp(-3.3f * deltaTime));
                ApplyHeadYaw();
            }

            _rotor.localRotation = Quaternion.Euler(0f, 0f, _visualAzimuth);
        }

        public void Assign(
            IReadOnlyList<ComponentAvatar> avatars, Transform rotor, Transform bladeSet, IReadOnlyList<Transform> blades)
        {
            _avatars.Clear();
            _byId.Clear();
            _blades.Clear();

            foreach (ComponentAvatar avatar in avatars)
            {
                _avatars.Add(avatar);
                _byId[avatar.ComponentId] = avatar;
            }

            _rotor = rotor;
            _bladeSet = bladeSet;
            _blades.Clear();
            for (int i = 0; i < blades.Count; i++)
            {
                _blades.Add(blades[i]);
            }

            CacheBladeRestRotations();
        }

        public void ResolveFromHierarchy()
        {
            _avatars.Clear();
            _byId.Clear();
            _blades.Clear();

            foreach (ComponentAvatar avatar in GetComponentsInChildren<ComponentAvatar>(true))
            {
                _avatars.Add(avatar);
                _byId[avatar.ComponentId] = avatar;
            }

            _rotor = FindDeep("Rotor") ?? _rotor;
            _driveTrain = transform.Find("DriveTrain");
            _nacelle = transform.Find("Nacelle");
            _bladeSet = FindDeep("BladeSet") ?? _bladeSet;
            TurbineIdentity identity = GetComponentInParent<TurbineIdentity>() ?? GetComponent<TurbineIdentity>();
            if (identity != null && !string.IsNullOrEmpty(identity.TurbineId))
            {
                _identityId = identity.TurbineId;
            }

            if (_bladeSet != null)
            {
                foreach (Transform child in _bladeSet)
                {
                    _blades.Add(child);
                }
            }

            CacheBladeRestRotations();
        }

        private Transform FindDeep(string name)
        {
            foreach (Transform candidate in GetComponentsInChildren<Transform>(true))
            {
                if (candidate.name == name)
                {
                    return candidate;
                }
            }

            return null;
        }

        private void CacheBladeRestRotations()
        {
            _bladeRestRotations = new Quaternion[_blades.Count];
            for (int i = 0; i < _blades.Count; i++)
            {
                _bladeRestRotations[i] = _blades[i].localRotation;
            }
        }

        public ComponentAvatar Avatar(string componentId)
        {
            return _byId.TryGetValue(componentId, out ComponentAvatar avatar) ? avatar : null;
        }

        /// <summary>
        /// Does this frame belong on this machine?
        ///
        /// A fleet rig is built with an id, and a rig that would happily apply
        /// "T1's" health to the machine standing at T9's position is the one way a
        /// fleet gets everything wrong at once. A rig built without an identity
        /// accepts anything, which is what keeps the single-turbine PoC scene
        /// working unchanged.
        /// </summary>
        public bool Accepts(TelemetryFrame frame)
        {
            if (frame == null || string.IsNullOrEmpty(_identityId))
            {
                return true;
            }

            if (string.IsNullOrEmpty(frame.turbine_id))
            {
                return false;
            }

            return frame.turbine_id == _identityId;
        }

        /// <summary>Push one telemetry frame into the scene graph.</summary>
        public void Apply(TelemetryFrame frame)
        {
            if (frame == null || !Accepts(frame))
            {
                return;
            }

            if (_byId.Count == 0)
            {
                // Apply can run before Awake (edit-mode tests) or on a rig whose
                // caches were never populated.
                ResolveFromHierarchy();
            }

            LastFrame = frame;
            ApplyRotor(frame);
            ApplyBladeAttitude(frame);

            float nacelleVibration = frame.Signal("nacelle_vibration_mm_s");
            float gearboxVibration = frame.Signal("gearbox_vibration_mm_s");
            float windingTemp = frame.Signal("generator_winding_temp_c");
            float pitchError = frame.Signal("pitch_position_error_deg");

            foreach (ComponentPayload component in frame.components ?? Array.Empty<ComponentPayload>())
            {
                if (component == null || !_byId.TryGetValue(component.id, out ComponentAvatar avatar))
                {
                    continue;
                }

                avatar.Apply(component);
                avatar.SetVibration(VibrationFor(component.id, nacelleVibration, gearboxVibration, windingTemp, pitchError));
            }
        }

        private static float VibrationFor(
            string componentId, float nacelle, float gearbox, float windingTemp, float pitchError)
        {
            switch (componentId)
            {
                case "gearbox":
                    return gearbox;
                case "main_bearing":
                    return nacelle;
                case "blade_set":
                    return nacelle;
                case "generator":
                    // No accelerometer channel in this PoC: approximate tremor from
                    // winding temperature so the generator still visibly protests.
                    return Mathf.Max(0f, windingTemp - 85f) * 0.12f;
                case "pitch_system":
                    return pitchError * 0.35f;
                default:
                    return 0f;
            }
        }

        private void ApplyRotor(TelemetryFrame frame)
        {
            if (_rotor == null)
            {
                return;
            }

            // The service integrates rotor azimuth, so the visual phase lines up
            // with the once-per-rev vibration signature instead of drifting.
            float azimuth = Mathf.Repeat(frame.Signal("rotor_angle_deg"), 360f);
            if (frame.environment != null)
            {
                _targetYaw = frame.environment.yaw_deg;
                _visualRpm = Mathf.Max(0f, frame.environment.rotor_rpm);
                if (!_hasVisualYaw || !SmoothRotor)
                {
                    _visualYaw = _targetYaw;
                    ApplyHeadYaw();
                }

                _hasVisualYaw = true;
            }

            if (!SmoothRotor || !_hasVisualAzimuth)
            {
                _visualAzimuth = azimuth;
                _rotorCorrection = 0f;
            }
            else
            {
                float error = Mathf.DeltaAngle(_visualAzimuth, azimuth);
                if (Mathf.Abs(error) > RotorSnapThreshold)
                {
                    // The phase is genuinely elsewhere — the machine was asleep,
                    // or the service restarted. Sweeping half a revolution would
                    // look worse than a single cut.
                    _visualAzimuth = azimuth;
                    _rotorCorrection = 0f;
                }
                else
                {
                    _rotorCorrection = error;
                }
            }

            _hasVisualAzimuth = true;
            _rotor.localRotation = Quaternion.Euler(0f, 0f, _visualAzimuth);
        }

        private void ApplyHeadYaw()
        {
            // Yaw is a world heading of the complete nacelle. The shaft,
            // drivetrain and rotor face the same way, while the blades spin
            // about the shaft in the rotor's local space.
            Quaternion heading = Quaternion.Euler(0f, _visualYaw, 0f);
            if (_driveTrain != null)
            {
                _driveTrain.rotation = heading;
            }

            if (_nacelle != null)
            {
                _nacelle.rotation = heading;
            }
        }

        private void ApplyBladeAttitude(TelemetryFrame frame)
        {
            if (_bladeSet == null || _bladeRestRotations.Length == 0)
            {
                return;
            }

            float pitchAngle = frame.Signal("pitch_angle_deg");
            float imbalance = frame.Signal("rotor_imbalance_index");
            float azimuth = frame.Signal("rotor_angle_deg");

            for (int i = 0; i < _blades.Count; i++)
            {
                // Pitch about the blade's own axis.
                _blades[i].localRotation = _bladeRestRotations[i] * Quaternion.Euler(pitchAngle, 0f, 0f);
            }

            // Imbalance flattens the rotor plane once per revolution.
            float flapping = imbalance * 6f * Mathf.Sin(azimuth * Mathf.Deg2Rad);
            _bladeSet.localRotation = Quaternion.Euler(flapping, 0f, 0f);
        }

        /// <summary>Worst avatar health, for the HUD and the alarm light.</summary>
        public float WorstHealth()
        {
            float worst = 1f;
            foreach (ComponentAvatar avatar in _avatars)
            {
                worst = Mathf.Min(worst, avatar.Health);
            }

            return worst;
        }

        /// <summary>Colour the status lamp by the worst component.</summary>
        public Color WorstColor()
        {
            return HealthPalette.ColorFor(WorstHealth());
        }
    }
}