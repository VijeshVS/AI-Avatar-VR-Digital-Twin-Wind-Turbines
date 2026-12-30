using System;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.InputSystem;
using UnityEngine.Playables;
using Vrar.Bootstrap;

namespace Vrar.Presentation
{
    /// <summary>
    /// The operator's body in the site: a walkable character with a camera that
    /// can follow it or sit on its head, and a free-fly "drone mode" for covering
    /// the distance between machines.
    ///
    /// Why not Starter Assets / Cinemachine: the pilot stays zero-paid-asset, and
    /// the rig has to exist in a PlayMode test with no imported input asset and no
    /// settings wiring. So the character controller and the boom camera are
    /// written out here, deliberately small, and the input still goes through the
    /// Input System devices — mapping WASD/QE onto the same actions an XR binding
    /// would overlay does not need a third-party package.
    ///
    /// Keys: mouse looks, WASD walks, Shift runs, Space jumps, C first/third
    /// person, V drone mode, Escape releases the mouse so the HUD can be
    /// clicked; a click back in the view takes it again.
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    public sealed class PlayerAvatar : MonoBehaviour
    {
        [Header("Walking")]
        [SerializeField, Min(0.1f)] private float _walkSpeed = 5f;
        [SerializeField, Min(0.1f)] private float _runMultiplier = 2.2f;
        [SerializeField, Min(0.1f)] private float _jumpHeight = 1.9f;
        [SerializeField, Min(1f)] private float _height = 3.4f;

        /// <summary>
        /// Gravity while falling, over normal gravity. Terminal velocity is not
        /// the issue: a real jump spends most of its air time coming down, and at
        /// 1 g the arc hangs long enough to read as floating.
        /// </summary>
        [SerializeField, Min(0.1f)] private float _fallMultiplier = 1.5f;

        /// <summary>Degrees of yaw per pixel of mouse movement.</summary>
        [SerializeField, Min(0.01f)] private float _lookSensitivity = 0.12f;

        /// <summary>
        /// How quickly the body reaches the speed WASD asks for. Instant changes
        /// read as a cursor being dragged rather than as someone walking; too slow
        /// and the controls feel like ice.
        /// </summary>
        [SerializeField, Min(0.1f)] private float _acceleration = 16f;

        [Header("Third-person camera")]
        [SerializeField, Min(0.5f)] private float _distance = 5.8f;
        [SerializeField, Min(0f)] private float _boomHeight = 2f;

        /// <summary>
        /// Sideways offset of the camera, over the shoulder. Without it the body
        /// stands exactly between the camera and whatever it is looking at.
        /// </summary>
        [SerializeField, Range(-1.5f, 1.5f)] private float _shoulderOffset = 0.9f;

        /// <summary>
        /// How far the boom sits above the shoulder pivot. The view pitch turns
        /// the camera, it does not swing the boom: looking up at a nacelle used to
        /// aim the boom into the hillside, which pulled the camera down to the
        /// operator's ankles and made the view pump in and out as they ran.
        /// </summary>
        [SerializeField, Min(0f)] private float _boomLift = 0.55f;

        /// <summary>Never let the boom come closer to the ground than this.</summary>
        [SerializeField, Min(0.1f)] private float _groundClearance = 0.7f;

        /// <summary>Shortest a blocked boom may get before it sits on the head.</summary>
        [SerializeField, Min(0.1f)] private float _minBoom = 1.5f;

        [Header("Drone mode")]
        [SerializeField, Min(0.1f)] private float _droneSpeed = 24f;

        /// <summary>
        /// Resources path of the flying body. V swaps the operator for it; if the
        /// asset is missing the free-fly camera still works, on the old body.
        /// </summary>
        [SerializeField] private string _droneResource = "Drone/Spaceship";

        /// <summary>Model yaw, for a hull not authored nose-along-+Z.</summary>
        [SerializeField] private float _droneYaw;

        /// <summary>How wide the machine is made, in metres, whatever the file's units.</summary>
        [SerializeField, Min(0.2f)] private float _droneSpan = 2.8f;

        /// <summary>
        /// Hull paint. The atlas is almost white, so multiplying the base colour
        /// leaves the panel lines readable while the machine reads as orange.
        /// </summary>
        [SerializeField] private Color _droneColor = new Color(1f, 0.45f, 0.05f);

        /// <summary>
        /// Height of the hull's centre above the point the controller flies. A
        /// drone hovers: at ankle height the grass swallowed the hull as it moved.
        /// </summary>
        [SerializeField, Min(0f)] private float _droneHover = 1.5f;

        /// <summary>Shift is a boost, not a ladder: the forward speed multiplier.</summary>
        [SerializeField, Min(1f)] private float _droneBoost = 2.5f;

        /// <summary>Lowest the hull may fly over the terrain it is crossing.</summary>
        [SerializeField, Min(0f)] private float _droneClearance = 0.8f;

        [SerializeField, Min(0.5f)] private float _droneDistance = 6.4f;

        /// <summary>
        /// How far the chase lens rides above the aim line. The boom follows the
        /// aim, so this is a lift in the operator's frame, not a horizon-level one:
        /// a fixed upward offset would sink the drone out of frame the moment they
        /// pitched the nose up at a nacelle.
        /// </summary>
        [SerializeField, Min(0f)] private float _droneRise = 1.3f;

        [Header("Body")]
        [Tooltip("Resources path of the rigged character. The clip folder is its " +
            "directory, so Idle/Walk/Run are found next to it.")]
        [SerializeField] private string _modelResource = "Character/Worker";

        /// <summary>
        /// Yaw applied to the imported model. glTF authors characters facing +Z,
        /// which is Unity's forward, so most need no turn at all; Mixamo exports
        /// still face -Z and need 180. Exposed because it is a per-model fact and
        /// the only way to tell is to look at the body from behind.
        /// </summary>
        [SerializeField] private float _modelYaw;

        private static readonly Color BodyColor = new Color(0.86f, 0.56f, 0.28f);

        private CharacterController _controller;
        private Camera _camera;
        private Transform _boom;
        private Renderer[] _bodyRenderers;
        private Animator _animator;
        private PlayableGraph _graph;
        private AnimationMixerPlayable _mixer;
        private AnimationClipPlayable _idlePlayable;
        private AnimationClipPlayable _walkPlayable;
        private AnimationClipPlayable _runPlayable;
        private bool _animated;
        private float _yaw;
        private float _pitch;
        private float _boomDistance = -1f;

        // Jump: the model ships Idle/Walk/Run only, so the airborne pose is applied
        // over the top of whatever the mixer is playing, on the bones themselves.
        private Transform _spine;
        private Transform _leftUpLeg;
        private Transform _rightUpLeg;
        private Transform _leftLeg;
        private Transform _rightLeg;
        private Transform _leftArm;
        private Transform _rightArm;
        private Transform _leftForeArm;
        private Transform _rightForeArm;

        // The bones the jump pose swings, and the pose the clips put on them.
        //
        // Unity does not rewrite an animation channel whose curve is constant,
        // and the worker's <c>Abdomen</c> is a two-key tilt in Idle, Walk and Run
        // alike. A rotation written over it therefore survived the next frame's
        // animation pass, and the frame after that added another: the torso wound
        // itself round during a jump and stayed folded after landing. Keeping the
        // base here lets the swing be re-applied from the same pose every frame
        // instead of from last frame's swing.
        private Transform[] _swingBones = Array.Empty<Transform>();
        private Quaternion[] _swingBase = Array.Empty<Quaternion>();

        private bool _grounded = true;
        private bool _wasAirborne;
        private float _airBlend;
        private float _landing;
        private Vector3 _horizontal;
        private Vector3 _flightVelocity;
        private float _planarSpeed;
        private float _walkWeight;
        private float _runWeight;
        private float _droneTilt;
        private float _droneBank;
        private float _verticalVelocity;
        private bool _drone;
        private GameObject _droneBody;
        private float _droneHalfHeight;
        private Collider _ground;
        private bool _firstPerson;
        private bool _cursorCaptured;

        /// <summary>
        /// False while another view owns the camera and the keys — the turbine
        /// inspection view. The body keeps standing and breathing; it just stops
        /// walking, looking and writing the camera transform.
        /// </summary>
        private bool _controlEnabled = true;

        /// <summary>Feet position, so placement can stand the avatar exactly.</summary>
        public Vector3 Feet => transform.position;

        public Vector3 EyePosition => transform.position + Vector3.up * (_height * 0.9f);
        public Camera Camera => _camera;
        public bool IsDrone => _drone;
        public bool IsFirstPerson => _firstPerson;
        public bool CursorCaptured => _cursorCaptured;

        /// <summary>True while the feet are on the ground, not while flying.</summary>
        public bool IsGrounded => _controller != null && (_grounded || _controller.isGrounded);

        /// <summary>Horizontal speed measured after the controller has moved, in metres per second.</summary>
        public float PlanarSpeed => _planarSpeed;

        /// <summary>
        /// Current vertical speed. Positive means rising, which is what tells a
        /// jump apart from walking off a ledge.
        /// </summary>
        public float VerticalVelocity => _verticalVelocity;

        /// <summary>True while the operator's own input drives body and camera.</summary>
        public bool ControlEnabled => _controlEnabled;

        /// <summary>True while the jump pose is driving the body.</summary>
        public bool IsAirborne => _airBlend > 0.5f;

        /// <summary>Stand a new avatar at <param name="feet"/>, aimed at <param name="lookAt"/>.</summary>
        public static PlayerAvatar Create(Vector3 feet, Vector3 lookAt, Transform parent = null)
        {
            var body = new GameObject("PlayerAvatar");
            if (parent != null)
            {
                body.transform.SetParent(parent, false);
            }

            body.transform.position = feet;
            Vector3 forward = lookAt - feet;
            forward.y = 0f;
            body.transform.forward = forward.sqrMagnitude > 0.0001f ? forward.normalized : Vector3.forward;

            return body.AddComponent<PlayerAvatar>();
        }

        private void Awake()
        {
            BuildBody();
        }

        private void BuildBody()
        {
            if (_controller == null)
            {
                _controller = GetComponent<CharacterController>();
            }

            _controller.height = _height;
            // The capsule is scaled with the body: a 2.6 m operator on a 1.8 m
            // capsule clips their shoulders into doorways and steps over ledges
            // that should stop them.
            _controller.radius = _height * 0.19f;
            _controller.center = new Vector3(0f, _height / 2f, 0f);
            _controller.slopeLimit = 50f;
            _controller.stepOffset = _height * 0.25f;

            if (!BuildCharacter())
            {
                BuildCapsule();
            }

            BuildDrone();

            if (_camera != null)
            {
                return;
            }

            var cameraObject = new GameObject("PlayerCamera") { tag = "MainCamera" };
            _camera = cameraObject.AddComponent<Camera>();
            _camera.fieldOfView = 62f;
            _camera.nearClipPlane = 0.08f;
            _camera.farClipPlane = 4000f;
            _camera.clearFlags = CameraClearFlags.Skybox;
            cameraObject.AddComponent<AudioListener>();

            _boom = new GameObject("CameraBoom").transform;
            _boom.SetParent(transform, false);
            cameraObject.transform.SetParent(_boom, false);

            _yaw = transform.eulerAngles.y;
            _pitch = 8f;
            PlaceCamera(immediate: true);
        }

        /// <summary>
        /// The operator's actual model: a rigged humanoid from Resources, scaled to
        /// the controller's height and animated with its Idle/Walk/Run clips. False
        /// when the model is missing, so the capsule below remains the fallback for
        /// a project without the character assets.
        /// </summary>
        private bool BuildCharacter()
        {
            GameObject prefab;
            try
            {
                prefab = Resources.Load<GameObject>(_modelResource);
            }
            catch (Exception)
            {
                prefab = null;
            }

            if (prefab == null)
            {
                return false;
            }

            GameObject model = Instantiate(prefab, transform);
            model.name = "Model";

            // The model is authored facing +Z, like Unity's own forward. A model
            // that still faces -Z (Mixamo) sets _modelYaw to 180.
            model.transform.localRotation = Quaternion.Euler(0f, _modelYaw, 0f);

            // A mesh collider on the body would make the physics engine solve the
            // same capsule twice per step; the controller stays the only collider.
            foreach (Collider collider in model.GetComponentsInChildren<Collider>(true))
            {
                if (Application.isPlaying)
                {
                    Destroy(collider);
                }
                else
                {
                    DestroyImmediate(collider);
                }
            }

            Renderer[] renderers = model.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0)
            {
                Destroy(model);
                return false;
            }

            // Scale by measured bounds rather than trusting the glTF's units, and
            // drop the model so its feet sit on the controller's floor.
            Bounds bounds = renderers[0].bounds;
            foreach (Renderer renderer in renderers)
            {
                bounds.Encapsulate(renderer.bounds);
            }

            float scale = _height / Mathf.Max(0.1f, bounds.size.y);
            model.transform.localScale = Vector3.one * scale;
            float feetBelow = bounds.min.y - transform.position.y;
            model.transform.localPosition = new Vector3(0f, -feetBelow * scale, 0f);

            _bodyRenderers = renderers;

            foreach (Renderer renderer in renderers)
            {
                if (renderer is SkinnedMeshRenderer skinned)
                {
                    // The imported bounds are the rest pose. A sprint pushes the
                    // limbs outside them, and a culled skinned mesh blinks out for a
                    // frame mid-stride — the operator looks like they are strobing.
                    skinned.updateWhenOffscreen = true;
                }
            }

            _animator = model.GetComponent<Animator>();
            if (_animator == null)
            {
                _animator = model.AddComponent<Animator>();
            }

            _animator.applyRootMotion = false;
            _animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

            BuildAnimation();
            CacheJumpBones(model.transform);
            ShowOperatorBody();
            return true;
        }

