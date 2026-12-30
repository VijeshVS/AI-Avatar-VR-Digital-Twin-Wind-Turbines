using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Vrar.Avatar;
using Vrar.Health;
using Vrar.Telemetry;
using Vrar.Turbine;

namespace Vrar.Tests
{
    /// <summary>
    /// The core claim of the PoC: a telemetry frame visibly changes the machine.
    /// These tests assert that chain end to end - frame in, avatar out.
    /// </summary>
    public class TurbineAvatarTests
    {
        private GameObject _root;
        private TurbineRig _rig;
        private TelemetryFrame[] _frames;

        [SetUp]
        public void SetUp()
        {
            string path = Path.Combine(Application.streamingAssetsPath, "telemetry_sample.json");
            Assert.That(File.Exists(path), Is.True, $"missing {path}; run `uv run python -m telemetry.export_sample`");

            _frames = SampleFrames.Parse(File.ReadAllText(path));
            _root = new GameObject("TestRig");
            _rig = TurbineFactory.Build();
            _rig.transform.SetParent(_root.transform, false);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_root);
        }

        private TelemetryFrame Last => _frames[_frames.Length - 1];

        [Test]
        public void FactoryBuildsTheWholeMachine()
        {
            Assert.That(_rig.Avatars.Count, Is.EqualTo(5));
            Assert.That(_rig.transform.Find("Tower"), Is.Not.Null);
            Assert.That(_rig.transform.Find("Nacelle"), Is.Not.Null);

            foreach (string id in new[] { "blade_set", "main_bearing", "gearbox", "generator", "pitch_system" })
            {
                Assert.That(_rig.Avatar(id), Is.Not.Null, $"no avatar for '{id}'");
            }
        }

        [Test]
        public void BladeAvatarOwnsOnlyTheBlades()
        {
            Avatar.ComponentAvatar blades = _rig.Avatar("blade_set");
            Assert.That(blades.GetComponentsInChildren<Renderer>(true).Length, Is.EqualTo(TurbineFactory.BladeCount));

            Avatar.ComponentAvatar generator = _rig.Avatar("generator");
            Assert.That(generator.GetComponentsInChildren<Renderer>(true).Length, Is.GreaterThan(1));
            Assert.That(_rig.Rotor.GetComponentsInChildren<MeshFilter>(), Has.Some.Matches<MeshFilter>(
                filter => filter.sharedMesh.name == "Twisted rotor airfoil"));
        }

        [UnityTest]
        public IEnumerator OnlyTheTowerProxyIsSolidSoTremorDoesNotFightPhysics()
        {
            yield return null;

            // The machine has to be walkable-into, so the tower carries a solid
            // proxy. Every other primitive stays collider-free: an avatar host is
            // moved by its own vibration, and a collider riding that shake would
            // shove the player around. The proxy has no renderer, so it stands
            // still while the machine tremors around it.
            Collider[] colliders = _root.GetComponentsInChildren<Collider>();
            Assert.That(colliders.Length, Is.EqualTo(1), "the tower is the only solid part of the machine");
            Assert.That(colliders[0], Is.TypeOf<CapsuleCollider>());
            Assert.That(colliders[0].GetComponent<Renderer>(), Is.Null,
                "the solid proxy must not be a rendered primitive, or its own tremor would move it");

            foreach (Renderer renderer in _root.GetComponentsInChildren<Renderer>())
            {
                Assert.That(renderer.GetComponent<Collider>(), Is.Null,
                    $"{renderer.name} must not carry a collider, or tremor would fight physics");
            }
        }

