using System.Collections.Generic;
using UnityEngine;
using Vrar.Environment;

namespace Vrar.Presentation
{
    /// <summary>
    /// The sound of standing in a wind farm: boots on turf, the jump and the
    /// landing, the drone's rotors, the hum of every machine in earshot and the
    /// calls of the herds.
    ///
    /// Turbine and livestock recordings play at their sources in the world.
    /// Boots and wind use lightweight procedural clips, and the drone's loop
    /// crossfades into the mix as the operator changes flight mode.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class WorldAudio : MonoBehaviour
    {
        private const int SampleRate = 44100;

        [Header("Mix")]
        [SerializeField, Range(0f, 1f)] private float _masterVolume = 0.8f;
        [SerializeField, Range(0f, 1f)] private float _ambientVolume = 0.085f;

        [Header("Proximity")]
        [SerializeField, Min(10f)] private float _turbineRange = 520f;
        [SerializeField, Min(10f)] private float _animalRange = 150f;

        private PlayerAvatar _avatar;
        private AudioClip[] _footstepClips;
        private AudioClip _jumpClip;
        private AudioClip _landClip;
        private AudioClip _droneClip;
        private AudioClip _turbineClip;
        private AudioClip[] _sheepClips;
        private AudioClip[] _cattleClips;
        private AudioClip _windClip;

        private AudioSource _footstepSource;
        private AudioSource _droneSource;
        private AudioSource _windSource;
        private AudioSource[] _animalSources;
        private sealed class TurbineEmitter
        {
            public TurbineView View;
            public AudioSource Source;
            public float PitchOffset;
        }

        private readonly List<TurbineEmitter> _turbineSources = new List<TurbineEmitter>();

        private Vector3 _lastFeet;
        private float _stepDistance;
        private float _animalTimer;
        private Animal _lastCaller;
        private bool _wasGrounded = true;
        private bool _bound;

        public AudioClip FootstepClip => _footstepClips != null && _footstepClips.Length > 0 ? _footstepClips[0] : null;
        public AudioClip JumpClip => _jumpClip;
        public AudioClip LandClip => _landClip;
        public AudioClip DroneClip => _droneClip;
        public AudioClip TurbineClip => _turbineClip;
        public AudioClip AnimalClip => _sheepClips?[0];
        public AudioClip WindClip => _windClip;
        public AudioSource DroneSource => _droneSource;
        public AudioSource WindSource => _windSource;
        public AudioSource AnimalSource => _animalSources != null && _animalSources.Length > 0 ? _animalSources[0] : null;
        public int TurbineSourceCount => _turbineSources.Count;

        private void Awake()
        {
            BuildClips();
            BuildAmbient();
        }

        /// <summary>
        /// Attach the world's moving and sounding parts. Called once the operator
        /// and the machines exist; the herds are read from <see cref="Animal.Active"/>,
        /// so they need no explicit hand-over.
        /// </summary>
        public void Bind(PlayerAvatar avatar, IReadOnlyList<TurbineView> turbines)
        {
            if (_bound)
            {
                return;
            }

            _bound = true;
            _avatar = avatar;
            if (_avatar != null)
            {
                BuildAvatarSources(_avatar.gameObject);
                _lastFeet = _avatar.Feet;
                _wasGrounded = _avatar.IsGrounded;
            }

            if (turbines == null)
            {
                return;
            }

            foreach (TurbineView view in turbines)
            {
                if (view != null)
                {
                    BuildTurbineSource(view);
                }
            }
        }

        private void BuildClips()
        {
            _footstepClips = new[]
            {
                BuildFootstepClip(0.22f, 74f, 0.30f),
                BuildFootstepClip(0.20f, 86f, 0.34f),
                BuildFootstepClip(0.24f, 66f, 0.27f)
            };
            _jumpClip = BuildJumpClip();
            _landClip = BuildLandClip();
            _droneClip = Resources.Load<AudioClip>("WorldSounds/DroneRotor");
            _turbineClip = Resources.Load<AudioClip>("WorldSounds/TurbineRotor");
            _sheepClips = LoadCalls("Sheep");
            _cattleClips = LoadCalls("Cattle");
            _windClip = BuildWindClip();
        }

        private static AudioClip[] LoadCalls(string species)
        {
            return new[]
            {
                Resources.Load<AudioClip>($"WorldSounds/{species}01"),
                Resources.Load<AudioClip>($"WorldSounds/{species}02")
            };
        }

        private void BuildAmbient()
        {
            _windSource = gameObject.AddComponent<AudioSource>();
            _windSource.clip = _windClip;
            _windSource.loop = true;
            _windSource.volume = _ambientVolume * _masterVolume;
            _windSource.spatialBlend = 0f;
            _windSource.playOnAwake = false;
            _windSource.Play();
        }

        private void BuildAvatarSources(GameObject host)
        {
            _footstepSource = host.AddComponent<AudioSource>();
            _footstepSource.loop = false;
            _footstepSource.playOnAwake = false;
            _footstepSource.spatialBlend = 0.4f;
            _footstepSource.rolloffMode = AudioRolloffMode.Linear;
            _footstepSource.minDistance = 1f;
            _footstepSource.maxDistance = 40f;

            _droneSource = host.AddComponent<AudioSource>();
            _droneSource.clip = _droneClip;
            _droneSource.loop = true;
            _droneSource.volume = 0f;
            _droneSource.spatialBlend = 0.28f;
            _droneSource.priority = 100;
            _droneSource.rolloffMode = AudioRolloffMode.Linear;
            _droneSource.minDistance = 2f;
            _droneSource.maxDistance = 60f;
            _droneSource.playOnAwake = false;
            _droneSource.dopplerLevel = 0f;

            _animalSources = new AudioSource[3];
            for (int i = 0; i < _animalSources.Length; i++)
            {
                var go = new GameObject("AnimalCall_" + i);
                go.transform.SetParent(transform, false);
                AudioSource source = go.AddComponent<AudioSource>();
                source.loop = false;
                source.playOnAwake = false;
                source.spatialBlend = 1f;
                source.rolloffMode = AudioRolloffMode.Linear;
                source.minDistance = 7f;
                source.priority = 145;
                source.maxDistance = _animalRange;
                source.dopplerLevel = 0f;
                source.volume = _masterVolume;
                _animalSources[i] = source;
            }
        }

        private void BuildTurbineSource(TurbineView view)
        {
            if (_turbineClip == null)
            {
                return;
            }

            var go = new GameObject("TurbineRotor_" + view.Id);
            go.transform.SetParent(transform, false);
            go.transform.position = view.Rig?.Rotor != null
                ? view.Rig.Rotor.position
                : view.WorldPosition + Vector3.up * Turbine.TurbineFactory.HubHeight;

            AudioSource source = go.AddComponent<AudioSource>();
            source.clip = _turbineClip;
            source.loop = true;
            source.playOnAwake = false;
            source.spatialBlend = 1f;
            source.rolloffMode = AudioRolloffMode.Linear;
            source.minDistance = 32f;
            source.maxDistance = _turbineRange;
            source.volume = 0f;
            source.dopplerLevel = 0f;
            source.priority = 155;
            source.Play();
            source.timeSamples = Random.Range(0, _turbineClip.samples);

            // A slight detune and a different loop phase keep neighbouring
            // machines from sounding like one large source.
            _turbineSources.Add(new TurbineEmitter
            {
                View = view,
                Source = source,
                PitchOffset = Random.Range(0.95f, 1.05f)
            });
        }

        private void Update()
        {
            float deltaTime = Time.deltaTime;
            UpdateTurbines(deltaTime);
            if (_avatar == null)
            {
                return;
            }

            Vector3 displacement = _avatar.Feet - _lastFeet;
            Vector3 planar = new Vector3(displacement.x, 0f, displacement.z);
            float speed = deltaTime > 0f && displacement.sqrMagnitude < 100f ? planar.magnitude / deltaTime : 0f;
            UpdateFootsteps();
            UpdateDrone(deltaTime, speed);
            UpdateAnimals();
        }

        private void UpdateTurbines(float deltaTime)
        {
            float blend = 1f - Mathf.Exp(-2.4f * deltaTime);
            foreach (TurbineEmitter turbine in _turbineSources)
            {
                if (turbine.View.Rig?.Rotor != null)
                {
                    turbine.Source.transform.position = turbine.View.Rig.Rotor.position;
                }

                float rpm = turbine.View.Rig?.LastFrame?.environment?.rotor_rpm ?? 12.6f;
                float rotation = Mathf.InverseLerp(0.25f, 14f, rpm);
                float pitch = turbine.PitchOffset * Mathf.Lerp(0.68f, 1.10f, rotation);
                turbine.Source.pitch = Mathf.Lerp(turbine.Source.pitch, pitch, blend);
                turbine.Source.volume = Mathf.Lerp(turbine.Source.volume, _masterVolume * 0.65f * rotation, blend);
            }
        }

        private void UpdateFootsteps()
        {
            bool grounded = !_avatar.IsDrone && _avatar.IsGrounded;
            Vector3 feet = _avatar.Feet;
            Vector3 delta = feet - _lastFeet;
            delta.y = 0f;
            float travelled = delta.magnitude;
            _lastFeet = feet;

            if (grounded != _wasGrounded)
            {
                if (grounded)
                {
                    PlayOneShot(_landClip, 0.55f, 0.95f);
                }
                else if (!_avatar.IsDrone && _avatar.VerticalVelocity > 0.5f)
                {
                    // Rising: a jump. Walking off a ledge falls instead and stays
                    // silent until the landing thud.
                    PlayOneShot(_jumpClip, 0.5f, 1f);
                }

                _wasGrounded = grounded;
            }

            if (!grounded)
            {
                _stepDistance = 0f;
                return;
            }

            // A teleport is not a stride. Anything past a few metres in one frame
            // is the camera being moved, so reset rather than firing a burst of
            // footsteps across the map.
            if (travelled > 5f)
            {
                _stepDistance = 0f;
                return;
            }

            float speed = _avatar.PlanarSpeed;
            if (speed < 0.35f)
            {
                _stepDistance = 0f;
                return;
            }

            _stepDistance += travelled;
            float stride = Mathf.Clamp(speed * 0.42f, 0.8f, 3.2f);
            if (_stepDistance < stride)
            {
                return;
            }

            _stepDistance = 0f;
            AudioClip clip = _footstepClips[Random.Range(0, _footstepClips.Length)];
            float volume = Mathf.Lerp(0.16f, 0.38f, Mathf.InverseLerp(0.35f, 8f, speed));
            _footstepSource.pitch = Random.Range(0.9f, 1.1f);
            _footstepSource.PlayOneShot(clip, volume * _masterVolume);
        }

        private void UpdateDrone(float deltaTime, float speed)
        {
            bool flying = _avatar.IsDrone && _droneClip != null;
            if (flying && !_droneSource.isPlaying)
            {
                _droneSource.Play();
            }

            float load = Mathf.InverseLerp(0f, 55f, speed);
            float volume = flying ? _masterVolume * Mathf.Lerp(0.23f, 0.34f, load) : 0f;
            float blend = 1f - Mathf.Exp(-9f * deltaTime);
            _droneSource.volume = Mathf.Lerp(_droneSource.volume, volume, blend);
            _droneSource.pitch = Mathf.Lerp(_droneSource.pitch, Mathf.Lerp(0.96f, 1.15f, load), blend);
            if (!flying && _droneSource.isPlaying && _droneSource.volume < 0.002f)
            {
                _droneSource.Stop();
            }
        }

        private void UpdateAnimals()
        {
            _animalTimer -= Time.deltaTime;
            if (_animalTimer > 0f)
            {
                return;
            }

            _animalTimer = Random.Range(4.5f, 10f);
            Animal caller = null;
            float sum = 0f;
            Vector3 listener = _avatar.Camera != null ? _avatar.Camera.transform.position : _avatar.Feet;
            foreach (Animal animal in Animal.Active)
            {
                if (animal == null || animal.Species == LivestockSpecies.Deer)
                {
                    continue;
                }

                float proximity = 1f - Mathf.Clamp01(Vector3.Distance(listener, animal.transform.position) / _animalRange);
                float weight = proximity * proximity * (animal == _lastCaller ? 0.15f : 1f);
                sum += weight;
                if (weight > 0f && Random.value * sum < weight)
                {
                    caller = animal;
                }
            }

            if (caller == null)
            {
                return;
            }

            AudioSource source = System.Array.Find(_animalSources, emitter => !emitter.isPlaying);
            AudioClip[] clips = caller.Species == LivestockSpecies.Cattle ? _cattleClips : _sheepClips;
            AudioClip clip = clips[Random.Range(0, clips.Length)];
            if (source == null || clip == null)
            {
                return;
            }

            _lastCaller = caller;
            source.transform.position = caller.transform.TransformPoint(new Vector3(0f, 1.02f, 0.70f));
            source.clip = clip;
            source.pitch = Random.Range(0.94f, 1.06f);
            source.volume = _masterVolume * Random.Range(0.48f, 0.68f);
            source.Play();
        }

        private void PlayOneShot(AudioClip clip, float volume, float pitch)
        {
            if (_footstepSource == null || clip == null)
            {
                return;
            }

            _footstepSource.pitch = pitch;
            _footstepSource.PlayOneShot(clip, volume * _masterVolume);
        }

        // -- synthesis -------------------------------------------------------

        /// <summary>
        /// A boot: a low body thump plus a short burst of filtered noise for the
        /// turf. The noise decays faster than the thump, which is what makes it
        /// read as a footfall rather than a drum.
        /// </summary>
        private static AudioClip BuildFootstepClip(float duration, float thumpHz, float grit)
        {
            int samples = Mathf.CeilToInt(SampleRate * duration);
            float[] data = new float[samples];
            var random = new System.Random(Mathf.RoundToInt(thumpHz * 1000f));
            float smoothed = 0f;

            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / SampleRate;
                float attack = 1f - Mathf.Exp(-t * 900f);
                float body = Mathf.Sin(2f * Mathf.PI * thumpHz * t) * Mathf.Exp(-t * 26f);
                float noise = (float)(random.NextDouble() * 2.0 - 1.0);
                smoothed += (noise - smoothed) * 0.22f;
                float scuff = smoothed * Mathf.Exp(-t * 55f);
                data[i] = (body * 0.75f + scuff * grit * 2.2f) * attack * 0.8f;
            }

            return MakeClip("Footstep", data);
        }

