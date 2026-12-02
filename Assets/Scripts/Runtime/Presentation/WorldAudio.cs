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
    /// Like <see cref="Vrar.Avatar.ProceduralAudio"/>, every clip is synthesised in
    /// code. The pilot ships no paid or licensed audio, and generating the clips
    /// keeps the build free of imported assets while still letting the turbine hum
    /// and the rotor whine be tuned per machine.
    ///
    /// Footsteps are driven by distance travelled rather than a timer, so cadence
    /// follows speed automatically: walking produces steps, sprinting produces
    /// faster ones, and standing still produces none. The turbine and animal
    /// sources are ordinary 3D sources, so proximity and direction come from the
    /// audio engine instead of hand-written volume curves.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class WorldAudio : MonoBehaviour
    {
        private const int SampleRate = 44100;

        [Header("Mix")]
        [SerializeField, Range(0f, 1f)] private float _masterVolume = 0.8f;
        [SerializeField, Range(0f, 1f)] private float _ambientVolume = 0.14f;

        [Header("Proximity")]
        [SerializeField, Min(10f)] private float _turbineRange = 850f;
        [SerializeField, Min(10f)] private float _animalRange = 240f;

        private PlayerAvatar _avatar;
        private AudioClip[] _footstepClips;
        private AudioClip _jumpClip;
        private AudioClip _landClip;
        private AudioClip _droneClip;
        private AudioClip _turbineClip;
        private AudioClip[] _animalClips;
        private AudioClip _windClip;

        private AudioSource _footstepSource;
        private AudioSource _droneSource;
        private AudioSource _windSource;
        private AudioSource[] _animalSources;
        private readonly List<AudioSource> _turbineSources = new List<AudioSource>();

        private Vector3 _lastFeet;
        private float _stepDistance;
        private float _animalTimer;
        private int _nextAnimalSource;
        private bool _wasGrounded = true;
        private bool _bound;

        public AudioClip FootstepClip => _footstepClips != null && _footstepClips.Length > 0 ? _footstepClips[0] : null;
        public AudioClip JumpClip => _jumpClip;
        public AudioClip LandClip => _landClip;
        public AudioClip DroneClip => _droneClip;
        public AudioClip TurbineClip => _turbineClip;
        public AudioClip AnimalClip => _animalClips != null && _animalClips.Length > 0 ? _animalClips[0] : null;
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
            _droneClip = BuildDroneClip();
            _turbineClip = BuildTurbineClip();
            _animalClips = new[]
            {
                BuildAnimalClip(138f, 2.1f, 1.35f, 0.16f),
                BuildAnimalClip(196f, 5.6f, 0.95f, 0.10f)
            };
            _windClip = BuildWindClip();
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
            _droneSource.spatialBlend = 0.5f;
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
                source.minDistance = 10f;
                source.maxDistance = _animalRange;
                source.dopplerLevel = 0f;
                source.volume = _masterVolume;
                _animalSources[i] = source;
            }
        }

        private void BuildTurbineSource(TurbineView view)
        {
            var go = new GameObject("TurbineHum_" + view.Id);
            go.transform.SetParent(transform, false);
            go.transform.position = view.WorldPosition + Vector3.up * 4f;

            AudioSource source = go.AddComponent<AudioSource>();
            source.clip = _turbineClip;
            source.loop = true;
            source.playOnAwake = false;
            source.spatialBlend = 1f;
            source.rolloffMode = AudioRolloffMode.Linear;
            source.minDistance = 24f;
            source.maxDistance = _turbineRange;
            source.volume = _masterVolume * 0.95f;
            source.dopplerLevel = 0f;

            // A field of machines never runs in lockstep. Detuning each source also
            // stops the identical loops from summing into one phasey drone when the
            // operator stands between two turbines.
            int hash = view.Id != null ? view.Id.GetHashCode() : 0;
            float offset = Mathf.Abs(hash % 1000) / 1000f;
            source.pitch = Mathf.Lerp(0.88f, 1.12f, offset);
            source.time = offset * _turbineClip.length;
            source.Play();
            _turbineSources.Add(source);
        }

        private void Update()
        {
            if (_avatar == null)
            {
                return;
            }

            UpdateFootsteps();
            UpdateDrone();
            UpdateAnimals();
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

        private void UpdateDrone()
        {
            if (_avatar.IsDrone)
            {
                if (!_droneSource.isPlaying)
                {
                    _droneSource.Play();
                }

                _droneSource.volume = Mathf.Lerp(_droneSource.volume, _masterVolume * 0.42f, 8f * Time.deltaTime);
                _droneSource.pitch = Mathf.Lerp(0.92f, 1.16f,
                    Mathf.InverseLerp(0f, 40f, _avatar.PlanarSpeed));
            }
            else if (_droneSource.isPlaying)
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

            _animalTimer = Random.Range(2.4f, 5.6f);

            Animal nearest = null;
            float best = _animalRange * _animalRange;
            Vector3 from = _avatar.Feet;
            IReadOnlyList<Animal> animals = Animal.Active;
            for (int i = 0; i < animals.Count; i++)
            {
                Animal animal = animals[i];
                if (animal == null)
                {
                    continue;
                }

                float dx = animal.transform.position.x - from.x;
                float dz = animal.transform.position.z - from.z;
                float distance = dx * dx + dz * dz;
                if (distance < best)
                {
                    best = distance;
                    nearest = animal;
                }
            }

            if (nearest == null || _animalSources == null)
            {
                return;
            }

            AudioSource source = _animalSources[_nextAnimalSource];
            _nextAnimalSource = (_nextAnimalSource + 1) % _animalSources.Length;
            source.transform.position = nearest.transform.position + Vector3.up * 2f;
            source.clip = _animalClips[Random.Range(0, _animalClips.Length)];
            source.pitch = Random.Range(0.82f, 1.18f);
            source.volume = _masterVolume * Random.Range(0.55f, 0.85f);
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
        /// Rotor whine: a low fundamental with its harmonics plus a thin hiss.
        /// Every partial completes a whole number of cycles in the clip, so the
        /// loop joins without a click.
        /// </summary>
        private static AudioClip BuildDroneClip()
        {
            const float duration = 2f;
            int samples = Mathf.CeilToInt(SampleRate * duration);
            float[] data = new float[samples];

            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / SampleRate;
                float rotor = Mathf.Sin(2f * Mathf.PI * 82f * t) * 0.5f
                              + Mathf.Sin(2f * Mathf.PI * 164f * t) * 0.24f
                              + Mathf.Sin(2f * Mathf.PI * 246f * t) * 0.12f;
                float wobble = 0.78f + 0.22f * Mathf.Sin(2f * Mathf.PI * 12f * t);
                float hiss = Mathf.Sin(2f * Mathf.PI * 1200f * t) * 0.05f
                             + Mathf.Sin(2f * Mathf.PI * 1490f * t) * 0.04f
                             + Mathf.Sin(2f * Mathf.PI * 1830f * t) * 0.03f;
                data[i] = (rotor * wobble + hiss) * 0.45f;
            }

            return MakeClip("DroneRotors", data);
        }

        /// <summary>
        /// A machine in operation: drivetrain hum at the blade-pass rate, with a
        /// slow whoosh as each blade passes the tower. Four seconds long and made
        /// only of whole-cycle partials, so it loops cleanly.
        /// </summary>
        private static AudioClip BuildTurbineClip()
        {
            const float duration = 4f;
            int samples = Mathf.CeilToInt(SampleRate * duration);
            float[] data = new float[samples];

            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / SampleRate;
                float hum = Mathf.Sin(2f * Mathf.PI * 42f * t) * 0.5f
                            + Mathf.Sin(2f * Mathf.PI * 84f * t) * 0.28f
                            + Mathf.Sin(2f * Mathf.PI * 126f * t) * 0.18f
                            + Mathf.Sin(2f * Mathf.PI * 210f * t) * 0.10f
                            + Mathf.Sin(2f * Mathf.PI * 336f * t) * 0.05f;
                float blade = 0.62f + 0.38f * Mathf.Sin(2f * Mathf.PI * 0.75f * t);
                float whoosh = Mathf.Sin(2f * Mathf.PI * 180f * t) * 0.09f
                               + Mathf.Sin(2f * Mathf.PI * 237f * t) * 0.07f
                               + Mathf.Sin(2f * Mathf.PI * 331f * t) * 0.05f
                               + Mathf.Sin(2f * Mathf.PI * 420f * t) * 0.03f;
                data[i] = (hum * blade + whoosh) * 0.5f;
            }

            return MakeClip("TurbineHum", data);
        }

        /// <summary>
        /// A call from the herd: a voiced tone with vibrato and a couple of
        /// harmonics, enveloped like a moo or a bleat depending on the pitch and
        /// vibrato rate passed in.
        /// </summary>
        private static AudioClip BuildAnimalClip(float baseHz, float vibratoHz, float duration, float vibratoDepth)
        {
            int samples = Mathf.CeilToInt(SampleRate * duration);
            float[] data = new float[samples];
            float phase = 0f;

            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / SampleRate;
                float frequency = baseHz * (1f + vibratoDepth * Mathf.Sin(2f * Mathf.PI * vibratoHz * t));
                phase += 2f * Mathf.PI * frequency / SampleRate;

                float attack = Mathf.Clamp01(t / 0.12f);
                float release = Mathf.Clamp01((duration - t) / (duration * 0.45f));
                float envelope = attack * release;

                float voice = Mathf.Sin(phase) * 0.6f
                              + Mathf.Sin(phase * 2f) * 0.22f
                              + Mathf.Sin(phase * 3f) * 0.09f;
                data[i] = voice * envelope * 0.5f;
            }

            return MakeClip("AnimalCall", data);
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
            DestroyClip(_droneClip);
            DestroyClip(_turbineClip);
            DestroyClip(_windClip);

            if (_footstepClips != null)
            {
                foreach (AudioClip clip in _footstepClips)
                {
                    DestroyClip(clip);
                }
            }

            if (_animalClips != null)
            {
                foreach (AudioClip clip in _animalClips)
                {
                    DestroyClip(clip);
                }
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