        /// <summary>
        /// The bones the airborne pose moves. Named, not indexed: an index would
        /// silently be a different bone the day the model is replaced.
        ///
        /// Two naming schemes are understood, because the two character sources
        /// disagree: Mixamo exports <c>mixamorig:LeftUpLeg</c> and friends, while
        /// the Quaternius worker uses Blender's <c>UpperLeg.L</c>. The name is
        /// matched from the end so the <c>mixamorig:</c> prefix does not matter.
        /// </summary>
        private void CacheJumpBones(Transform root)
        {
            foreach (Transform bone in root.GetComponentsInChildren<Transform>(true))
            {
                string name = bone.name;
                if (Matches(name, "Hips", "Root"))
                {
                    continue;
                }

                if (Matches(name, "Spine", "Abdomen"))
                {
                    _spine = bone;
                }
                else if (Matches(name, "LeftUpLeg", "UpperLeg.L"))
                {
                    _leftUpLeg = bone;
                }
                else if (Matches(name, "RightUpLeg", "UpperLeg.R"))
                {
                    _rightUpLeg = bone;
                }
                else if (Matches(name, "LeftLeg", "LowerLeg.L"))
                {
                    _leftLeg = bone;
                }
                else if (Matches(name, "RightLeg", "LowerLeg.R"))
                {
                    _rightLeg = bone;
                }
                else if (Matches(name, "LeftArm", "UpperArm.L"))
                {
                    _leftArm = bone;
                }
                else if (Matches(name, "RightArm", "UpperArm.R"))
                {
                    _rightArm = bone;
                }
                else if (Matches(name, "LeftForeArm", "LowerArm.L"))
                {
                    _leftForeArm = bone;
                }
                else if (Matches(name, "RightForeArm", "LowerArm.R"))
                {
                    _rightForeArm = bone;
                }
            }

            _swingBones = new[]
            {
                _spine,
                _leftUpLeg,
                _rightUpLeg,
                _leftLeg,
                _rightLeg,
                _leftArm,
                _rightArm,
                _leftForeArm,
                _rightForeArm,
            };
            _swingBase = new Quaternion[_swingBones.Length];
            CaptureSwingBase();
        }

