using System.Collections;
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

        [TearDown]
        public void TearDown()
        {
            if (_avatarObject != null)
            {
                Object.DestroyImmediate(_avatarObject);
                _avatarObject = null;
            }
        }

        private PlayerAvatar Create()
        {
            _avatarObject = new GameObject("Avatar");
            PlayerAvatar avatar = _avatarObject.AddComponent<PlayerAvatar>();
            avatar.transform.position = new Vector3(0f, 0f, 0f);
            return avatar;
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

        [Test]
        public void DroneModeTogglesAndReportsItself()
        {
            PlayerAvatar avatar = Create();

            Assert.That(avatar.IsDrone, Is.False);
            avatar.SetDroneMode(true);
            Assert.That(avatar.IsDrone, Is.True);
            avatar.SetDroneMode(false);
            Assert.That(avatar.IsDrone, Is.False);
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
    }
}