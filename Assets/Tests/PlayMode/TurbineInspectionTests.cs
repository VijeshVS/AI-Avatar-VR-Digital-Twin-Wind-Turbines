using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Vrar.Avatar;
using Vrar.Bootstrap;
using Vrar.Fleet;
using Vrar.Presentation;
using Vrar.Telemetry;
using Vrar.Turbine;

namespace Vrar.Tests
{
    /// <summary>
    /// Walking up to a machine, opening the turbine view with P and handing the
    /// camera back on Escape.
    ///
    /// The camera handover is the part that can regress silently: the operator must
    /// stop writing the lens (or the boom drags it home every frame), the machine's
    /// components must fade around the focused one, and closing the view must put
    /// both the camera and the materials back exactly as they were.
    /// </summary>
    public class TurbineInspectionTests
    {
        private readonly List<GameObject> _roots = new List<GameObject>();
        private float _captureDeltaTime;

        [SetUp]
        public void SetUp()
        {
            // Camera smoothing and the animation graph are frame-rate based; a
            // batchmode frame advances the clock by fractions of a millisecond.
            _captureDeltaTime = Time.captureDeltaTime;
            Time.captureDeltaTime = 1f / 60f;
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = _captureDeltaTime;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;

            foreach (GameObject root in _roots)
            {
                if (root != null)
                {
                    Object.DestroyImmediate(root);
                }
            }

            _roots.Clear();

            if (AppState.Instance != null)
            {
                Object.DestroyImmediate(AppState.Instance.gameObject);
            }

            foreach (TurbineRig rig in Object.FindObjectsByType<TurbineRig>())
            {
                if (rig != null && rig.gameObject != null)
                {
                    Object.DestroyImmediate(rig.gameObject);
                }
            }

            foreach (PlayerAvatar avatar in Object.FindObjectsByType<PlayerAvatar>())
            {
                if (avatar != null && avatar.gameObject != null)
                {
                    Object.DestroyImmediate(avatar.gameObject);
                }
            }
        }

        private static TurbineInfo[] Turbines()
        {
            return new[]
            {
                new TurbineInfo
                {
                    id = "T1", site_id = "site-a",
                    position = new TurbinePosition { x = 0f, y = 0f }, noise_level = 1f
                },
                new TurbineInfo
                {
                    id = "T2", site_id = "site-a",
                    position = new TurbinePosition { x = 430f, y = 0f }, noise_level = 1.1f
                },
                new TurbineInfo
                {
                    id = "T7", site_id = "site-a",
                    position = new TurbinePosition { x = 215f, y = 380f }, noise_level = 0.9f
                }
            };
        }

        private static SiteInfo Site() => new SiteInfo
        {
            id = "site-a", name = "North Ridge", terrain_seed = 11, wind_dir = 240f,
            turbine_count = 3, turbine_ids = new[] { "T1", "T2", "T7" }
        };

        private SiteWorldController Build()
        {
            AppState app = AppState.EnsureExists(pollImmediately: false);
            app.SelectSite(Site(), Turbines());

            var host = new GameObject("WorldHost");
            _roots.Add(host);
            var controller = host.AddComponent<SiteWorldController>();
            controller.BuildWorld(Site(), Turbines());
            return controller;
        }

        [UnityTest]
        public IEnumerator ThePromptAppearsOnlyWithinReachOfAMachine()
        {
            SiteWorldController world = Build();
            yield return null;

            TurbineInspection inspection = world.Inspection;
            Assert.That(inspection, Is.Not.Null, "the world must build the prompt");
            Assert.That(inspection.PromptVisible, Is.False,
                "the spawn point is 165 m out; the prompt belongs by the machine");

            // "Go to" stands the operator 110 m from the tower foot, inside the
            // radius, facing the nacelle.
            Assert.That(world.TeleportTo("T7"), Is.True);
            yield return null;

            Assert.That(inspection.PromptVisible, Is.True);
            Assert.That(inspection.NearbyTurbineId, Is.EqualTo("T7"),
                "the prompt must name the machine actually in reach");
        }