        [UnityTest]
        public IEnumerator TheTowerBlocksACharacterWalkingIntoIt()
        {
            yield return null;
            Physics.SyncTransforms();

            // Walk a capsule straight at the machine from twelve metres out. The
            // tower's rounded end used to sit above the operator's head, so the
            // base was not solid at all.
            var walker = new GameObject("Walker");
            try
            {
                // Position before the controller exists: a CharacterController
                // registers with physics when it is added, and moving the
                // transform afterwards without a sync leaves the actor at the
                // old spot.
                walker.transform.position = new Vector3(0f, 0.1f, -12f);

                var controller = walker.AddComponent<CharacterController>();
                controller.radius = 0.4f;
                controller.height = 1.8f;
                controller.center = new Vector3(0f, 0.9f, 0f);
                Physics.SyncTransforms();

                for (int i = 0; i < 150; i++)
                {
                    controller.Move(Vector3.forward * 0.1f);
                    yield return null;
                }

                Assert.That(walker.transform.position.z, Is.LessThan(-3f),
                    "the tower must stop the operator at its skin, not let them walk inside it");
            }
            finally
            {
                Object.DestroyImmediate(walker);
            }
        }

        [UnityTest]
        public IEnumerator HealthyFrameLeavesEveryAvatarGreen()
        {
            _rig.Apply(_frames[0]);
            yield return null;

            foreach (ComponentAvatar avatar in _rig.Avatars)
            {
                Assert.That(avatar.Health, Is.EqualTo(1f).Within(0.001f));
                Assert.That(avatar.CurrentColor.g, Is.GreaterThan(avatar.CurrentColor.r),
                    $"{avatar.ComponentId} should read green while healthy");
                Assert.That(avatar.CurrentColor.g, Is.GreaterThan(avatar.CurrentColor.b),
                    $"{avatar.ComponentId} should read green while healthy");
            }
        }

        [UnityTest]
        public IEnumerator FleetFinishesKeepHealthyBladesPaintedAndFaultsVisible()
        {
            TurbineRig fleetRig = TurbineFactory.Build("T1", Vector3.zero, parent: _root.transform);
            fleetRig.Apply(_frames[0]);
            yield return null;

            var block = new MaterialPropertyBlock();
            fleetRig.Avatar("blade_set").GetComponentInChildren<Renderer>().GetPropertyBlock(block);
            Color blade = block.GetColor("_BaseColor");
            Assert.That(Mathf.Abs(blade.g - blade.r), Is.LessThan(0.10f));

            fleetRig.Apply(Last);
            yield return null;
            fleetRig.Avatar("gearbox").GetComponentInChildren<Renderer>().GetPropertyBlock(block);
            Color fault = block.GetColor("_BaseColor");
            Assert.That(fault.r - fault.g, Is.GreaterThan(0.25f));
        }

        [Test]
        public void TurbinePaintHasBlueTowerSkirtingAndRedBladeTips()
        {
            var tower = _rig.transform.Find("Tower").GetComponent<Renderer>();
            var blade = _rig.Avatar("blade_set").GetComponentInChildren<Renderer>();
            var towerPaint = (Texture2D)tower.sharedMaterial.GetTexture("_BaseMap");
            var bladePaint = (Texture2D)blade.sharedMaterial.GetTexture("_BaseMap");

            Color skirt = towerPaint.GetPixel(0, 7);
            Color towerTop = towerPaint.GetPixel(0, towerPaint.height - 1);
            Color tip = bladePaint.GetPixel(0, bladePaint.height - 1);
            Color bladeRoot = bladePaint.GetPixel(0, bladePaint.height / 2);

            Assert.That(skirt.b, Is.GreaterThan(skirt.r));
            Assert.That(towerTop.r, Is.GreaterThan(skirt.r + 0.4f));
            Assert.That(tip.r, Is.GreaterThan(tip.g + 0.35f));
            Assert.That(Mathf.Abs(bladeRoot.r - bladeRoot.g), Is.LessThan(0.10f));
        }

        [Test]
        public void FaultedFrameScoresTheGearboxDownAndSparesTheGenerator()
        {
            _rig.Apply(Last);

            Assert.That(_rig.Avatar("gearbox").Health, Is.LessThan(0.5f));
            Assert.That(_rig.Avatar("generator").Health, Is.GreaterThan(0.9f));
            Assert.That(_rig.WorstHealth(), Is.EqualTo(_rig.Avatar("gearbox").Health).Within(0.001f));
        }

