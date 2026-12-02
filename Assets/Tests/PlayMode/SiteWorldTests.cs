using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Vrar.Bootstrap;
using Vrar.Fleet;
using Vrar.Presentation;
using Vrar.Telemetry;
using Vrar.Turbine;

namespace Vrar.Tests
{
    /// <summary>
    /// The Phase-5 load pipeline, offline: site in, turbines on the pad, avatar on
    /// the ground, one rig per machine and each rig answering only to its own
    /// frames. Then the world is torn down, because a site scene that leaks a rig
    /// on the way out leaves the next one talking to the wrong machines.
    /// </summary>
    public class SiteWorldTests
    {
        private readonly List<GameObject> _roots = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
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

        private SiteWorldController Build(out AppState app)
        {
            app = AppState.EnsureExists(pollImmediately: false);
            app.SelectSite(Site(), Turbines());

            var host = new GameObject("WorldHost");
            _roots.Add(host);
            var controller = host.AddComponent<SiteWorldController>();
            controller.BuildWorld(Site(), Turbines());
            return controller;
        }

        [Test]
        public void TheWorldStandsOneTurbinePerSiteMachine()
        {
            SiteWorldController world = Build(out _);

            Assert.That(world.Turbines, Has.Count.EqualTo(3));
            Assert.That(world.IsReady, Is.True);
        }

        [Test]
        public void EachMachineStandsWhereTheSitePutsIt()
        {
            SiteWorldController world = Build(out _);
            TurbineInfo[] turbines = Turbines();

            foreach (TurbineInfo turbine in turbines)
            {
                TurbineView view = Find(world, turbine.id);
                Assert.That(view, Is.Not.Null, $"no view for {turbine.id}");
                Assert.That(Vector2.Distance(new Vector2(view.WorldPosition.x, view.WorldPosition.z),
                        turbine.GroundPosition),
                    Is.LessThan(1.0f), $"{turbine.id} is not at its site position");

                // On the pad, not floating in the sky or sunk under it.
                float ground = Vrar.Environment.SiteTerrain.HeightAt(world.Site,
                    Positions(world), view.WorldPosition.x, view.WorldPosition.z);
                Assert.That(view.WorldPosition.y, Is.EqualTo(ground).Within(0.05f));
            }
        }

        [Test]
        public void TheTerrainBoundsRefuseGroundBeyondTheMesh()
        {
            SiteWorldController world = Build(out _);
            Vector3 center = new Vector3(world.SiteCenter.x, 0f, world.SiteCenter.y);

            Assert.That(world.IsOnTerrain(center), Is.True, "the middle of the site is terrain");
            Assert.That(world.IsOnTerrain(center + Vector3.right * (world.SiteExtent + 400f)), Is.False,
                "nothing may be scattered past the mesh edge");
            Assert.That(world.IsOnTerrain(center + Vector3.right * (world.SiteExtent - 20f)), Is.False,
                "the edge margin keeps canopies from overhanging the mesh");

            // The prop square is centred on T1 but the terrain on the fleet
            // centroid. At this site the west half of that square is off the map,
            // which is exactly where trees used to float in the sky.
            Assert.That(world.IsOnTerrain(new Vector3(-900f, 0f, 0f)), Is.False,
                "the scatter area around T1 overhangs the terrain at this site");
        }

        [Test]
        public void EachRigKnowsItsOwnIdAndItsOwnClient()
        {
            SiteWorldController world = Build(out _);

            foreach (TurbineView view in world.Turbines)
            {
                Assert.That(view.Rig.TurbineId, Is.EqualTo(view.Id),
                    "the rig must know which machine it is");
                Assert.That(view.Client, Is.Not.Null);
                Assert.That(view.Beacon, Is.Not.Null);
            }
        }

        [Test]
        public void ARigRefusesAnotherMachinesFrames()
        {
            SiteWorldController world = Build(out _);
            TurbineView first = world.Turbines[0];
            TurbineView second = world.Turbines[1];

            Assert.That(first.Rig, Is.Not.SameAs(second.Rig));

            // T1's health must never land on T2's machine.
            first.Rig.Apply(FrameFor("T1", 0.12f));
            second.Rig.Apply(FrameFor("T2", 0.85f));

            Assert.That(first.Rig.Avatar("gearbox").Health, Is.EqualTo(0.12f).Within(1e-4f));
            Assert.That(second.Rig.Avatar("gearbox").Health, Is.EqualTo(0.85f).Within(1e-4f));
        }

        [Test]
        public void TheClientRejectsAMismatchedPayload()
        {
            SiteWorldController world = Build(out _);
            TurbineView view = world.Turbines[0];

            bool applied = view.Client.ApplyPayload(FrameJson("T2", 0.3f));

            Assert.That(applied, Is.False,
                "a payload for another machine must not drive this rig");
            Assert.That(view.Rig.Avatar("gearbox"), Is.Not.Null);
        }

        [Test]
        public void TheClientAppliesItsOwnPayload()
        {
            SiteWorldController world = Build(out _);
            TurbineView view = Find(world, "T7");

            bool applied = view.Client.ApplyPayload(FrameJson("T7", 0.44f));

            Assert.That(applied, Is.True);
            Assert.That(view.Rig.LastFrame.turbine_id, Is.EqualTo("T7"));
            Assert.That(view.Rig.Avatar("generator").Health, Is.EqualTo(0.44f).Within(1e-4f));
        }