        [UnityTest]
        public IEnumerator PressingPHandsTheCameraToTheMachineAndEscapeReturnsIt()
        {
            SiteWorldController world = Build();
            yield return null;
            Assert.That(world.TeleportTo("T1"), Is.True);
            yield return null;
            yield return null;

            PlayerAvatar avatar = Object.FindAnyObjectByType<PlayerAvatar>();
            HudOverlay hud = Object.FindAnyObjectByType<HudOverlay>();
            Assert.That(avatar, Is.Not.Null);
            Assert.That(hud, Is.Not.Null);

            Vector3 walkingCamera = avatar.Camera.transform.position;
            float walkingFov = avatar.Camera.fieldOfView;
            Assert.That(hud.PanelEnabled, Is.False, "the component panel is for the inspection view");

            Assert.That(world.Inspection.Enter("T1"), Is.True);
            yield return null;

            Assert.That(world.Inspection.IsActive, Is.True);
            Assert.That(world.Inspection.InspectingTurbineId, Is.EqualTo("T1"));
            Assert.That(avatar.ControlEnabled, Is.False, "walking must not fight the inspection camera");
            Assert.That(avatar.CursorCaptured, Is.False, "the panel has to be clickable");
            Assert.That(hud.PanelEnabled, Is.True);
            Assert.That(avatar.Camera.rect.xMax, Is.InRange(0.43f, 0.75f),
                "the telemetry panel needs its own screen space");

            // The camera pulled back to the whole machine and is aimed at it.
            Assert.That(Vector3.Distance(avatar.Camera.transform.position, walkingCamera),
                Is.GreaterThan(20f), "the view must actually move off the operator's shoulder");
            Vector3 toLook = (world.Inspection.LastLookPoint - avatar.Camera.transform.position).normalized;
            Assert.That(Vector3.Dot(avatar.Camera.transform.forward, toLook), Is.GreaterThan(0.9f),
                "the camera must look at the machine it opened");

            Assert.That(world.Inspection.Exit(), Is.True);
            yield return null;

            Assert.That(world.Inspection.IsActive, Is.False);
            Assert.That(avatar.ControlEnabled, Is.True, "Escape must give the body back");
            Assert.That(hud.PanelEnabled, Is.False);
            Assert.That(avatar.Camera.rect, Is.EqualTo(new Rect(0f, 0f, 1f, 1f)));
            Assert.That(avatar.Camera.fieldOfView, Is.EqualTo(walkingFov));
            Assert.That(Vector3.Distance(avatar.Camera.transform.position, walkingCamera),
                Is.LessThan(2f), "closing the view must put the camera back on the boom");
        }

        [UnityTest]
        public IEnumerator FocusingAComponentMovesTheCameraAndFadesItsNeighbours()
        {
            SiteWorldController world = Build();
            yield return null;
            Assert.That(world.TeleportTo("T1"), Is.True);
            yield return null;

            TurbineView view = world.Turbines[0];
            Assert.That(world.Inspection.Enter("T1"), Is.True);
            yield return null;

            PlayerAvatar avatar = Object.FindAnyObjectByType<PlayerAvatar>();
            HudOverlay hud = Object.FindAnyObjectByType<HudOverlay>();
            float machineDistance = Vector3.Distance(avatar.Camera.transform.position,
                world.Inspection.LastLookPoint);

            // Tab and the number keys drive this same selection in the real view.
            ComponentAvatar gearbox = view.Rig.Avatar("gearbox");
            ComponentAvatar generator = view.Rig.Avatar("generator");
            Assert.That(gearbox, Is.Not.Null);
            Assert.That(generator, Is.Not.Null);
            Assert.That(ComponentFraming.TryGetBounds(gearbox.transform, out Bounds gearboxBounds),
                Is.True);

            hud.Focus.Select("gearbox");
            for (int i = 0; i < 90; i++)
            {
                yield return null;
            }

            Assert.That(gearbox.Focus, Is.EqualTo(FocusState.Focused));
            Assert.That(generator.Focus, Is.EqualTo(FocusState.Dimmed),
                "the rest of the machine must fade around the focused part");

            Assert.That(gearbox.GetComponentInChildren<Renderer>().forceRenderingOff, Is.False);
            Renderer neighbour = generator.GetComponentInChildren<Renderer>();
            Assert.That(neighbour.forceRenderingOff, Is.True, "the selected component gets a clear view");
            view.Rig.GetComponent<ComponentFocusIsolation>().SetHideContext(false);
            Assert.That(neighbour.forceRenderingOff, Is.False, "the operator can reveal the surrounding machine");

            float componentDistance = Vector3.Distance(avatar.Camera.transform.position,
                world.Inspection.LastLookPoint);
            Assert.That(componentDistance, Is.LessThan(machineDistance),
                "focusing a part must fly the camera in from the whole-machine shot");
            Assert.That(Vector3.Distance(world.Inspection.LastLookPoint, gearboxBounds.center),
                Is.LessThan(1f), "the camera must aim at the focused component");

            Assert.That(world.Inspection.Exit(), Is.True);
            foreach (ComponentAvatar component in view.Rig.Avatars)
            {
                Assert.That(component.Focus, Is.EqualTo(FocusState.Normal),
                    $"{component.ComponentId} must be restored when the view closes");
            }
        }