        /// <summary>
        /// Record the pose the clips leave on the swung bones. Evaluating once
        /// first gives a channel the clips do write a chance to land before it is
        /// read; a channel they never write stays at the rest pose, which is still
        /// a stable base to swing from.
        /// </summary>
        private void CaptureSwingBase()
        {
            if (!_graph.IsValid() || _swingBones.Length == 0)
            {
                return;
            }

            _graph.Evaluate(0f);

            for (int i = 0; i < _swingBones.Length; i++)
            {
                if (_swingBones[i] != null)
                {
                    _swingBase[i] = _swingBones[i].localRotation;
                }
            }
        }

        /// <summary>Does this bone name end with any of the given conventions?</summary>
        private static bool Matches(string name, params string[] endings)
        {
            foreach (string ending in endings)
            {
                if (name.EndsWith(ending, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Idle/Walk/Run on one mixer, blended by walking speed. Playables rather
        /// than an AnimatorController: the controller asset would have to be built
        /// in the editor and imported, and the world has to run in a headless test
        /// with nothing but a Resources folder.
        /// </summary>
        private void BuildAnimation()
        {
            string folder = _modelResource.Contains("/")
                ? _modelResource.Substring(0, _modelResource.LastIndexOf('/'))
                : string.Empty;
            AnimationClip[] clips = string.IsNullOrEmpty(folder)
                ? Array.Empty<AnimationClip>()
                : Resources.LoadAll<AnimationClip>(folder);

            AnimationClip idle = FindClip(clips, "idle");
            AnimationClip walk = FindClip(clips, "walk");
            AnimationClip run = FindClip(clips, "run");
            if (idle == null || walk == null || run == null)
            {
                return;
            }

            // Imported clips stop on their last frame unless told otherwise, and the
            // three of them are blended, not restarted per gait.
            idle.wrapMode = WrapMode.Loop;
            walk.wrapMode = WrapMode.Loop;
            run.wrapMode = WrapMode.Loop;

            _graph = PlayableGraph.Create("PlayerAnimation");
            _graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);

            _idlePlayable = AnimationClipPlayable.Create(_graph, idle);
            _walkPlayable = AnimationClipPlayable.Create(_graph, walk);
            _runPlayable = AnimationClipPlayable.Create(_graph, run);

            _mixer = AnimationMixerPlayable.Create(_graph, 3, true);
            _graph.Connect(_idlePlayable, 0, _mixer, 0);
            _graph.Connect(_walkPlayable, 0, _mixer, 1);
            _graph.Connect(_runPlayable, 0, _mixer, 2);
            _mixer.SetInputWeight(0, 1f);

            AnimationPlayableOutput output = AnimationPlayableOutput.Create(_graph, "Animation", _animator);
            output.SetSourcePlayable(_mixer);

            _graph.Play();
            _animated = true;

            // A rebuild (OnEnable after OnDisable) starts from whatever pose the
            // bones were left in, so re-read the base rather than keeping the one
            // captured against the graph that was just torn down.
            CaptureSwingBase();
        }

        /// <summary>
        /// Find a clip by name. Exact matches win: a character pack ships a whole
        /// library (<c>Idle</c>, <c>Idle_Gun</c>, <c>Run_Back</c>, …) and picking the
        /// first substring hit would put a rifle in the operator's hands. The
        /// shortest name that contains the token is the fallback.
        /// </summary>
        private static AnimationClip FindClip(AnimationClip[] clips, string token)
        {
            AnimationClip best = null;

            foreach (AnimationClip clip in clips)
            {
                if (clip == null)
                {
                    continue;
                }

                if (string.Equals(clip.name, token, StringComparison.OrdinalIgnoreCase))
                {
                    return clip;
                }

                if (clip.name.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0 &&
                    (best == null || clip.name.Length < best.name.Length))
                {
                    best = clip;
                }
            }

            return best;
        }

        /// <summary>The capsule used when the character model is unavailable.</summary>
        private void BuildCapsule()
        {
            GameObject torso;
            try
            {
                torso = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                torso.name = "Body";
            }
            catch (UnityException)
            {
                // No primitive mesh in the player: the controller is the body.
                torso = null;
            }

            if (torso == null)
            {
                return;
            }

            torso.transform.SetParent(transform, false);
            torso.transform.localPosition = new Vector3(0f, 0.9f, 0f);
            torso.transform.localScale = new Vector3(0.55f, 0.9f, 0.55f);

            // The controller owns collision; a mesh collider would make the
            // physics engine solve the same body twice per step.
            RemoveCollider(torso);
            Tint(torso, BodyColor);

            _bodyRenderers = torso.GetComponentsInChildren<Renderer>(true);
            ShowOperatorBody();
        }

        /// <summary>
        /// Load the flying body and keep it switched off until V asks for it. The
        /// drone is its own model rather than the operator with a flag on: the two
        /// share no pose, no collider and no camera distance, and a body that is
        /// only half-swapped for a frame is exactly the sort of thing a mode switch
        /// must not do.
        /// </summary>
        private void BuildDrone()
        {
            GameObject prefab;
            try
            {
                prefab = Resources.Load<GameObject>(_droneResource);
            }
            catch (Exception)
            {
                prefab = null;
            }

            if (prefab == null)
            {
                return;
            }

            _droneBody = new GameObject("Drone");
            _droneBody.transform.SetParent(transform, false);
            _droneBody.transform.localPosition = Vector3.up * _droneHover;
            _droneBody.transform.localRotation = Quaternion.Euler(0f, _droneYaw, 0f);

            GameObject model = Instantiate(prefab, _droneBody.transform);
            model.name = "Model";

            Renderer[] renderers = model.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0)
            {
                Destroy(_droneBody);
                _droneBody = null;
                return;
            }

            TintDrone(model);

            // The file is a spaceship some eleven metres across, in metres. Measure
            // it rather than trusting the nameplate, and scale it to a machine the
            // chase camera is tuned for.
            Bounds bounds = renderers[0].bounds;
            foreach (Renderer renderer in renderers)
            {
                bounds.Encapsulate(renderer.bounds);
            }

            float span = Mathf.Max(bounds.size.x, bounds.size.z);
            float scale = _droneSpan / Mathf.Max(0.1f, span);
            model.transform.localScale = Vector3.one * scale;

            // Centre the hull on the flight point, so the chase lens looks over the
            // machine rather than past it.
            Vector3 centre = _droneBody.transform.InverseTransformPoint(bounds.center);
            model.transform.localPosition = -centre * scale;

            // Remember how deep the hull hangs below its centre: the ground clamp
            // needs the hull's underside, not the point the controller flies.
            _droneHalfHeight = bounds.extents.y * scale;

            foreach (Collider collider in model.GetComponentsInChildren<Collider>(true))
            {
                RemoveCollider(collider.gameObject);
            }

            _droneBody.SetActive(false);
        }

        /// <summary>True while the flying body is the one on screen.</summary>
        public bool DroneVisible => _droneBody != null && _droneBody.activeSelf;

        /// <summary>
        /// Show the body that matches the mode: the drone replaces the operator while
        /// flying, and the operator comes back when they land. Without the model the
        /// free-fly camera still works, on the operator's body.
        /// </summary>
        private void ApplyBodyMode()
        {
            if (_droneBody != null)
            {
                _droneBody.SetActive(_drone);
            }

            ShowOperatorBody();

            if (_camera != null)
            {
                PlaceCamera(immediate: true);
            }
        }

        /// <summary>
        /// The operator's own mesh, visible exactly when they are the body in use:
        /// hidden in first person, and hidden while flying. Deliberately the same
        /// rule everywhere, so C and V cannot leave both bodies or neither on screen.
        /// </summary>
        private void ShowOperatorBody()
        {
            ShowBody(!_firstPerson && (!_drone || _droneBody == null));
        }

        /// <summary>
        /// Animate the body from the speed the walk actually produced, so the feet
        /// follow what the controller is doing instead of what a key is doing.
        /// </summary>
        private void UpdateAnimation()
        {
            if (!_animated)
            {
                return;
            }

            float speed = _drone ? 0f : _planarSpeed;
            float runSpeed = _walkSpeed * _runMultiplier;

            float walkWeight;
            float runWeight;
            if (speed <= _walkSpeed)
            {
                walkWeight = Mathf.InverseLerp(0.15f, _walkSpeed, speed);
                runWeight = 0f;
            }
            else
            {
                runWeight = Mathf.InverseLerp(_walkSpeed, runSpeed, speed);
                walkWeight = 1f - runWeight;
            }

            // In the air the legs are posed by hand: a run cycle still pedalling
            // under a body that is arcing over a fence is exactly what makes a jump
            // read as levitation. Fade the locomotion out and hold the idle.
            if (_airBlend > 0.001f)
            {
                float fade = 1f - _airBlend;
                walkWeight *= fade;
                runWeight *= fade;
            }

            float blend = 1f - Mathf.Exp(-13f * Time.deltaTime);
            _walkWeight = Mathf.Lerp(_walkWeight, walkWeight, blend);
            _runWeight = Mathf.Lerp(_runWeight, runWeight, blend);
            _mixer.SetInputWeight(0, Mathf.Clamp01(1f - _walkWeight - _runWeight));
            _mixer.SetInputWeight(1, _walkWeight);
            _mixer.SetInputWeight(2, _runWeight);

            // Play the clips faster or slower than authored to keep the feet under
            // the body: the walk covers about 1.5 m/s, the run about 4.5 m/s.
            _walkPlayable.SetSpeed(Mathf.Clamp(speed / _walkSpeed, 0.45f, 1.36f));
            _runPlayable.SetSpeed(Mathf.Clamp(speed / runSpeed, 0.55f, 1.38f));
        }

        private void ShowBody(bool show)
        {
            if (_bodyRenderers == null)
            {
                return;
            }

            foreach (Renderer renderer in _bodyRenderers)
            {
                if (renderer != null)
                {
                    renderer.enabled = show;
                }
            }
        }

        private void Update()
        {
            if (_controller == null)
            {
                return;
            }

            // The backend dialog is typed into: WASD and Space are URL characters
            // while it is open, not walking and jumping.
            if (BackendDialog.IsOpen)
            {
                _horizontal = Vector3.zero;
                _flightVelocity = Vector3.zero;
                _planarSpeed = 0f;
                UpdateAnimation();
                return;
            }

            // The editor and the OS can drop a lock behind our back (focus loss, the
            // built-in Escape handling). Trust the real state over the flag, or the
            // view keeps turning while the pointer is free.
            if (_cursorCaptured && Cursor.lockState != CursorLockMode.Locked)
            {
                _cursorCaptured = false;
            }

            if (!_controlEnabled)
            {
                // Another view (the turbine inspection camera) owns the lens. Keep
                // the operator standing and idle, but read no input and write no
                // camera transform: PlaceCamera would drag the lens back to the
                // boom every frame the inspection view tried to fly.
                _horizontal = Vector3.zero;
                _planarSpeed = 0f;
                if (!_drone)
                {
                    Walk(Vector2.zero);
                }

                TrackJump(Time.deltaTime);
                UpdateAnimation();
                return;
            }

            ReadToggles();

            Vector2 move = ReadMove();
            Vector2 look = ReadLook();

            // The mouse only steers while it is captured: with the cursor free the
            // operator is aiming at a button in the HUD, not at the machine.
            if (_cursorCaptured)
            {
                _yaw += look.x;
                _pitch = Mathf.Clamp(_pitch - look.y, -84f, 84f);
            }

            float dt = Time.deltaTime;
            Vector3 previous = transform.position;
            if (_drone)
            {
                Fly(move, dt);
            }
            else
            {
                Walk(move);
            }

            Vector3 displacement = transform.position - previous;
            _planarSpeed = dt > 0f ? new Vector2(displacement.x, displacement.z).magnitude / dt : 0f;
            TrackJump(dt);
            UpdateAnimation();
            PlaceCamera(immediate: false);
        }

        /// <summary>
        /// Whether the operator is in the air, and how fresh the landing is. Both
        /// are eased so the pose fades in and out instead of popping between the
        /// walk cycle and the jump.
        /// </summary>
        private void TrackJump(float dt)
        {
            bool grounded = _drone || _grounded;
            if (grounded && _wasAirborne && _verticalVelocity < -1f)
            {
                _landing = 1f;
            }

            _wasAirborne = !grounded;
            _airBlend = Mathf.MoveTowards(_airBlend, grounded ? 0f : 1f, dt * 9f);
            _landing = Mathf.MoveTowards(_landing, 0f, dt * 4.5f);
        }

        /// <summary>
        /// The jump pose, applied after the animation graph has written the bones.
        /// The model has no jump clip: Idle/Walk/Run only. The legs tuck as the
        /// operator rises, reach down as they fall, and the body takes the landing
        /// in the knees — the three things that stop an arc from reading as flight.
        /// </summary>
        private void LateUpdate()
        {
            if (!_animated)
            {
                return;
            }

            // Put the swung bones back to the pose the clips left on them, then run
            // the graph. Channels the clips own are overwritten with this frame's
            // animation; a channel whose curve is constant is not, and keeps the
            // base restored here. Either way the swing below starts from a fresh
            // base rather than from last frame's swing, which is what stopped the
            // torso winding itself over after a landing.
            for (int i = 0; i < _swingBones.Length; i++)
            {
                if (_swingBones[i] != null)
                {
                    _swingBones[i].localRotation = _swingBase[i];
                }
            }

            _graph.Evaluate(Time.deltaTime);

            for (int i = 0; i < _swingBones.Length; i++)
            {
                if (_swingBones[i] != null)
                {
                    _swingBase[i] = _swingBones[i].localRotation;
                }
            }

            if (_airBlend < 0.001f && _landing < 0.001f)
            {
                return;
            }

            float rise = Mathf.Clamp01(_verticalVelocity / 5f);
            float fall = Mathf.Clamp01(-_verticalVelocity / 7f);

            // Knees up at the launch, legs reaching for the ground on the way down:
            // a jump spends its second half falling, and holding the tuck there is
            // what makes the descent look like hovering.
            float tuck = _airBlend * Mathf.Lerp(0.25f, 1f, rise) * (1f - 0.15f * fall);
            Swing(_leftUpLeg, -62f * tuck);
            Swing(_rightUpLeg, -54f * tuck);
            Swing(_leftLeg, 88f * tuck);
            Swing(_rightLeg, 76f * tuck);
            Swing(_leftArm, -62f * tuck);
            Swing(_rightArm, -50f * tuck);
            Swing(_leftForeArm, 44f * tuck);
            Swing(_rightForeArm, 36f * tuck);
            Swing(_spine, 10f * tuck);

            // Arms out from the body, so the silhouette reads as a jump from behind
            // as well as from the side.
            Spread(_leftArm, -16f * _airBlend);
            Spread(_rightArm, 16f * _airBlend);

            // Landing: the knees give and the torso folds forward, then it eases out.
            Swing(_leftUpLeg, -34f * _landing);
            Swing(_rightUpLeg, -34f * _landing);
            Swing(_leftLeg, 56f * _landing);
            Swing(_rightLeg, 56f * _landing);
            Swing(_spine, 16f * _landing);
        }

        /// <summary>
        /// Rotate a bone about the operator's own sideways axis. World axes rather
        /// than bone-local ones: the Mixamo rest orientations are arbitrary, so a
        /// local X bend is a different direction on every bone.
        /// </summary>
        private void Swing(Transform bone, float degrees)
        {
            if (bone != null && Mathf.Abs(degrees) > 0.01f)
            {
                bone.rotation = Quaternion.AngleAxis(degrees, transform.right) * bone.rotation;
            }
        }

        /// <summary>Rotate a bone about the way the operator faces: arms out sideways.</summary>
        private void Spread(Transform bone, float degrees)
        {
            if (bone != null && Mathf.Abs(degrees) > 0.01f)
            {
                bone.rotation = Quaternion.AngleAxis(degrees, transform.forward) * bone.rotation;
            }
        }

        /// <summary>
        /// The graph is destroyed in OnDisable, and Awake only ever runs once. A
        /// body that is switched off and on again — a scene reload that reuses the
        /// operator, a disabled rig brought back — would otherwise come back
        /// frozen in whatever pose it held when it went away, so rebuild it.
        /// </summary>
        private void OnEnable()
        {
            if (!_animated && _animator != null)
            {
                BuildAnimation();
            }
        }

        private void OnDisable()
        {
            // Never leave the OS cursor trapped inside a window: the world can be
            // unloaded while it is captured, and the menu behind it needs a pointer.
            if (_cursorCaptured)
            {
                SetCursorCaptured(false);
            }

            if (_graph.IsValid())
            {
                _graph.Destroy();
            }

            _animated = false;
        }

        /// <summary>
        /// Take or release the mouse. Captured is the playing state — look with the
        /// mouse, no button held — and released is the state where the HUD can be
        /// clicked. Escape releases; the world controller captures again on a click
        /// that is not over a panel.
        /// </summary>
        public void SetCursorCaptured(bool captured)
        {
            _cursorCaptured = captured;
            Cursor.lockState = captured ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = !captured;
        }

        /// <summary>
        /// Hand the body over to another view, or take it back. Disabling stops
        /// input and camera writes but leaves the operator standing where they are,
        /// so the inspection view can frame the machine from their side of it. The
        /// pointer is released so the component panel is clickable.
        /// </summary>
        public void SetControlEnabled(bool enabled)
        {
            _controlEnabled = enabled;

            if (!enabled)
            {
                _horizontal = Vector3.zero;
                _flightVelocity = Vector3.zero;
                _planarSpeed = 0f;
                _verticalVelocity = 0f;
                SetCursorCaptured(false);
                UpdateAnimation();
                return;
            }

            // The inspection camera has been flying anywhere on the machine, so the
            // boom has to put the lens back behind the operator immediately rather
            // than ease it home from the nacelle.
            PlaceCamera(immediate: true);
        }

        /// <summary>
        /// Place the lens for a view that is not the operator's own — the turbine
        /// inspection camera. It moves the boom rather than the camera: the camera
        /// is parented to the boom, and writing its world position would leave a
        /// local offset behind that PlaceCamera could never take back out.
        /// </summary>
        public void SetExternalCameraPose(Vector3 position, Quaternion rotation)
        {
            if (_camera == null || _boom == null)
            {
                return;
            }

            _boom.position = position;
            _camera.transform.rotation = rotation;
        }

        private void ReadToggles()
        {
            Keyboard keyboard = Keyboard.current;
            if (keyboard == null)
            {
                return;
            }

            if (keyboard.escapeKey.wasPressedThisFrame)
            {
                SetCursorCaptured(false);
            }

            if (Pressed(keyboard.cKey) && !_drone)
            {
                _firstPerson = !_firstPerson;

                // First person sits the camera inside the head, so the body would
                // be a wall of polygons around the lens. Third person shows it.
                // While flying there is no operator on screen to switch between,
                // so C belongs to the walking body only.
                ShowOperatorBody();
                PlaceCamera(immediate: true);
            }

            if (Pressed(keyboard.vKey))
            {
                if (_drone)
                {
                    // Landed again: drop the nose so the horizon is somewhere the
                    // operator can aim at rather than at their own feet.
                    _pitch = Mathf.Max(_pitch, -12f);
                }

                SetDroneMode(!_drone);
            }
        }

        private static bool Pressed(UnityEngine.InputSystem.Controls.KeyControl key)
        {
            return key != null && key.wasPressedThisFrame;
        }

        private Vector2 ReadMove()
        {
            Keyboard keyboard = Keyboard.current;
            Vector2 move = Vector2.zero;
            if (keyboard == null)
            {
                return move;
            }

            if (keyboard.wKey.isPressed)
            {
                move.y += 1f;
            }

            if (keyboard.sKey.isPressed)
            {
                move.y -= 1f;
            }

            if (keyboard.aKey.isPressed)
            {
                move.x -= 1f;
            }

            if (keyboard.dKey.isPressed)
            {
                move.x += 1f;
            }

            if (move.sqrMagnitude > 1f)
            {
                move.Normalize();
            }

            return move;
        }

        /// <summary>
        /// The mouse, in degrees. The same pixels-per-frame delta every first-person
        /// game uses; no button, no smoothing — an interpolated look lags the hand
        /// and is the first thing that makes a walk feel wrong.
        /// </summary>
        private Vector2 ReadLook()
        {
            Mouse mouse = Mouse.current;
            if (mouse == null)
            {
                return Vector2.zero;
            }

            return mouse.delta.ReadValue() * _lookSensitivity;
        }

        private void Walk(Vector2 move)
        {
            Keyboard keyboard = Keyboard.current;
            bool grounded = _controller.isGrounded || IsNearGround();
            _grounded = grounded;
            if (grounded && _verticalVelocity < 0f)
            {
                // A small downward bias keeps the controller glued to a slope
                // instead of stepping off every crest and free-falling.
                _verticalVelocity = -2f;
            }

            float speed = _walkSpeed *
                (keyboard != null && keyboard.leftShiftKey.isPressed ? _runMultiplier : 1f);
            Vector3 target = Quaternion.Euler(0f, _yaw, 0f) * new Vector3(move.x, 0f, move.y) * speed;
            float response = move.sqrMagnitude > 0.001f ? _acceleration * 0.62f : _acceleration * 0.90f;
            _horizontal = Vector3.Lerp(_horizontal, target, 1f - Mathf.Exp(-response * Time.deltaTime));

            if (_controlEnabled && grounded && keyboard != null && Pressed(keyboard.spaceKey))
            {
                Jump();
            }

            // Falling under its own gravity again, not held up by the jump: a jump
            // that spends as long coming down as going up hangs in the air.
            float gravity = Physics.gravity.y * (_verticalVelocity < 0f ? _fallMultiplier : 1f);
            _verticalVelocity += gravity * Time.deltaTime;
            _controller.Move((_horizontal + Vector3.up * _verticalVelocity) * Time.deltaTime);
        }

        /// <summary>Leave the ground, if standing on it. Space and tests share it.</summary>
        public void Jump()
        {
            if (_drone || _controller == null || !(_controller.isGrounded || IsNearGround()))
            {
                return;
            }

            _verticalVelocity = Mathf.Sqrt(2f * Physics.gravity.magnitude * _jumpHeight);
        }

        private void Fly(Vector2 move, float dt)
        {
            Keyboard keyboard = Keyboard.current;
            float lift = 0f;

            if (keyboard != null)
            {
                // Option climbs and Ctrl dives. Option is the Mac key next to the
                // space bar, where a hand already rests; Shift is the flight speed,
                // the same thing it means on foot, so the two modes agree.
                if (keyboard.leftAltKey.isPressed || keyboard.rightAltKey.isPressed)
                {
                    lift += 1f;
                }

                if (keyboard.leftCtrlKey.isPressed || keyboard.rightCtrlKey.isPressed)
                {
                    lift -= 1f;
                }

                // Q/E kept as aliases: the old free-fly camera used them, and a
                // keybind change should not break the muscle memory it left behind.
                if (keyboard.qKey.isPressed)
                {
                    lift -= 1f;
                }

                if (keyboard.eKey.isPressed)
                {
                    lift += 1f;
                }
            }

            bool boost = keyboard != null &&
                         (keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed);

            // Boost is for covering ground: it multiplies the horizontal leg only,
            // so Shift never turns a tap of Option into a rocket climb.
            Quaternion heading = Quaternion.Euler(0f, _yaw, 0f);
            float cruise = _droneSpeed * (boost ? _droneBoost : 1f);
            Vector3 planar = heading * Vector3.ClampMagnitude(new Vector3(move.x, 0f, move.y), 1f) * cruise;
            Vector3 target = planar + Vector3.up * (Mathf.Clamp(lift, -1f, 1f) * _droneSpeed);
            float response = target.sqrMagnitude > 0.0001f ? 4.5f : 6.8f;
            _flightVelocity = Vector3.Lerp(_flightVelocity, target, 1f - Mathf.Exp(-response * dt));

            if (_flightVelocity.sqrMagnitude > 0.0001f)
            {
                CollisionFlags collision = _controller.Move(_flightVelocity * dt);
                if ((collision & CollisionFlags.Sides) != 0)
                {
                    _flightVelocity.x = _controller.velocity.x;
                    _flightVelocity.z = _controller.velocity.z;
                }

                if ((collision & (CollisionFlags.Above | CollisionFlags.Below)) != 0)
                {
                    _flightVelocity.y = 0f;
                }
            }

            // A drone cruises over the ground rather than through it: holding one
            // altitude while the terrain rose drove the hull more than a metre under
            // the grass. Lift the flight point until the underside of the hull clears
            // the highest ground under its footprint. Only lift: ground falling away
            // leaves the drone at height.
            float ground = TerrainUnderHull();
            if (!float.IsNegativeInfinity(ground))
            {
                float hullBottom = transform.position.y + _droneHover - _droneHalfHeight;
                float liftToClear = ground + _droneClearance - hullBottom;
                if (liftToClear > 0f)
                {
                    _controller.Move(Vector3.up * liftToClear);
                }
            }

            if (_droneBody != null)
            {
                Vector3 localSpeed = Quaternion.Inverse(heading) * _flightVelocity / _droneSpeed;
                float blend = 1f - Mathf.Exp(-6f * dt);
                _droneTilt = Mathf.Lerp(_droneTilt, Mathf.Clamp(localSpeed.z, -1f, 1f) * 9f, blend);
                _droneBank = Mathf.Lerp(_droneBank, Mathf.Clamp(localSpeed.x, -1f, 1f) * -13f, blend);
                _droneBody.transform.localRotation = Quaternion.Euler(_droneTilt, _droneYaw, _droneBank);
                _droneBody.transform.localPosition = new Vector3(
                    0f, _droneHover + Mathf.Sin(Time.time * 2.4f) * 0.025f, 0f);
            }
        }

        /// <summary>
        /// The highest terrain under the hull's footprint, sampled from the site's
        /// own collider. A general physics ray is no good here: a drone passing a
        /// machine would find a blade or a nacelle and try to climb over it as
        /// though it were the hill.
        /// </summary>
        private float TerrainUnderHull()
        {
            if (_ground == null)
            {
                return float.NegativeInfinity;
            }

            float half = _droneSpan * 0.5f;
            float highest = float.NegativeInfinity;

            // The centre first, then the four corners: on a slope it is the uphill
            // corner the hull clips, not the point the controller is above.
            for (int i = -1; i < 4; i++)
            {
                Vector3 offset = i < 0
                    ? Vector3.zero
                    : new Vector3((i & 1) == 0 ? -half : half, 0f, i < 2 ? -half : half);
                Vector3 origin = transform.position + offset + Vector3.up * 200f;

                if (_ground.Raycast(new Ray(origin, Vector3.down), out RaycastHit hit, 1000f))
                {
                    highest = Mathf.Max(highest, hit.point.y);
                }
            }

            return highest;
        }

        /// <summary>
        /// CharacterController.isGrounded lies for a frame after leaving the
        /// ground, and walking downhill then restarts gravity mid-step. Probing the
        /// pad radius below the feet keeps the operator out of the sky.
        /// </summary>
        private bool IsNearGround()
        {
            return Physics.SphereCast(
                new Ray(transform.position + Vector3.up * 0.5f, Vector3.down),
                0.25f, 0.7f, ~0, QueryTriggerInteraction.Ignore);
        }

        /// <summary>
        /// First person sits the camera on the head; third person puts it on a boom
        /// behind the shoulder. Both share the yaw/pitch the mouse writes, so
        /// toggling never displaces what the operator is looking at.
        /// </summary>
        private void PlaceCamera(bool immediate)
        {
            if (_camera == null || _boom == null)
            {
                return;
            }

            transform.rotation = Quaternion.Euler(0f, _yaw, 0f);
            Vector3 aim = Quaternion.Euler(_pitch, _yaw, 0f) * Vector3.forward;

            if (_drone && _droneBody != null)
            {
                PlaceDroneCamera(aim, immediate);
                return;
            }

            if (_firstPerson)
            {
                Vector3 head = EyePosition;
                _boom.position = head;
                _camera.transform.position = head;
                _camera.transform.rotation = Quaternion.LookRotation(aim, Vector3.up);
                return;
            }

            Vector3 pivot = transform.position + Vector3.up * _boomHeight;

            // Yaw only: the boom is where the operator stands, and the pitch aims
            // the lens. Swinging the boom with the pitch pointed it into the ground
            // whenever they looked up at a nacelle, and the terrain cast then held
            // the camera at ankle height for as long as they were sprinting.
            Vector3 flat = Quaternion.Euler(0f, _yaw, 0f) * Vector3.forward;
            Vector3 wanted = pivot
                + Vector3.up * _boomLift
                + transform.right * _shoulderOffset
                - flat * _distance;

            // The ground and the machines are solid: a boom that ignores them spends
            // every uphill look inside the hill. Pull it in to the first thing it
            // would pass through, but never all the way onto the operator's head.
            Vector3 offset = wanted - pivot;
            float allowed = offset.magnitude;
            if (offset.sqrMagnitude > 0.0001f &&
                Physics.SphereCast(pivot, 0.3f, offset.normalized, out RaycastHit hit,
                    allowed, ~0, QueryTriggerInteraction.Ignore))
            {
                allowed = Mathf.Max(_minBoom, hit.distance - 0.05f);
            }

            // Ease the distance, not the position. A tuft of terrain clipping the
            // boom used to snap the camera several metres forward for one frame and
            // back the next, which reads as the operator stuttering or doubling.
            if (immediate || _boomDistance < 0f)
            {
                _boomDistance = allowed;
            }
            else
            {
                // Park it on the obstruction at once, but crawl back out: pulling
                // in late would put the lens inside the hill for a frame.
                _boomDistance = Mathf.Min(
                    Mathf.Lerp(_boomDistance, allowed, 1f - Mathf.Exp(-10f * Time.deltaTime)),
                    allowed);
            }
            Vector3 target = pivot + offset.normalized * _boomDistance;

            // The boom is level now, so the only way it meets the ground is the
            // ground rising behind the operator. Lift it over that rather than
            // letting the camera fly through the grass.
            if (Physics.Raycast(target + Vector3.up * 0.5f, Vector3.down, out RaycastHit ground,
                    _boomDistance + 4f, ~0, QueryTriggerInteraction.Ignore))
            {
                target.y = Mathf.Max(target.y, ground.point.y + _groundClearance);
            }

            _boom.position = immediate
                ? target
                : Vector3.Lerp(_boom.position, target, 1f - Mathf.Exp(-18f * Time.deltaTime));

            // The camera is parented to the boom; an external view can leave a local
            // offset behind, and this branch only moves the boom.
            _camera.transform.localPosition = Vector3.zero;

            // Look along the aim, not at the pivot: with the camera over the
            // shoulder, looking at the body would drag the view off the machine and
            // put the operator back in the middle of the screen.
            _camera.transform.rotation = Quaternion.LookRotation(aim, Vector3.up);
        }

        /// <summary>
        /// Chase the drone. The machine is watched rather than worn: the lens sits
        /// behind the hull, framing a point just above it, so the drone rides below
        /// the crosshair instead of filling the middle of the shot.
        ///
        /// The framing point is what the lens looks at, which is the same thing as
        /// looking along the aim whenever the boom is free — the aim passes straight
        /// through it. That identity is what keeps the drone in shot when the ground
        /// refuses to let the boom follow the aim any further up: the view stops
        /// climbing, the hull stays in frame, and the machine is still the thing on
        /// screen. A boom that pointed the lens along the aim regardless would bury
        /// the camera in the grass the moment the operator looked up at a nacelle.
        /// </summary>
        private void PlaceDroneCamera(Vector3 aim, bool immediate)
        {
            Vector3 pivot = transform.position + Vector3.up * _droneHover;
            Vector3 focus = pivot + Vector3.up * _droneRise;
            Vector3 back = -aim * _droneDistance;

            // Machines and the ground behind the hull pull the lens in, the same as
            // the walking boom: without it, a flight along a ridge spends the trip
            // looking at the inside of the hill. The avatar's own colliders are
            // ignored: the controller's capsule sits right under the framing point,
            // and letting the boom find it pins the lens to the drone's back.
            float allowed = _droneDistance;
            if (CastIgnoringSelf(focus, back.normalized, allowed, 0.25f, out RaycastHit boomHit))
            {
                allowed = Mathf.Max(_minBoom, boomHit.distance - 0.05f);
            }

            // Ease the distance, not the position, for the same reason the walking
            // boom does: grass tufts and ground undulations passing behind the hull
            // otherwise snap the lens in and out every few frames, which reads as
            // the whole chase view glitching as the drone moves forward. Pull in at
            // once (never spend a frame inside the hill), crawl back out.
            if (immediate || _boomDistance < 0f)
            {
                _boomDistance = allowed;
            }
            else
            {
                _boomDistance = Mathf.Min(
                    Mathf.Lerp(_boomDistance, allowed, 1f - Mathf.Exp(-10f * Time.deltaTime)),
                    allowed);
            }

            Vector3 target = focus + back.normalized * _boomDistance;

            // Aiming up at a nacelle from low down would otherwise put the lens under
            // the grass. Lift it over the ground under the hull; the look-at above
            // keeps the drone framed while the view stops climbing.
            if (CastIgnoringSelf(focus + Vector3.up * 0.5f, Vector3.down, 1000f, 0f,
                    out RaycastHit ground))
            {
                target.y = Mathf.Max(target.y, ground.point.y + _groundClearance);
            }

            _boom.position = immediate
                ? target
                : Vector3.Lerp(_boom.position, target, 1f - Mathf.Exp(-14f * Time.deltaTime));

            _camera.transform.localPosition = Vector3.zero;

            Vector3 sight = focus - _boom.position;
            _camera.transform.rotation = sight.sqrMagnitude > 0.0001f
                ? Quaternion.LookRotation(sight.normalized, Vector3.up)
                : Quaternion.LookRotation(aim, Vector3.up);
        }

        private bool CastIgnoringSelf(Vector3 origin, Vector3 direction, float distance,
            float radius, out RaycastHit nearest)
        {
            nearest = default;
            bool found = false;
            float nearestDistance = distance;

            RaycastHit[] hits = radius > 0f
                ? Physics.SphereCastAll(origin, radius, direction, distance, ~0,
                    QueryTriggerInteraction.Ignore)
                : Physics.RaycastAll(origin, direction, distance, ~0,
                    QueryTriggerInteraction.Ignore);

            foreach (RaycastHit candidate in hits)
            {
                Transform owner = candidate.collider != null ? candidate.collider.transform : null;
                if (owner == null || owner == transform || owner.IsChildOf(transform))
                {
                    // The avatar's own capsule sits exactly where the chase lens is
                    // looking; the camera must not mistake itself for the scenery.
                    continue;
                }

                if (!found || candidate.distance < nearestDistance)
                {
                    nearest = candidate;
                    nearestDistance = candidate.distance;
                    found = true;
                }
            }

            return found;
        }

        /// <summary>Move the operator to a point and aim them at it.</summary>
        public void TeleportTo(Vector3 feet, Vector3 lookAt)
        {
            if (_controller == null)
            {
                _controller = GetComponent<CharacterController>();
            }

            bool enabled = _controller != null && _controller.enabled;
            if (enabled)
            {
                _controller.enabled = false;
            }

            transform.position = feet;
            Vector3 direction = lookAt - feet;
            if (direction.sqrMagnitude > 0.0001f)
            {
                _yaw = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
                _pitch = Mathf.Clamp(Mathf.Asin(-direction.normalized.y) * Mathf.Rad2Deg, -84f, 84f);
            }

            _verticalVelocity = 0f;
            _horizontal = Vector3.zero;
            _flightVelocity = Vector3.zero;
            _planarSpeed = 0f;
            _walkWeight = 0f;
            _runWeight = 0f;
            _airBlend = 0f;
            _landing = 0f;
            _wasAirborne = false;

            if (enabled)
            {
                _controller.enabled = true;
            }

            PlaceCamera(immediate: true);
        }

        /// <summary>Set the drone mode without a keypress, for tests and cinematics.</summary>
        public void SetDroneMode(bool drone)
        {
            if (_drone != drone)
            {
                _horizontal = Vector3.zero;
                _flightVelocity = Vector3.zero;
                _planarSpeed = 0f;
                _verticalVelocity = 0f;
                _droneTilt = 0f;
                _droneBank = 0f;
                if (_droneBody != null)
                {
                    _droneBody.transform.localRotation = Quaternion.Euler(0f, _droneYaw, 0f);
                }
            }

            _drone = drone;
            ApplyBodyMode();
        }

        /// <summary>
        /// The terrain the operator stands on. The drone needs it to fly over the
        /// ground rather than through it; the collider is used directly so a turbine
        /// the drone is passing cannot be mistaken for the ground.
        /// </summary>
        public void SetGround(Collider ground)
        {
            _ground = ground;
        }

        public void SetFirstPerson(bool firstPerson)
        {
            _firstPerson = firstPerson;
            ShowOperatorBody();
            if (_camera != null)
            {
                PlaceCamera(immediate: true);
            }
        }

        private static void RemoveCollider(GameObject target)
        {
            Collider collider = target.GetComponent<Collider>();
            if (collider == null)
            {
                return;
            }

            if (Application.isPlaying)
            {
                Destroy(collider);
            }
            else
            {
                DestroyImmediate(collider);
            }
        }

        /// <summary>
        /// Paint the hull while leaving its texture and surface response alone.
        /// glTFast's URP shader calls the base colour <c>baseColorFactor</c>; the
        /// built-in one and URP's Lit use <c>_BaseColor</c>.
        /// </summary>
        private void TintDrone(GameObject target)
        {
            foreach (Renderer renderer in target.GetComponentsInChildren<Renderer>(true))
            {
                Material source = renderer.sharedMaterial;
                if (source == null)
                {
                    continue;
                }

                var material = new Material(source) { name = "DroneHull" };
                if (material.HasProperty("baseColorFactor"))
                {
                    material.SetColor("baseColorFactor", _droneColor);
                }
                else if (material.HasProperty("_BaseColor"))
                {
                    material.SetColor("_BaseColor", _droneColor);
                }
                else if (material.HasProperty("_Color"))
                {
                    material.SetColor("_Color", _droneColor);
                }

                renderer.sharedMaterial = material;
            }
        }

        private static void Tint(GameObject target, Color color)
        {
            foreach (Renderer renderer in target.GetComponentsInChildren<Renderer>(true))
            {
                Material source = renderer.sharedMaterial;
                if (source == null)
                {
                    continue;
                }

                var material = new Material(source) { name = "PlayerBody" };
                if (material.HasProperty("_BaseColor"))
                {
                    material.SetColor("_BaseColor", color);
                }

                if (material.HasProperty("_Smoothness"))
                {
                    material.SetFloat("_Smoothness", 0.05f);
                }

                renderer.sharedMaterial = material;
            }
        }
    }
}