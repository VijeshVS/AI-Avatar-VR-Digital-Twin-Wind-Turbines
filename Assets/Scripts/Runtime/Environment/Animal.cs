using System.Collections.Generic;
using UnityEngine;

namespace Vrar.Environment
{
    /// <summary>
    /// A grazing quadruped with a lightweight body, an articulated head and a
    /// procedural gait driven by the animal's movement.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class Animal : MonoBehaviour
    {
        private enum State
        {
            Graze,
            Walk
        }

        /// <summary>
        /// Ground footprint of the built body in its own local units, before scale.
        ///
        /// Muzzle to tail is about 2.2 units and the legs swing out to roughly 0.33
        /// either side, so the length dominates. This is what the crowd solver treats
        /// as the animal's solid radius: two animals overlap exactly when the distance
        /// between their origins drops below the sum of theirs.
        /// </summary>
        public const float FootprintRadius = 1.2f;

        [SerializeField, Min(0.1f)] private float _walkSpeed = 1.4f;
        [SerializeField, Min(0f)] private float _homeRadius = 90f;
        [SerializeField, Min(0.05f)] private float _turnRate = 110f;
        [SerializeField] private Vector3 _home;
        [SerializeField, Min(0f)] private float _footprint = FootprintRadius;
        [SerializeField] private int _seed = 1;

        private static readonly List<Animal> Registry = new List<Animal>(64);

        /// <summary>Reused across animals so the prop query allocates nothing per frame.</summary>
        private static readonly List<int> PropHits = new List<int>(32);

        private Transform[] _legs = new Transform[4];
        private Transform _head;
        private Vector3 _bodyRest;
        private State _state;
        private Vector3 _target;
        private float _stateTimer;
        private float _legPhase;
        private float _grazeAmount;
        private System.Random _random;

        /// <summary>
        /// The ground this animal walks on. Set by <see cref="Livestock"/> at spawn:
        /// the PoC landscape and a site landscape are different terrains, and an
        /// animal regrounding against the wrong one would sink or float.
        /// </summary>
        public IGroundQuery Ground { get; set; } = MvpGround.Instance;

        /// <summary>Animals currently in the scene, for the crowd solver to resolve.</summary>
        public static IReadOnlyList<Animal> Active => Registry;

        /// <summary>
        /// Drop destroyed animals. OnDisable covers the ordinary teardown; this is
        /// the backstop for a scene teardown that skipped it, so the solver cannot
        /// dereference a dead entry and stop resolving the whole herd.
        /// </summary>
        public static void Prune()
        {
            for (int i = Registry.Count - 1; i >= 0; i--)
            {
                if (Registry[i] == null)
                {
                    Registry.RemoveAt(i);
                }
            }
        }

        /// <summary>World-space solid radius. Twice this is the gap to the next animal.</summary>
        public float Footprint => _footprint;
        public LivestockSpecies Species { get; internal set; }

        public static Animal Spawn(Transform parent, Vector3 position, float scale,
            Color bodyColour, float walkSpeed, int seed, Vector3 home, float homeRadius,
            IGroundQuery ground = null)
        {
            var holder = new GameObject("Animal");
            holder.transform.SetParent(parent, false);
            holder.transform.position = position;
            holder.transform.localScale = Vector3.one * scale;
            holder.transform.rotation = Quaternion.Euler(0f, (seed * 37f) % 360f, 0f);

            var animal = holder.AddComponent<Animal>();
            animal._walkSpeed = walkSpeed;
            animal._seed = seed;
            animal._home = home;
            animal._homeRadius = homeRadius;
            animal._footprint = FootprintRadius * scale;
            animal.Ground = ground ?? MvpGround.Instance;
            animal.BuildBody(bodyColour);

            // Solid to the operator: without this the player walks straight
            // through a cow. The capsule follows the body — long along the
            // animal's facing axis, tall enough to stop a walk-through at the
            // flank — and the kinematic body tells physics this collider moves
            // with the herd instead of rebuilding the static broadphase every
            // frame.
            var capsule = holder.AddComponent<CapsuleCollider>();
            capsule.direction = 2;
            capsule.radius = 0.45f;
            capsule.height = 1.6f;
            capsule.center = new Vector3(0f, 0.55f, 0f);

            var body = holder.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;

            animal.ResetWander(seed);
            return animal;
        }

        private void Awake()
        {
            _random = new System.Random(_seed == 0 ? 1 : _seed);
        }

        private void OnEnable() => Registry.Add(this);

        private void OnDisable() => Registry.Remove(this);

        private void Update()
        {
            float deltaTime = Time.deltaTime;

            // A grazing animal lowers its head; the blend is what stops the
            // switch between states from snapping.
            _grazeAmount = Mathf.MoveTowards(_grazeAmount, _state == State.Graze ? 1f : 0f, deltaTime * 1.6f);

            float speed = _state == State.Walk ? _walkSpeed : 0f;
            MoveTowardsTarget(deltaTime, speed);
            Animate(deltaTime, speed);
        }

        private void ResetWander(int seed)
        {
            var random = new System.Random(seed * 7919 + 13);
            _state = State.Graze;
            _stateTimer = 1.5f + (float)random.NextDouble() * 5f;
            _target = transform.position;
        }

        private void MoveTowardsTarget(float deltaTime, float speed)
        {
            if (_state == State.Walk)
            {
                Vector3 flat = target3D() - transform.position;
                flat.y = 0f;
                float distance = flat.magnitude;

                if (distance < 1.5f)
                {
                    _state = State.Graze;
                    _stateTimer = 2f + (float)_random.NextDouble() * 7f;
                    return;
                }

                Vector3 direction = flat / distance;
                Vector3 heading = transform.forward;
                heading.y = 0f;
                heading.Normalize();

                float turn = Vector3.SignedAngle(heading, direction, Vector3.up);
                transform.Rotate(0f, Mathf.Clamp(turn, -1f, 1f) * _turnRate * deltaTime, 0f);

                transform.position += transform.forward * speed * deltaTime;
                transform.position = new Vector3(
                    transform.position.x,
                    Ground.HeightAt(transform.position.x, transform.position.z),
                    transform.position.z);
                return;
            }

            _stateTimer -= deltaTime;
            if (_stateTimer > 0f)
            {
                return;
            }

            // Pick a new spot inside the herd's home range and walk to it. A
            // grazing herd drifts slowly around its range rather than pacing.
            float angle = (float)_random.NextDouble() * Mathf.PI * 2f;
            float radius = Mathf.Sqrt((float)_random.NextDouble()) * _homeRadius;
            _target = new Vector3(
                _home.x + Mathf.Cos(angle) * radius,
                0f,
                _home.z + Mathf.Sin(angle) * radius);
            _target.y = Ground.HeightAt(_target.x, _target.z);
            _state = State.Walk;
        }

        private Vector3 target3D() => new Vector3(_target.x, transform.position.y, _target.z);

        #region Crowd constraints

        /// <summary>
        /// Pull an animal back inside its herd's range. A herd that has drifted off
        /// its pasture would otherwise wander into the next one and the two would
        /// spend the rest of the session shoving. Run before separation, so
        /// separation always has the last word on overlap.
        /// </summary>
        public void ConstrainToRange()
        {
            float limit = _homeRadius + _footprint;
            var offset = transform.position - _home;
            offset.y = 0f;

            if (offset.sqrMagnitude <= limit * limit)
            {
                return;
            }

            offset.Normalize();
            transform.position = new Vector3(
                _home.x + offset.x * limit,
                transform.position.y,
                _home.z + offset.z * limit);
        }

        /// <summary>
        /// Conifers and boulders are solid, so an animal that walks into one is
        /// projected back out rather than standing inside its trunk.
        /// </summary>
        public void ResolveAgainstProps()
        {
            Vector3 position = transform.position;

            if (!ObstacleField.Query(position, _footprint, PropHits))
            {
                return;
            }

            for (int i = 0; i < PropHits.Count; i++)
            {
                position += ObstacleField.Separation(position, _footprint, PropHits[i]);
            }

            transform.position = position;
        }

        /// <summary>Re-sit on the terrain after being displaced.</summary>
        public void Reground()
        {
            transform.position = new Vector3(
                transform.position.x,
                Ground.HeightAt(transform.position.x, transform.position.z),
                transform.position.z);
        }

        /// <summary>
        /// One projection step between two overlapping animals. Split evenly so a
        /// pair does not creep in one direction, and applied as a position change
        /// rather than a velocity change so it cannot be outrun by the walk.
        /// </summary>
        public static void Separate(Animal a, Animal b)
        {
            float reach = a._footprint + b._footprint;
            Vector3 offset = a.transform.position - b.transform.position;
            offset.y = 0f;

            float distance = offset.magnitude;
            if (distance >= reach)
            {
                return;
            }

            if (distance < 1e-4f)
            {
                // Exactly coincident has no direction to push along. Derive one from
                // the seeds so the pair always splits the same way, rather than
                // jittering on floating point noise every frame.
                float angle = ((a._seed * 37f + b._seed * 71f) % 360f) * Mathf.Deg2Rad;
                offset = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * 1e-4f;
                distance = 1e-4f;
            }

            Vector3 push = offset / distance * ((reach - distance) * 0.5f);
            a.transform.position += push;
            b.transform.position -= push;
        }

        #endregion

        /// <summary>
        /// Diagonal gait — the front-left and rear-right legs swing together,
        /// which is what a quadruped actually does. Phase is driven by distance
        /// travelled rather than time, so the feet do not skate when the animal
        /// changes speed.
        /// </summary>
        private void Animate(float deltaTime, float speed)
        {
            _legPhase += deltaTime * speed * 2.6f;

            for (int i = 0; i < _legs.Length; i++)
            {
                if (_legs[i] == null)
                {
                    continue;
                }

                // Diagonal pairs share a phase; the pairs are half a cycle apart.
                float offset = i is 0 or 3 ? 0f : Mathf.PI;
                float swing = Mathf.Sin(_legPhase + offset) * 26f;
                _legs[i].localRotation = Quaternion.Euler(swing, 0f, 0f);
            }

            if (_bodyRest != Vector3.zero)
            {
                // Vertical bob at twice the stride, plus a graze dip.
                float bob = Mathf.Sin(_legPhase * 2f) * 0.035f * Mathf.Clamp01(speed);
                var body = transform.GetChild(0);
                if (body != null)
                {
                    body.localPosition = _bodyRest +
                                        new Vector3(0f, bob - _grazeAmount * 0.35f, 0f);
                }
            }

            if (_head != null)
            {
                float target = Mathf.Lerp(0f, 52f, _grazeAmount);
                _head.localRotation = Quaternion.Euler(
                    Mathf.LerpAngle(_head.localEulerAngles.x, target, deltaTime * 3f), 0f, 0f);
            }
        }

        /// <summary>Build the body's visual parts around the leg and neck pivots.</summary>
        private void BuildBody(Color bodyColour)
        {
            bool sheep = bodyColour.r > 0.67f;
            bool deer = !sheep && bodyColour.r - bodyColour.g > 0.115f;
            Material coat = LivestockMaterial(bodyColour);
            Material shadedCoat = LivestockMaterial(bodyColour * 0.82f);
            Material dark = LivestockMaterial(bodyColour * (sheep ? 0.30f : 0.53f));
            Material feature = LivestockMaterial(new Color(0.055f, 0.042f, 0.037f));
            Material muzzle = LivestockMaterial(sheep ? new Color(0.18f, 0.16f, 0.14f)
                : new Color(0.34f, 0.25f, 0.22f));

            var body = new GameObject("Body");
            body.transform.SetParent(transform, false);
            body.transform.localPosition = new Vector3(0f, 0.93f, 0f);
            _bodyRest = body.transform.localPosition;

            float girth = sheep ? 0.70f : deer ? 0.49f : 0.73f;
            float depth = sheep ? 1.24f : 1.44f;
            AddPart(body.transform, "Torso", Vector3.zero, new Vector3(girth, 0.65f, depth), coat);
            AddPart(body.transform, "Shoulders", new Vector3(0f, 0.025f, 0.40f),
                new Vector3(girth * 0.90f, 0.63f, 0.65f), coat);
            AddPart(body.transform, "Rump", new Vector3(0f, 0.02f, -0.43f),
                new Vector3(girth * 0.86f, 0.59f, 0.58f), shadedCoat);
            if (sheep)
            {
                for (int i = 0; i < 5; i++)
                {
                    float z = -0.46f + 0.23f * i;
                    AddPart(body.transform, "Fleece", new Vector3(0f, 0.12f + 0.02f * (i % 2), z),
                        new Vector3(0.69f - 0.04f * Mathf.Abs(i - 2), 0.53f, 0.46f), coat);
                }
            }

            var neck = new GameObject("Neck");
            neck.transform.SetParent(body.transform, false);
            neck.transform.localPosition = new Vector3(0f, 0.08f, 0.49f);
            float headHeight = sheep ? 0.32f : deer ? 0.54f : 0.25f;
            float headWidth = sheep ? 0.26f : deer ? 0.23f : 0.39f;
            AddPart(neck.transform, "Neck", new Vector3(0f, headHeight * 0.38f, 0.14f),
                new Vector3(headWidth * 1.15f, headHeight + 0.30f, 0.39f), coat);
            AddPart(neck.transform, "Head", new Vector3(0f, headHeight, 0.33f),
                new Vector3(headWidth, 0.29f, 0.53f), sheep ? dark : coat);
            AddPart(neck.transform, "Muzzle", new Vector3(0f, headHeight - 0.05f, 0.53f),
                new Vector3(headWidth * 0.88f, 0.18f, 0.20f), muzzle);

            for (int side = -1; side <= 1; side += 2)
            {
                AddPart(neck.transform, "Eye", new Vector3(side * headWidth * 0.45f, headHeight + 0.055f, 0.40f),
                    new Vector3(0.037f, 0.046f, 0.061f), feature);
                AddPart(neck.transform, "Ear", new Vector3(side * headWidth * 0.63f, headHeight + 0.12f, 0.20f),
                    deer ? new Vector3(0.10f, 0.25f, 0.08f) : new Vector3(0.23f, 0.095f, 0.12f), dark)
                    .localRotation = Quaternion.Euler(-15f, side * -18f, side * (deer ? -30f : 19f));
                if (!sheep && !deer)
                {
                    AddPart(neck.transform, "Horn", new Vector3(side * 0.19f, headHeight + 0.14f, 0.19f),
                        new Vector3(0.065f, 0.15f, 0.065f), LivestockMaterial(new Color(0.72f, 0.63f, 0.47f)))
                        .localRotation = Quaternion.Euler(0f, 0f, side * -35f);
                }
            }

            _head = neck.transform;

            for (int i = 0; i < 4; i++)
            {
                bool front = i < 2;
                float x = (i % 2 == 0 ? -1f : 1f) * girth * 0.32f;
                float z = front ? 0.43f : -0.48f;

                var leg = new GameObject($"Leg{i}");
                leg.transform.SetParent(body.transform, false);
                leg.transform.localPosition = new Vector3(x, -0.17f, z);
                AddPart(leg.transform, "Upper leg", new Vector3(0f, -0.17f, front ? 0f : -0.045f),
                    new Vector3(deer ? 0.12f : 0.21f, 0.44f, front ? 0.19f : 0.25f), shadedCoat);
                AddPart(leg.transform, "Shin", new Vector3(0f, -0.49f, 0f),
                    new Vector3(0.095f, 0.45f, 0.106f), dark);
                AddPart(leg.transform, "Hoof", new Vector3(0f, -0.706f, 0.025f),
                    new Vector3(0.127f, 0.108f, 0.17f), feature);
                _legs[i] = leg.transform;
            }

            AddPart(body.transform, "Tail", new Vector3(0f, sheep || deer ? 0.02f : -0.13f, -depth * 0.48f),
                new Vector3(0.084f, sheep || deer ? 0.19f : 0.49f, 0.11f), dark)
                .localRotation = Quaternion.Euler(sheep ? 37f : 13f, 0f, 0f);
        }

        private static readonly Dictionary<Color, Material> MaterialCache = new Dictionary<Color, Material>();

        /// <summary>Matte coat: a smooth dielectric at livestock scale reads as plastic.</summary>
        private static Material LivestockMaterial(Color colour)
        {
            if (MaterialCache.TryGetValue(colour, out Material cached) && cached != null)
            {
                return cached;
            }

            Shader shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var material = new Material(shader) { name = $"Coat_{ColorUtility.ToHtmlStringRGB(colour)}" };
            if (material.HasProperty("_BaseColor"))
            {
                material.SetColor("_BaseColor", colour);
            }

            if (material.HasProperty("_Smoothness"))
            {
                material.SetFloat("_Smoothness", 0.12f);
            }

            if (material.HasProperty("_Metallic"))
            {
                material.SetFloat("_Metallic", 0f);
            }

            MaterialCache[colour] = material;
            return material;
        }

        private static Transform AddPart(Transform parent, string name, Vector3 local, Vector3 size, Material material)
        {
            return Turbine.TurbineFactory.Primitive(parent, name, PrimitiveType.Sphere, material, local, size).transform;
        }
    }
}
