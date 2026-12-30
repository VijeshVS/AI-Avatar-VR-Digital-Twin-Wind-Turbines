using System.Collections;
using System.Reflection;
using NUnit.Framework;
using UnityEngine.TestTools;
using UnityEngine;
using Vrar.Presentation;

namespace Vrar.Tests
{
    /// <summary>
    /// The operator's body: it stands on the world, its camera never goes missing,
    /// and the drone mode is a switch rather than a special case.
    ///
    /// Input is exercised through the avatar's setters, not the keyboard: these
    /// run headless, and an input-driven test would be testing the Input System
    /// rather than the character.
    /// </summary>
    public class PlayerAvatarTests
    {
        private GameObject _avatarObject;
        private GameObject _ground;

        private float _captureDeltaTime;

        [SetUp]
        public void SetUp()
        {
            // Batchmode frames advance the clock by fractions of a millisecond, so a
            // test that waits thirty frames watches six milliseconds of animation
            // and a perfectly working clip looks frozen. Pin the step instead.
            _captureDeltaTime = Time.captureDeltaTime;
            Time.captureDeltaTime = 1f / 60f;
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = _captureDeltaTime;

            if (_ground != null)
            {
                Object.DestroyImmediate(_ground);
                _ground = null;
            }

            if (_avatarObject != null)
            {
                Object.DestroyImmediate(_avatarObject);
                _avatarObject = null;
            }
        }

        private void BuildGround()
        {
            _ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            _ground.name = "TestGround";
            _ground.transform.position = new Vector3(0f, -0.02f, 0f);
            _ground.transform.localScale = new Vector3(20f, 1f, 20f);
        }

        private PlayerAvatar Create()
        {
            _avatarObject = new GameObject("Avatar");
            PlayerAvatar avatar = _avatarObject.AddComponent<PlayerAvatar>();
            avatar.transform.position = new Vector3(0f, 0f, 0f);
            return avatar;
        }

        /// <summary>
        /// Find a bone by its name ending. Both rig conventions have to be
        /// understood: Mixamo exports <c>LeftLeg</c>, the worker pack the Blender
        /// <c>LowerLeg.L</c>, and a test that only knows one of them would quietly
        /// stop testing the other model.
        /// </summary>
        private static Transform FindBone(PlayerAvatar avatar, params string[] endings)
        {
            foreach (Transform bone in avatar.GetComponentsInChildren<Transform>(true))
            {
                foreach (string ending in endings)
                {
                    if (bone.name.EndsWith(ending, System.StringComparison.Ordinal))
                    {
                        return bone;
                    }
                }
            }

            return null;
        }

        [UnityTest]
        public IEnumerator SpawnIsGroundedWithACameraAndNoMeshCollider()
        {
            PlayerAvatar avatar = Create();
            yield return null;

            Assert.That(avatar.Camera, Is.Not.Null, "the operator must be able to see the site");
            Assert.That(avatar.Camera.transform.position, Is.Not.EqualTo(Vector3.zero));

            // A mesh collider on the body would fight the character controller.
            foreach (Collider collider in avatar.GetComponentsInChildren<Collider>(true))
            {
                Assert.That(collider, Is.Not.TypeOf<MeshCollider>(),
                    "the avatar must not carry a mesh collider");
            }
        }

        [UnityTest]
        public IEnumerator TeleportMovesTheFeetAndAimsTheCamera()
        {
            PlayerAvatar avatar = Create();
            yield return null;

            avatar.TeleportTo(new Vector3(200f, 4f, 90f), new Vector3(210f, 4f, 100f));
            yield return null;

            Assert.That(Vector2.Distance(
                    new Vector2(avatar.Feet.x, avatar.Feet.z),
                    new Vector2(200f, 90f)),
                Is.LessThan(0.01f), "teleport must put the operator on the ground asked for");

            // The camera must then be aimed at the point it was given.
            Vector3 wanted = new Vector3(210f, 4f, 100f) - avatar.Camera.transform.position;
            Assert.That(Vector3.Dot(avatar.Camera.transform.forward.normalized, wanted.normalized),
                Is.GreaterThan(0.7f), "the camera must look where the teleport aims");
        }

