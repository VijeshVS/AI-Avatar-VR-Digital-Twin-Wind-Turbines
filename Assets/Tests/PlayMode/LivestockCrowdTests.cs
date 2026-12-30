using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Vrar.Environment;

namespace Vrar.Tests
{
    /// <summary>
    /// Regression guard for the pasture.
    ///
    /// Livestock used to be dropped into a cluster an order of magnitude tighter
    /// than its own footprints and then left to wander a shared 90 m home radius,
    /// so herds walked through one another and through the conifers. Both are
    /// visual "the scene is broken" bugs rather than crashes, so nothing else in
    /// the suite catches them.
    /// </summary>
    public class LivestockCrowdTests
    {
        private const string SceneName = "Mvp";

        /// <summary>
        /// Solver residual. The crowd solver projects hard constraints rather than
        /// simulating contact, so a handful of metres of slop between two enormous
        /// animals is a pass; a herd walked into a tree trunk is not.
        /// </summary>
        private const float Tolerance = 0.02f;

        private List<Animal> _herd;

        [UnityTest]
        public IEnumerator HerdMembersNeverOverlapEachOther()
        {
            yield return SettledHerd();

            List<Animal> herd = _herd;

            Assert.That(herd.Count, Is.GreaterThanOrEqualTo(20),
                "the pasture should still be stocked after the packing rework");

            for (int i = 0; i < herd.Count; i++)
            {
                for (int j = i + 1; j < herd.Count; j++)
                {
                    float gap = Overlap(herd[i], herd[j].transform.position, herd[j].Footprint);
                    Assert.That(gap, Is.LessThanOrEqualTo(Tolerance),
                        $"{herd[i].name} and {herd[j].name} are interpenetrating by {gap:P1}");
                }
            }
        }

        [UnityTest]
        public IEnumerator HerdMembersNeverStandInsideAConifer()
        {
            yield return SettledHerd();

            List<Animal> herd = _herd;

            Assert.That(ObstacleField.Count, Is.GreaterThan(100),
                "the prop footprints must survive into the scene, or nothing is being checked");

            for (int i = 0; i < herd.Count; i++)
            {
                for (int p = 0; p < ObstacleField.Count; p++)
                {
                    if (!ObstacleField.Touching(herd[i].transform.position, herd[i].Footprint, p))
                    {
                        continue;
                    }

                    // Touching reports the raw overlap; allow only the solver residual.
                    Vector3 offset = herd[i].transform.position - ObstacleField.Position(p);
                    offset.y = 0f;
                    float reach = herd[i].Footprint + ObstacleField.Radius(p);
                    float overlap = reach - offset.magnitude;

                    Assert.That(overlap / reach, Is.LessThanOrEqualTo(Tolerance),
                        $"{herd[i].name} is standing {overlap:0.0} m inside a conifer or boulder");
                }
            }
        }

        /// <summary>Load the scene, let the herd walk into the problem, then settle it.</summary>
        private IEnumerator SettledHerd()
        {
            string path = Path.Combine(Application.dataPath, "Scenes/Mvp/Mvp.unity");
            Assert.That(File.Exists(path), Is.True, $"missing {path}; run VRAR/PoC/Build MVP Scene");

            yield return SceneManager.LoadSceneAsync(SceneName, LoadSceneMode.Single);
            yield return null;

            foreach (Vrar.Bootstrap.MvpBootstrap bootstrap in
                     Object.FindObjectsByType<Vrar.Bootstrap.MvpBootstrap>())
            {
                Object.Destroy(bootstrap.gameObject);
            }

            _herd = new List<Animal>(Object.FindObjectsByType<Animal>(FindObjectsSortMode.None));

            // Long enough for a full graze-walk-graze cycle, so the solver is judged
            // on moving animals rather than on the positions the scene baked.
            for (int frame = 0; frame < 300; frame++)
            {
                yield return null;
            }

            yield return null;
        }

        /// <summary>How far two solid discs interpenetrate. Zero or less is clear.</summary>
        private static float Overlap(Animal a, Vector3 otherPosition, float otherRadius)
        {
            Vector3 offset = a.transform.position - otherPosition;
            offset.y = 0f;
            float reach = a.Footprint + otherRadius;
            return (reach - offset.magnitude) / reach;
        }