        [UnityTest]
        public IEnumerator FaultedFrameTurnsTheGearboxRed()
        {
            _rig.Apply(Last);
            yield return null;

            Color red = _rig.Avatar("gearbox").CurrentColor;
            Color green = _rig.Avatar("generator").CurrentColor;

            Assert.That(red.r, Is.GreaterThan(red.g), "a failing part must read redder than green");
            Assert.That(green.g, Is.GreaterThan(green.r), "a healthy part must read greener than red");
        }

        [Test]
        public void VibrationIsDerivedFromTheRightSignalPerComponent()
        {
            _rig.Apply(Last);

            Assert.That(_rig.Avatar("gearbox").VibrationAmplitude, Is.GreaterThan(1f), "a hot gearbox must be shaking");
            Assert.That(_rig.Avatar("main_bearing").VibrationAmplitude,
                Is.EqualTo(Last.Signal("nacelle_vibration_mm_s")).Within(0.001f));

            _rig.Apply(_frames[0]);
            Assert.That(_rig.Avatar("generator").VibrationAmplitude, Is.EqualTo(0f).Within(0.001f),
                "a cool generator must not tremble");
        }

        [Test]
        public void RotorSpinsAtTheServiceAzimuthAndTheWholeHeadYawsTogether()
        {
            _rig.transform.rotation = Quaternion.Euler(0f, 53f, 0f);
            _rig.Apply(_frames[1]);

            Quaternion spin = Quaternion.Euler(0f, 0f, _frames[1].Signal("rotor_angle_deg"));
            Assert.That(Quaternion.Angle(_rig.Rotor.localRotation, spin), Is.LessThan(0.5f));

            Vector3 heading = Quaternion.Euler(0f, _frames[1].environment.yaw_deg, 0f) * Vector3.forward;
            Assert.That(Vector3.Dot(_rig.Rotor.forward, heading), Is.GreaterThan(0.999f));
            Assert.That(Vector3.Dot(_rig.transform.Find("Nacelle").forward, heading), Is.GreaterThan(0.999f));
            Assert.That(Vector3.Dot(_rig.Avatar("generator").transform.forward, heading), Is.GreaterThan(0.999f));
        }

        [UnityTest]
        public IEnumerator RotorKeepsTurningWithoutFreshTelemetry()
        {
            float previousDeltaTime = Time.captureDeltaTime;
            Time.captureDeltaTime = 1f / 60f;

            try
            {
                Quaternion before = _rig.Rotor.localRotation;
                for (int i = 0; i < 12; i++)
                {
                    yield return null;
                }

                // The world only streams the selected machine and its neighbours.
                // A far turbine must still turn its blades, or it reads as broken
                // until the operator walks into range.
                Assert.That(Quaternion.Angle(before, _rig.Rotor.localRotation), Is.GreaterThan(1f),
                    "a turbine with no telemetry must keep turning");
            }
            finally
            {
                Time.captureDeltaTime = previousDeltaTime;
            }
        }

        [UnityTest]
        public IEnumerator LiveRotorEasesInsteadOfSnapping()
        {
            float previousDeltaTime = Time.captureDeltaTime;
            Time.captureDeltaTime = 1f / 60f;

            try
            {
                _rig.SmoothRotor = true;
                _rig.Apply(_frames[1]);

                // Let the rotor dead-reckon away from the frame's phase, the way
                // it does between two live polls.
                for (int i = 0; i < 6; i++)
                {
                    yield return null;
                }

                Quaternion before = _rig.Rotor.localRotation;
                _rig.Apply(_frames[1]);

                float pending = Mathf.Abs(_rig.PendingRotorCorrection);
                Assert.That(pending, Is.GreaterThan(0.5f),
                    "a late frame must queue a phase correction");
                Assert.That(Quaternion.Angle(before, _rig.Rotor.localRotation), Is.LessThan(0.01f),
                    "the live rotor must not snap back to the frame's azimuth");

                yield return null;
                Assert.That(Mathf.Abs(_rig.PendingRotorCorrection), Is.LessThan(pending),
                    "the queued correction must ease out over the following frames");
            }
            finally
            {
                Time.captureDeltaTime = previousDeltaTime;
            }
        }