        [UnityTest]
        public IEnumerator DroneModeSwapsTheOperatorForTheDrone()
        {
            PlayerAvatar avatar = Create();
            yield return null;

            SkinnedMeshRenderer skin = null;
            foreach (SkinnedMeshRenderer candidate in avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                skin = candidate;
                break;
            }

            Assert.That(skin, Is.Not.Null, "the operator body must be the rigged model");
            Assert.That(avatar.IsDrone, Is.False);
            Assert.That(avatar.DroneVisible, Is.False, "the drone must wait for V");
            Assert.That(skin.enabled, Is.True, "the operator stands in the site by default");

            avatar.SetDroneMode(true);
            yield return null;

            Assert.That(avatar.IsDrone, Is.True);
            Assert.That(avatar.DroneVisible, Is.True, "V must put the drone in the world");
            Assert.That(skin.enabled, Is.False, "the operator must leave the screen while flying");

            avatar.SetDroneMode(false);
            yield return null;

            Assert.That(avatar.IsDrone, Is.False);
            Assert.That(avatar.DroneVisible, Is.False, "V again must put the drone away");
            Assert.That(skin.enabled, Is.True, "V again must bring the operator back");
        }

        [Test]
        public void DroneAcceleratesAndBrakesProgressively()
        {
            PlayerAvatar avatar = Create();
            avatar.SetDroneMode(true);

            // Drive the same flight step as Update without relying on editor-window focus.
            MethodInfo method = typeof(PlayerAvatar).GetMethod("Fly", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null);
            var fly = (System.Action<Vector2, float>)method.CreateDelegate(typeof(System.Action<Vector2, float>), avatar);
            const float dt = 1f / 60f;
            float Advance(Vector2 input)
            {
                Vector3 previous = avatar.Feet;
                fly(input, dt);
                return Vector3.Distance(avatar.Feet, previous) / dt;
            }

            float first = Advance(Vector2.up);
            float cruise = first;
            for (int i = 0; i < 35; i++)
            {
                cruise = Advance(Vector2.up);
            }

            Assert.That(first, Is.InRange(0.1f, 10f));
            Assert.That(cruise, Is.GreaterThan(first + 6f));
            Assert.That(Advance(Vector2.zero), Is.InRange(cruise * 0.5f, cruise * 0.98f));

            float speed = cruise;
            for (int i = 0; i < 45; i++)
            {
                speed = Advance(Vector2.zero);
            }

            Assert.That(speed, Is.LessThan(0.5f));
        }

        [UnityTest]
        public IEnumerator DroneModeChasesTheHullFromBehind()
        {
            PlayerAvatar avatar = Create();
            yield return null;
            avatar.SetDroneMode(true);
            yield return null;

            Vector3 toCamera = avatar.Camera.transform.position - avatar.transform.position;
            toCamera.y = 0f;
            Vector3 forward = avatar.transform.forward;
            forward.y = 0f;

            // A drone you watch, not one you wear: the lens sits behind the hull and
            // above it, so the model is in the shot rather than around the camera.
            Assert.That(Vector3.Dot(toCamera.normalized, forward.normalized), Is.LessThan(0f),
                "the chase camera must sit behind the drone");
            Assert.That(toCamera.magnitude, Is.GreaterThan(1.5f), "the drone must have room in frame");
            Assert.That(avatar.Camera.transform.position.y, Is.GreaterThan(avatar.transform.position.y + 0.5f),
                "the chase camera must sit above the hull");
        }

        [UnityTest]
        public IEnumerator DroneStaysInFrameWhenTheOperatorLooksUp()
        {
            BuildGround();
            PlayerAvatar avatar = Create();
            yield return null;

            // The establishing aim: standing at the foot of a machine, looking up at
            // the nacelle. This is exactly where the chase camera must still show the
            // drone rather than leave it under the bottom edge of the frame.
            avatar.TeleportTo(Vector3.zero, new Vector3(0f, 12f, 12f));
            avatar.SetDroneMode(true);
            yield return null;

            Transform hull = avatar.transform.Find("Drone");
            Assert.That(hull, Is.Not.Null, "the drone must exist as its own body");
            Assert.That(hull.gameObject.activeInHierarchy, Is.True);

            Vector3 camera = avatar.Camera.transform.position;
            float angle = Vector3.Angle(avatar.Camera.transform.forward, hull.position - camera);

            Assert.That(angle, Is.LessThan(avatar.Camera.fieldOfView * 0.5f - 4f),
                "looking up at a nacelle must not push the drone out of the shot");
            Assert.That(camera.y, Is.GreaterThan(0f),
                "the chase camera must not dive under the ground to follow the aim");
        }