        /// <summary>
        /// The operator used to walk straight through the herd. Each animal now
        /// carries a capsule and a kinematic body, so the character controller
        /// stops at the flank.
        /// </summary>
        [Test]
        public void EveryAnimalCarriesASolidCapsule()
        {
            var root = new GameObject("AnimalProbe");
            try
            {
                Animal animal = Animal.Spawn(root.transform, Vector3.zero, 1f,
                    Color.white, 1f, 7, Vector3.zero, 10f, new FlatMixedGround());

                CapsuleCollider capsule = animal.GetComponent<CapsuleCollider>();
                Assert.That(capsule, Is.Not.Null, "the operator must not walk through the herd");
                Assert.That(capsule.radius, Is.GreaterThan(0.2f), "a collider narrower than the body is a pass-through");
                Assert.That(capsule.height, Is.GreaterThan(1f), "the capsule must cover the body, not just the hooves");

                Rigidbody body = animal.GetComponent<Rigidbody>();
                Assert.That(body, Is.Not.Null,
                    "a moving collider without a body is treated as static and rebuilds the broadphase");
                Assert.That(body.isKinematic, Is.True, "the herd walks itself; physics must not push it around");
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        /// <summary>
        /// Conifers and boulders used to be render-only. Their collision is now
        /// baked into one static MeshCollider per prop type, with no renderer on
        /// the proxy so the solid copy is never drawn.
        /// </summary>
        [Test]
        public void TreesAndBouldersAreSolidToTheOperator()
        {
            GameObject landscape = null;
            try
            {
                landscape = LandscapeProps.Build(
                    EnvironmentMaterials.ConiferFoliage,
                    EnvironmentMaterials.ConiferBark,
                    EnvironmentMaterials.BoulderRock,
                    Vector3.zero,
                    new Vector3(1000f, 0f, 1000f),
                    new FlatMixedGround(),
                    extent: 400f,
                    conifers: 40,
                    boulders: 20,
                    clearance: 5f);

                MeshCollider[] solids = landscape.GetComponentsInChildren<MeshCollider>();
                Assert.That(solids.Length, Is.EqualTo(2),
                    "trunks and boulders each need one static collider");

                foreach (MeshCollider solid in solids)
                {
                    Assert.That(solid.sharedMesh, Is.Not.Null);
                    Assert.That(solid.sharedMesh.vertexCount, Is.GreaterThan(0));
                    Assert.That(solid.GetComponent<MeshRenderer>(), Is.Null,
                        "the collision proxy must not be drawn as a second copy of the prop");
                }
            }
            finally
            {
                if (landscape != null)
                {
                    Object.DestroyImmediate(landscape);
                }
            }
        }

        /// <summary>
        /// The operator used to walk straight through the treeline. The combined
        /// trunk collider is invisible, so this walks a capsule into a real trunk
        /// and checks it stops.
        /// </summary>
        [UnityTest]
        public IEnumerator ATrunkBlocksACharacterWalkingIntoIt()
        {
            GameObject landscape = null;
            var walker = new GameObject("Walker");
            try
            {
                landscape = LandscapeProps.Build(
                    EnvironmentMaterials.ConiferFoliage,
                    EnvironmentMaterials.ConiferBark,
                    EnvironmentMaterials.BoulderRock,
                    Vector3.zero,
                    new Vector3(1000f, 0f, 1000f),
                    new FlatMixedGround(),
                    extent: 400f,
                    conifers: 40,
                    boulders: 20,
                    clearance: 5f);

                Physics.SyncTransforms();

                Assert.That(ObstacleField.Count, Is.GreaterThan(0),
                    "the scatter must plant something to collide with");

                Vector3 trunk = ObstacleField.Position(0);
                Vector3 approach = new Vector3(trunk.x, 1f, trunk.z - 5f);
                Assert.That(Physics.Raycast(approach, Vector3.forward, out RaycastHit hit, 5f), Is.True,
                    "the trunk collider must intersect the approach");
                Assert.That(hit.collider.name, Is.EqualTo("trunk_colliders"));

                // Approach the trunk from five metres away. Position the walker
                // before the controller registers with physics, or its actor
                // stays at the origin.
                walker.transform.position = new Vector3(trunk.x, 0.1f, trunk.z - 5f);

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

                Assert.That(walker.transform.position.z, Is.LessThan(trunk.z - 0.5f),
                    "the trunk must stop the operator before they pass through the tree");
            }
            finally
            {
                Object.DestroyImmediate(walker);
                if (landscape != null)
                {
                    Object.DestroyImmediate(landscape);
                }
            }
        }

        /// <summary>
        /// Flat ground that is both grassed and rocky, so the scatter accepts
        /// conifers and boulders alike; placement then depends only on spacing.
        /// </summary>
        private sealed class FlatMixedGround : IGroundQuery
        {
            public float HeightAt(float x, float z) => 0f;

            public float SlopeAt(float x, float z) => 0f;

            public void WeightsAt(float x, float z, out float grass, out float rock, out float dirt)
            {
                grass = 1f;
                rock = 0.5f;
                dirt = 0f;
            }
        }
    }
}