        [UnityTest]
        public IEnumerator TheAvatarSpawnsOnTheGroundNearTheFirstTurbine()
        {
            SiteWorldController world = Build(out _);
            yield return null;

            var avatar = FindPlayer();
            Assert.That(avatar, Is.Not.Null, "the operator must spawn with the world");
            Assert.That(avatar.Feet.y, Is.GreaterThan(-1f));

            Vector3 turbine = Find(world, "T1").WorldPosition;
            Assert.That(Vector2.Distance(new Vector2(avatar.Feet.x, avatar.Feet.z),
                    new Vector2(turbine.x, turbine.z)),
                Is.GreaterThan(15f), "the avatar must not spawn inside a tower");
        }

        [UnityTest]
        public IEnumerator TeleportingStandsTheOperatorBesideATurbine()
        {
            SiteWorldController world = Build(out _);
            yield return null;

            bool ok = world.TeleportTo("T7");

            Assert.That(ok, Is.True);
            var avatar = FindPlayer();
            TurbineView view = Find(world, "T7");
            Assert.That(Vector2.Distance(new Vector2(avatar.Feet.x, avatar.Feet.z),
                    new Vector2(view.WorldPosition.x, view.WorldPosition.z)),
                Is.GreaterThan(10f), "the operator must stand outside the machine");
            Assert.That(Vector2.Distance(new Vector2(avatar.Feet.x, avatar.Feet.z),
                    new Vector2(view.WorldPosition.x, view.WorldPosition.z)),
                Is.LessThan(120f), "teleporting must actually move the operator");
            Assert.That(world.SelectedTurbineId, Is.EqualTo("T7"));
        }

        [UnityTest]
        public IEnumerator FleetRiskColoursTheBeaconsOfTheRightMachines()
        {
            SiteWorldController world = Build(out _);
            yield return null;

            SetRisk(world,
                Row("T2", 0.2f, "critical"),
                Row("T1", 1f, "healthy"),
                Row("T7", 0.9f, "healthy"));

            Assert.That(Find(world, "T2").Beacon.Color.r, Is.GreaterThan(0.8f));
            Assert.That(Find(world, "T7").Row, Is.Not.Null,
                "the row must be cached for the panel");
        }

        [UnityTest]
        public IEnumerator UnloadingTheWorldLeavesNothingBehind()
        {
            SiteWorldController world = Build(out _);
            yield return null;

            Object.DestroyImmediate(world.gameObject);
            yield return null;

            Assert.That(Object.FindObjectsByType<TurbineRig>().Length, Is.EqualTo(0),
                "the world must release its turbines");
            Assert.That(Object.FindObjectsByType<PlayerAvatar>().Length, Is.EqualTo(0),
                "the world must release the avatar");
        }

        [Test]
        public void SortingPutsTheWorstMachineFirst()
        {
            SiteWorldController world = Build(out _);
            SetRisk(world,
                Row("T1", 1f, "healthy"),
                Row("T2", 0.2f, "critical"),
                Row("T7", 0.9f, "healthy"));

            List<TurbineView> sorted = world.Sorted(world.Turbines);

            Assert.That(sorted[0].Id, Is.EqualTo("T2"));
            Assert.That(sorted[2].Id, Is.EqualTo("T1"));
        }

        private static TurbineView Find(SiteWorldController world, string id)
        {
            foreach (TurbineView view in world.Turbines)
            {
                if (view.Id == id)
                {
                    return view;
                }
            }

            return null;
        }

        private static List<Vector2> Positions(SiteWorldController world)
        {
            var positions = new List<Vector2>();
            foreach (TurbineView view in world.Turbines)
            {
                positions.Add(new Vector2(view.WorldPosition.x, view.WorldPosition.z));
            }

            return positions;
        }

        private static PlayerAvatar FindPlayer() => Object.FindAnyObjectByType<PlayerAvatar>();

        private static FleetRiskRow Row(string turbineId, float health, string state) =>
            new FleetRiskRow
            {
                turbine_id = turbineId,
                site_id = "site-a",
                health = health,
                health_state = state,
                ttf_band = ">30 d",
                event_count = 0
            };

        private static void SetRisk(SiteWorldController world, params FleetRiskRow[] rows)
        {
            AppState.Instance.Fleet.PublishRisk(new FleetRiskPayload
            {
                scenario = "nominal",
                t = 1f,
                turbine_count = rows.Length,
                turbines = rows
            });
        }

        private static TelemetryFrame FrameFor(string turbineId, float health)
        {
            return new TelemetryFrame
            {
                turbine_id = turbineId,
                components = new[]
                {
                    Component("gearbox", health),
                    Component("generator", health),
                    Component("blade_set", health),
                    Component("main_bearing", health),
                    Component("pitch_system", health)
                }
            };
        }

        /// <summary>
        /// One <c>/api/turbines/{id}/state</c> payload: the frame is nested, which
        /// is what the client parses and what a rig will only accept when the id
        /// inside matches.
        /// </summary>
        private static string FrameJson(string turbineId, float health)
        {
            return "{\"frame\":{\"turbine_id\":\"" + turbineId + "\",\"components\":["
                   + "{\"id\":\"gearbox\",\"health\":" + health.ToString("0.###") + "},"
                   + "{\"id\":\"generator\",\"health\":" + health.ToString("0.###") + "},"
                   + "{\"id\":\"blade_set\",\"health\":" + health.ToString("0.###") + "},"
                   + "{\"id\":\"main_bearing\",\"health\":" + health.ToString("0.###") + "},"
                   + "{\"id\":\"pitch_system\",\"health\":" + health.ToString("0.###") + "}]}}";
        }

        private static ComponentPayload Component(string id, float health) => new ComponentPayload
        {
            id = id,
            health = health,
            state = "healthy",
            factors = new FactorPayload[0]
        };
    }
}