        private static AudioClip BuildJumpClip()
        {
            const float duration = 0.5f;
            int samples = Mathf.CeilToInt(SampleRate * duration);
            float[] data = new float[samples];
            var random = new System.Random(1907);
            float phase = 0f;
            float smoothed = 0f;

            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / SampleRate;
                float frequency = Mathf.Lerp(90f, 210f, t / duration);
                phase += 2f * Mathf.PI * frequency / SampleRate;
                float envelope = Mathf.Exp(-t * 7f) * (1f - Mathf.Exp(-t * 120f));
                float noise = (float)(random.NextDouble() * 2.0 - 1.0);
                smoothed += (noise - smoothed) * 0.12f;
                data[i] = (Mathf.Sin(phase) * 0.5f + smoothed * 0.5f) * envelope * 0.55f;
            }

            return MakeClip("Jump", data);
        }

        private static AudioClip BuildLandClip()
        {
            const float duration = 0.42f;
            int samples = Mathf.CeilToInt(SampleRate * duration);
            float[] data = new float[samples];
            var random = new System.Random(4201);
            float smoothed = 0f;

            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / SampleRate;
                float envelope = Mathf.Exp(-t * 18f);
                float body = Mathf.Sin(2f * Mathf.PI * 52f * t) * 0.9f
                             + Mathf.Sin(2f * Mathf.PI * 104f * t) * 0.25f;
                float noise = (float)(random.NextDouble() * 2.0 - 1.0);
                smoothed += (noise - smoothed) * 0.18f;
                data[i] = (body + smoothed * 0.9f) * envelope * 0.7f;
            }

            return MakeClip("Land", data);
        }

        /// <summary>
        /// A bed of wind. Noise is generated twice as long as the clip and the tail
        /// is crossfaded into the head, so the loop has no seam.
        /// </summary>
        private static AudioClip BuildWindClip()
        {
            const float duration = 6f;
            int samples = Mathf.CeilToInt(SampleRate * duration);
            int fade = SampleRate / 2;
            var random = new System.Random(991);
            float[] raw = new float[samples + fade];
            float smoothed = 0f;

            for (int i = 0; i < raw.Length; i++)
            {
                float noise = (float)(random.NextDouble() * 2.0 - 1.0);
                smoothed += (noise - smoothed) * 0.035f;
                raw[i] = smoothed;
            }

            float[] data = new float[samples];
            for (int i = 0; i < samples; i++)
            {
                data[i] = raw[i];
            }

            for (int i = 0; i < fade; i++)
            {
                float blend = (float)i / fade;
                data[i] = raw[i] * blend + raw[samples + i] * (1f - blend);
            }

            // The lowpass leaves a quiet signal; normalise it so the bed is
            // audible at the mix level rather than vanishing under the hum.
            float peak = 0.0001f;
            for (int i = 0; i < samples; i++)
            {
                peak = Mathf.Max(peak, Mathf.Abs(data[i]));
            }

            float gain = 0.55f / peak;
            for (int i = 0; i < samples; i++)
            {
                data[i] *= gain;
            }

            return MakeClip("Wind", data);
        }

        private static AudioClip MakeClip(string name, float[] data)
        {
            AudioClip clip = AudioClip.Create(name, data.Length, 1, SampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        private void OnDestroy()
        {
            DestroyClip(_jumpClip);
            DestroyClip(_landClip);
            DestroyClip(_windClip);

            if (_footstepClips != null)
            {
                foreach (AudioClip clip in _footstepClips)
                {
                    DestroyClip(clip);
                }
            }

            if (_droneSource != null)
            {
                Destroy(_droneSource);
            }

            if (_footstepSource != null)
            {
                Destroy(_footstepSource);
            }
        }

        private static void DestroyClip(AudioClip clip)
        {
            if (clip != null)
            {
                Destroy(clip);
            }
        }
    }
}
