using System;
using UnityEngine;
using UnityEngine.InputSystem;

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
    /// Keys: WASD walk, Shift run, Space jump, right-drag the mouse to look,
    /// C first/third person, V drone mode.
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    public sealed class PlayerAvatar : MonoBehaviour
    {
        [Header("Walking")]
        [SerializeField, Min(0.1f)] private float _walkSpeed = 3.4f;
        [SerializeField, Min(0.1f)] private float _runMultiplier = 2.6f;
        [SerializeField, Min(0.1f)] private float _jumpHeight = 1.2f;
        [SerializeField, Min(1f)] private float _height = 1.8f;
        [SerializeField, Min(0.01f)] private float _lookSensitivity = 0.16f;

        [Header("Third-person camera")]
        [SerializeField, Min(0.5f)] private float _distance = 5.5f;
        [SerializeField, Min(0f)] private float _boomHeight = 1.7f;

        [Header("Drone mode")]
        [SerializeField, Min(0.1f)] private float _droneSpeed = 16f;
        [SerializeField, Min(0.1f)] private float _droneRunMultiplier = 3f;

        private static readonly Color BodyColor = new Color(0.86f, 0.56f, 0.28f);

        private CharacterController _controller;
        private Camera _camera;
        private Transform _boom;
        private float _yaw;
        private float _pitch;
        private Vector2 _lookDelta;
        private float _verticalVelocity;
        private bool _drone;
        private bool _firstPerson;

        /// <summary>Feet position, so placement can stand the avatar exactly.</summary>
        public Vector3 Feet => transform.position;

        public Vector3 EyePosition => transform.position + Vector3.up * (_height * 0.9f);
        public Camera Camera => _camera;
        public bool IsDrone => _drone;
        public bool IsFirstPerson => _firstPerson;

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
            _controller.radius = 0.34f;
            _controller.center = new Vector3(0f, _height / 2f, 0f);
            _controller.slopeLimit = 50f;
            _controller.stepOffset = 0.45f;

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

            if (torso != null)
            {
                torso.transform.SetParent(transform, false);
                torso.transform.localPosition = new Vector3(0f, 0.9f, 0f);
                torso.transform.localScale = new Vector3(0.55f, 0.9f, 0.55f);

                // The controller owns collision; a mesh collider would make the
                // physics engine solve the same body twice per step.
                RemoveCollider(torso);
                Tint(torso, BodyColor);
            }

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

        private void Update()
        {
            if (_controller == null)
            {
                return;
            }

            ReadToggles();

            Vector2 move = ReadMove();
            Vector2 look = ReadLook();
            _yaw += look.x;
            _pitch = Mathf.Clamp(_pitch - look.y, -84f, 84f);

            if (_drone)
            {
                Fly(move);
            }
            else
            {
                Walk(move);
            }

            PlaceCamera(immediate: false);
        }

        private void ReadToggles()
        {
            Keyboard keyboard = Keyboard.current;
            if (keyboard == null)
            {
                return;
            }

            if (Pressed(keyboard.cKey))
            {
                _firstPerson = !_firstPerson;
                PlaceCamera(immediate: true);
            }

            if (Pressed(keyboard.vKey))
            {
                _drone = !_drone;
                if (!_drone)
                {
                    // Landed again: drop the nose so the horizon is somewhere the
                    // operator can aim at rather than at their own feet.
                    _pitch = Mathf.Max(_pitch, -12f);
                }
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

        private Vector2 ReadLook()
        {
            Mouse mouse = Mouse.current;
            Vector2 delta = _lookDelta;
            if (mouse != null && mouse.rightButton.isPressed)
            {
                delta += mouse.delta.ReadValue() * 0.05f;
            }

            _lookDelta = Vector2.Lerp(_lookDelta, Vector2.zero, Time.deltaTime * 8f);
            return delta * _lookSensitivity;
        }

        private void Walk(Vector2 move)
        {
            Keyboard keyboard = Keyboard.current;
            bool grounded = _controller.isGrounded || IsNearGround();
            if (grounded && _verticalVelocity < 0f)
            {
                _verticalVelocity = -0.5f;
            }

            float speed = _walkSpeed *
                (keyboard != null && keyboard.leftShiftKey.isPressed ? _runMultiplier : 1f);
            Vector3 step = Quaternion.Euler(0f, _yaw, 0f) * new Vector3(move.x, 0f, move.y) * speed;

            if (grounded && keyboard != null && Pressed(keyboard.spaceKey))
            {
                _verticalVelocity = Mathf.Sqrt(2f * Physics.gravity.magnitude * _jumpHeight);
            }

            _verticalVelocity += Physics.gravity.y * Time.deltaTime;
            _controller.Move((step + Vector3.up * _verticalVelocity) * Time.deltaTime);
        }

        private void Fly(Vector2 move)
        {
            Keyboard keyboard = Keyboard.current;
            float vertical = 0f;
            float speed = _droneSpeed *
                (keyboard != null && keyboard.leftShiftKey.isPressed ? _droneRunMultiplier : 1f);

            if (keyboard != null)
            {
                if (keyboard.qKey.isPressed)
                {
                    vertical -= 1f;
                }

                if (keyboard.eKey.isPressed)
                {
                    vertical += 1f;
                }
            }

            Vector3 step = Quaternion.Euler(0f, _yaw, 0f) * new Vector3(move.x, vertical, move.y);
            if (step.sqrMagnitude > 0.0001f)
            {
                _controller.Move(step.normalized * speed * Time.deltaTime);
            }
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

            if (_firstPerson)
            {
                Vector3 head = EyePosition;
                _boom.position = head;
                _camera.transform.position = head;
                _camera.transform.rotation = Quaternion.LookRotation(aim, Vector3.up);
                return;
            }

            Vector3 pivot = transform.position + Vector3.up * _boomHeight;
            Vector3 wanted = pivot - aim * _distance;
            _boom.position = immediate
                ? wanted
                : Vector3.Lerp(_boom.position, wanted, 1f - Mathf.Exp(-18f * Time.deltaTime));

            _camera.transform.rotation = Quaternion.LookRotation(
                (pivot - _boom.position).normalized, Vector3.up);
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

            if (enabled)
            {
                _controller.enabled = true;
            }

            PlaceCamera(immediate: true);
        }

        /// <summary>Set the drone mode without a keypress, for tests and cinematics.</summary>
        public void SetDroneMode(bool drone)
        {
            _drone = drone;
        }

        public void SetFirstPerson(bool firstPerson)
        {
            _firstPerson = firstPerson;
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