        [UnityTest]
        public IEnumerator DroneHullIsPaintedOrange()
        {
            PlayerAvatar avatar = Create();
            yield return null;
            avatar.SetDroneMode(true);
            yield return null;

            Transform hull = avatar.transform.Find("Drone");
            Assert.That(hull, Is.Not.Null, "the drone must exist as its own body");

            bool orange = false;
            foreach (Renderer renderer in hull.GetComponentsInChildren<Renderer>(true))
            {
                Material material = renderer.sharedMaterial;
                if (material == null)
                {
                    continue;
                }

                // glTFast's URP shader calls the base colour baseColorFactor.
                Color colour = material.HasProperty("baseColorFactor")
                    ? material.GetColor("baseColorFactor")
                    : material.HasProperty("_BaseColor")
                        ? material.GetColor("_BaseColor")
                        : material.color;

                if (colour.r > 0.6f && colour.g > 0.2f && colour.b < 0.2f)
                {
                    orange = true;
                }
            }

            Assert.That(orange, Is.True, "the hull must be painted orange");
        }

        [UnityTest]
        public IEnumerator SwitchingToFirstPersonPutsTheCameraOnTheHead()
        {
            PlayerAvatar avatar = Create();
            yield return null;

            Vector3 behind = avatar.Camera.transform.position;
            avatar.SetFirstPerson(true);
            yield return null;

            Assert.That(avatar.IsFirstPerson, Is.True);
            Assert.That(Vector3.Distance(avatar.Camera.transform.position, avatar.EyePosition),
                Is.LessThan(0.35f), "first person must sit the camera on the head");
            Assert.That(avatar.Camera.transform.position, Is.Not.EqualTo(behind));
        }

        [UnityTest]
        public IEnumerator TheThirdPersonCameraSitsBehindTheOperator()
        {
            PlayerAvatar avatar = Create();
            yield return null;

            yield return null;
            Vector3 toCamera = avatar.Camera.transform.position - avatar.EyePosition;
            toCamera.y = 0f;
            Vector3 forward = avatar.transform.forward;
            forward.y = 0f;

            // Behind: the boom points away from the view direction.
            Assert.That(Vector3.Dot(toCamera.normalized, forward.normalized), Is.LessThan(0f));
            Assert.That(toCamera.magnitude, Is.GreaterThan(2f));
        }

        [UnityTest]
        public IEnumerator TheBodyIsARiggedCharacterThatAnimates()
        {
            PlayerAvatar avatar = Create();
            yield return null;

            SkinnedMeshRenderer skin = null;
            foreach (SkinnedMeshRenderer candidate in avatar.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                if (skin == null || candidate.bones.Length > skin.bones.Length)
                {
                    skin = candidate;
                }
            }

            Assert.That(skin, Is.Not.Null, "the operator must use the rigged model, not the capsule");
            Assert.That(skin.bones.Length, Is.GreaterThan(10), "the model must arrive with its skeleton");

            // Idle is the starting clip, and it has to be running: a bound skeleton
            // that never moves means the clips did not bind or the graph is not
            // playing, which looks exactly like a static rest pose. One bone is not
            // evidence enough: the worker's torso is a constant tilt in all three
            // clips, and Unity does not write a constant channel every frame, so the
            // bone this used to pick sat still on a perfectly animated character.
            Transform[] bones = skin.bones;
            Quaternion[] before = new Quaternion[bones.Length];
            for (int i = 0; i < bones.Length; i++)
            {
                before[i] = bones[i].localRotation;
            }

            for (int i = 0; i < 30; i++)
            {
                yield return null;
            }

            float moved = 0f;
            for (int i = 0; i < bones.Length; i++)
            {
                moved = Mathf.Max(moved, Quaternion.Angle(before[i], bones[i].localRotation));
            }

            Assert.That(moved, Is.GreaterThan(0.5f), "the idle animation must move the skeleton");
        }

        [UnityTest]
        public IEnumerator JumpingLiftsTheBodyTucksTheLegsAndLands()
        {
            BuildGround();
            PlayerAvatar avatar = Create();
            yield return null;
            yield return null;

            Transform shin = FindBone(avatar, "LeftLeg", "LowerLeg.L");

            Assert.That(shin, Is.Not.Null, "the model must have legs to tuck");
            Quaternion standing = shin.rotation;
            float start = avatar.Feet.y;

            avatar.Jump();
            for (int i = 0; i < 12; i++)
            {
                yield return null;
            }

            Assert.That(avatar.Feet.y, Is.GreaterThan(start + 0.15f), "the jump must leave the ground");
            Assert.That(avatar.IsAirborne, Is.True, "the airborne pose must be driving the body");
            Assert.That(Quaternion.Angle(standing, shin.rotation), Is.GreaterThan(10f),
                "the legs must tuck rather than hang like a levitating idle");

            // The arc is the jump. It has to come back down and stop.
            for (int i = 0; i < 70; i++)
            {
                yield return null;
            }

            Assert.That(avatar.IsAirborne, Is.False, "the operator must land, not hover");
            Assert.That(Mathf.Abs(avatar.Feet.y - start), Is.LessThan(0.15f),
                "the operator must finish back at ground level");
        }