        [UnityTest]
        public IEnumerator EveryInspectionShotFacesTheRotorFromTheFront()
        {
            SiteWorldController world = Build();
            yield return null;

            TurbineRig rig = world.Turbines[0].Rig;
            rig.Apply(new TelemetryFrame
            {
                turbine_id = "T1",
                environment = new EnvironmentPayload { yaw_deg = 187f, rotor_rpm = 10f }
            });
            Vector3 front = rig.Rotor.forward;
            Assert.That(Vector3.Dot(front, rig.transform.Find("DriveTrain").forward), Is.GreaterThan(0.999f));
            world.Avatar.TeleportTo(rig.transform.position - front * 85f + Vector3.up * 2f, rig.Rotor.position);
            Assert.That(Vector3.Dot(world.Avatar.Camera.transform.position - rig.Rotor.position, front), Is.LessThan(0f));

            Assert.That(world.Inspection.Enter("T1"), Is.True);
            Camera camera = world.Avatar.Camera;
            Assert.That(Vector3.Dot(camera.transform.position - rig.Rotor.position, front), Is.GreaterThan(3f));
            Assert.That(Vector3.Dot(camera.transform.forward, -front), Is.GreaterThan(0.999f));

            foreach (ComponentAvatar part in rig.Avatars)
            {
                world.Hud.Focus.Select(part.ComponentId);
                yield return null;

                Assert.That(Vector3.Dot(camera.transform.position - rig.Rotor.position, front),
                    Is.GreaterThan(3f), part.ComponentId);
                Assert.That(Vector3.Dot(camera.transform.forward, -front),
                    Is.GreaterThan(0.999f), part.ComponentId);
                Vector3 line = (world.Inspection.LastTargetPosition - world.Inspection.LastLookPoint).normalized;
                Assert.That(Vector3.Dot(line, front), Is.GreaterThan(0.999f), part.ComponentId);
            }
        }

        [UnityTest]
        public IEnumerator TheCameraDoesNotTurnWithTheBlades()
        {
            SiteWorldController world = Build();
            yield return null;
            Assert.That(world.TeleportTo("T1"), Is.True);
            yield return null;

            TurbineView view = world.Turbines[0];
            Assert.That(world.Inspection.Enter("T1"), Is.True);

            PlayerAvatar avatar = Object.FindAnyObjectByType<PlayerAvatar>();
            HudOverlay hud = Object.FindAnyObjectByType<HudOverlay>();
            Assert.That(avatar, Is.Not.Null);
            Assert.That(view.Rig.Rotor, Is.Not.Null, "the rig must have a rotor to turn");

            for (int i = 0; i < 60; i++)
            {
                yield return null;
            }

            Vector3 settled = avatar.Camera.transform.position;
            Quaternion settledRotation = avatar.Camera.transform.rotation;

            // Telemetry turns the rotor every frame. Half a revolution of it must
            // not move the shot: the camera watches the machine, it does not ride
            // the blades.
            for (int i = 0; i < 18; i++)
            {
                view.Rig.Rotor.localRotation = Quaternion.Euler(0f, 0f, i * 10f);
                yield return null;
            }

            float moved = Vector3.Distance(avatar.Camera.transform.position, settled);
            float turned = Quaternion.Angle(avatar.Camera.transform.rotation, settledRotation);
            Assert.That(moved, Is.LessThan(1f), $"the whole-machine shot moved {moved:0.00} m with the blades");
            Assert.That(turned, Is.LessThan(2f), $"the whole-machine shot turned {turned:0.00}° with the blades");

            // The blade set is the part a user actually focuses on, so it gets the
            // same treatment rather than framing one frozen pose of the rotor.
            hud.Focus.Select("blade_set");
            for (int i = 0; i < 120; i++)
            {
                yield return null;
            }

            settled = avatar.Camera.transform.position;
            settledRotation = avatar.Camera.transform.rotation;
            for (int i = 0; i < 18; i++)
            {
                view.Rig.Rotor.localRotation = Quaternion.Euler(0f, 0f, 180f + i * 10f);
                yield return null;
            }

            moved = Vector3.Distance(avatar.Camera.transform.position, settled);
            turned = Quaternion.Angle(avatar.Camera.transform.rotation, settledRotation);
            Assert.That(moved, Is.LessThan(1f), $"the blade-set shot moved {moved:0.00} m with the blades");
            Assert.That(turned, Is.LessThan(2f), $"the blade-set shot turned {turned:0.00}° with the blades");
        }
    }
}