        [Test]
        public void EachFrameChangesSomethingVisible()
        {
            _rig.Apply(_frames[0]);
            Quaternion before = _rig.Rotor.localRotation;

            _rig.Apply(_frames[1]);
            Assert.That(Quaternion.Angle(before, _rig.Rotor.localRotation), Is.GreaterThan(1f));
        }

        [Test]
        public void RepeatedFramesAreStable()
        {
            _rig.Apply(Last);
            float health = _rig.Avatar("gearbox").Health;
            Quaternion rotor = _rig.Rotor.localRotation;

            _rig.Apply(Last);
            Assert.That(_rig.Avatar("gearbox").Health, Is.EqualTo(health).Within(1e-5f));
            Assert.That(Quaternion.Angle(rotor, _rig.Rotor.localRotation), Is.LessThan(0.01f));
        }

        [Test]
        public void NullFrameIsIgnored()
        {
            _rig.Apply(_frames[0]);
            float health = _rig.Avatar("gearbox").Health;

            _rig.Apply(null);
            Assert.That(_rig.Avatar("gearbox").Health, Is.EqualTo(health).Within(1e-5f));
        }

        [UnityTest]
        public IEnumerator AvatarEmissionActuallyReachesTheRenderer()
        {
            _rig.Apply(Last);
            yield return null;

            Renderer renderer = _rig.Avatar("gearbox").GetComponentInChildren<Renderer>();
            Assert.That(renderer, Is.Not.Null);

            MaterialPropertyBlock block = new MaterialPropertyBlock();
            renderer.GetPropertyBlock(block);
            Color emission = block.GetColor("_EmissionColor");

            Assert.That(emission.maxColorComponent, Is.GreaterThan(0.05f));
            Assert.That(emission.r, Is.GreaterThan(emission.b), "emission should carry the alarm hue");
        }

        [UnityTest]
        public IEnumerator FailingPartsTremorWhileHealthyOnesHoldStill()
        {
            _rig.Apply(Last);
            yield return null;
            yield return null;

            Transform gearbox = _rig.Avatar("gearbox").transform;
            Transform generator = _rig.Avatar("generator").transform;
            Vector3 gearboxRest = gearbox.localPosition;
            Vector3 generatorRest = generator.localPosition;

            float gearboxMotion = 0f;
            float generatorMotion = 0f;
            for (int i = 0; i < 8; i++)
            {
                yield return null;
                gearboxMotion = Mathf.Max(gearboxMotion, Vector3.Distance(gearbox.localPosition, gearboxRest));
                generatorMotion = Mathf.Max(generatorMotion, Vector3.Distance(generator.localPosition, generatorRest));
            }

            Assert.That(gearboxMotion, Is.GreaterThan(0f), "the failing gearbox should visibly shake");
            Assert.That(generatorMotion, Is.EqualTo(0f).Within(1e-6f), "the healthy generator should hold still");
        }

        [Test]
        public void PaletteBandsMatchTheDocumentedThresholds()
        {
            Assert.That(HealthPalette.ColorFor(1f).g, Is.GreaterThan(HealthPalette.ColorFor(1f).r));
            Assert.That(HealthPalette.ColorFor(0.74f).r, Is.GreaterThan(HealthPalette.ColorFor(0.74f).b));
            Assert.That(HealthPalette.ColorFor(0.2f).r, Is.GreaterThan(HealthPalette.ColorFor(0.2f).g));
            Assert.That(HealthPalette.StateFor(0.9f), Is.EqualTo("healthy"));
            Assert.That(HealthPalette.StateFor(0.6f), Is.EqualTo("warning"));
            Assert.That(HealthPalette.StateFor(0.1f), Is.EqualTo("critical"));
            Assert.That(HealthPalette.Distress(1f), Is.EqualTo(0f).Within(1e-6f));
            Assert.That(HealthPalette.Distress(0f), Is.EqualTo(1f).Within(1e-6f));
        }
    }
}