        [UnityTest]
        public IEnumerator JumpingLeansTheTorsoWithoutWindingItUp()
        {
            BuildGround();
            PlayerAvatar avatar = Create();
            yield return null;
            yield return null;

            Transform spine = FindBone(avatar, "Abdomen", "Spine");
            Assert.That(spine, Is.Not.Null, "the model must have a spine to fold");
            Quaternion standing = spine.localRotation;

            avatar.Jump();

            float worst = 0f;
            for (int i = 0; i < 90; i++)
            {
                yield return null;
                worst = Mathf.Max(worst, Quaternion.Angle(standing, spine.localRotation));
            }

            // The pose is a lean, not a twist: one swing of the spine on the way up,
            // and one at the landing. The worker's abdomen curve is constant, so an
            // animation channel nobody rewrites keeps whatever was last written to
            // it — a swing that is not undone before the next one lands compounds
            // every frame, which used to wind the torso through 117 degrees and
            // leave it there after the operator was back on the ground.
            Assert.That(worst, Is.LessThan(40f),
                "the spine must lean, not wind round while the operator is airborne");
            Assert.That(Quaternion.Angle(standing, spine.localRotation), Is.LessThan(5f),
                "the torso must be straight again once the operator has landed");
        }

        [UnityTest]
        public IEnumerator RepeatedRunningJumpsDoNotWearTheTorsoOver()
        {
            BuildGround();
            PlayerAvatar avatar = Create();
            yield return null;
            yield return null;

            Transform spine = FindBone(avatar, "Abdomen", "Spine");
            Assert.That(spine, Is.Not.Null, "the model must have a spine to fold");
            Quaternion standing = spine.localRotation;

            // The one-jump test above passed while the real bug was still there:
            // the drift only showed once the clip blend was moving. A player who
            // hops along while sprinting jumped every seventy frames, and each
            // landing left a little more fold behind until the torso was bent
            // double. Hold a run and jump repeatedly.
            FieldInfo horizontal = typeof(PlayerAvatar).GetField("_horizontal",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(horizontal, Is.Not.Null);

            float worst = 0f;
            for (int i = 0; i < 300; i++)
            {
                horizontal.SetValue(avatar, avatar.transform.forward * 11f);

                if (i % 70 == 5)
                {
                    avatar.Jump();
                }

                yield return null;
                worst = Mathf.Max(worst, Quaternion.Angle(standing, spine.localRotation));
            }

            // Let the last landing ease out before reading the resting pose.
            for (int i = 0; i < 60; i++)
            {
                yield return null;
            }

            Assert.That(worst, Is.LessThan(40f),
                "a single jump may lean the spine, but repeated jumps must not stack it up");
            Assert.That(Quaternion.Angle(standing, spine.localRotation), Is.LessThan(8f),
                "after the last landing the torso must return to its standing pose, not stay folded");
        }

        [UnityTest]
        public IEnumerator LookingUpAtTheMachineKeepsTheCameraAtShoulderHeight()
        {
            PlayerAvatar avatar = Create();
            yield return null;

            // Entering a site aims the operator at a nacelle tens of metres up. The
            // boom used to follow that pitch, swing down behind them and sit the
            // camera at ankle height, where the terrain cast then pumped it in and
            // out while they sprinted. The boom is yaw only now.
            avatar.TeleportTo(Vector3.zero, new Vector3(0f, 55f, 165f));
            yield return null;
            yield return null;

            Assert.That(avatar.Camera.transform.position.y - avatar.Feet.y, Is.GreaterThan(1.2f),
                "looking up must not drag the camera down to the operator's feet");

            Vector3 behind = avatar.Camera.transform.position - avatar.Feet;
            behind.y = 0f;
            Assert.That(behind.magnitude, Is.GreaterThan(2f),
                "the camera must stay behind the operator, on its boom");
        }

        [UnityTest]
        public IEnumerator FirstPersonHidesTheBody()
        {
            PlayerAvatar avatar = Create();
            yield return null;

            var skin = avatar.GetComponentInChildren<SkinnedMeshRenderer>();
            Assert.That(skin, Is.Not.Null);
            Assert.That(skin.enabled, Is.True, "third person shows the operator");

            avatar.SetFirstPerson(true);
            yield return null;

            Assert.That(skin.enabled, Is.False, "first person must not put the camera inside the head");
        }
    }
}