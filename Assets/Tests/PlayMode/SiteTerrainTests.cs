using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using Vrar.Environment;
using Vrar.Fleet;

namespace Vrar.Tests
{
    /// <summary>
    /// The site ground: seeded per site, and flat under each machine.
    ///
    /// Both halves matter for Phase 5. The seed is what makes three sites feel
    /// like three places; the pad is what lets an avatar stand at a turbine
    /// without being flung by a slope.
    /// </summary>
    public class SiteTerrainTests
    {
        private readonly List<Vector2> _turbines = new List<Vector2>
        {
            new Vector2(0f, 0f),
            new Vector2(430f, 0f),
            new Vector2(215f, 380f)
        };

        private SiteInfo Site(int seed)
        {
            return new SiteInfo { id = "site-a", name = "North Ridge", terrain_seed = seed, wind_dir = 240f };
        }

        [Test]
        public void TerrainIsSeededByTheSite()
        {
            float first = SiteTerrain.RawHeight(11, 120f, -80f);
            float other = SiteTerrain.RawHeight(23, 120f, -80f);

            Assert.That(first, Is.Not.EqualTo(other).Within(0.5f));
        }

        [Test]
        public void TheSameSeedGivesTheSameGround()
        {
            SiteInfo a = Site(11);
            SiteInfo b = Site(11);

            Assert.That(
                SiteTerrain.HeightAt(a, _turbines, 300f, 400f),
                Is.EqualTo(SiteTerrain.HeightAt(b, _turbines, 300f, 400f)).Within(1e-4f));
        }

        [Test]
        public void TheGroundIsNotAFlatPlane()
        {
            float at0 = SiteTerrain.RawHeight(11, 0f, 0f);
            float at800 = SiteTerrain.RawHeight(11, 800f, 200f);

            Assert.That(Mathf.Abs(at0 - at800), Is.GreaterThan(1f));
        }

        [Test]
        public void EveryTurbineStandsOnAFlatPad()
        {
            SiteInfo site = Site(11);

            foreach (Vector2 turbine in _turbines)
            {
                float centre = SiteTerrain.HeightAt(site, _turbines, turbine.x, turbine.y);
                float edge = SiteTerrain.HeightAt(site, _turbines,
                    turbine.x + SiteTerrain.PadRadius * 0.4f, turbine.y);

                Assert.That(Mathf.Abs(centre - edge), Is.LessThan(0.02f),
                    $"pad under {turbine} is not level");
            }
        }

        [Test]
        public void PadsAreNamedAfterNothingButTheirPosition()
        {
            SiteInfo site = Site(11);
            float first = SiteTerrain.HeightAt(site, _turbines, 210f, 0f);
            float second = SiteTerrain.HeightAt(site, _turbines, 210f, 300f);

            // Between the machines at (430,0) and (215,380) the ground rolls, so
            // the pads cannot meet: a farm is not one platform.
            Assert.That(Mathf.Abs(first - second), Is.GreaterThan(0.5f));
        }

        [Test]
        public void SpawnPointIsLevelAndClearOfTheMachine()
        {
            SiteInfo site = Site(11);
            Vector3 spawn = SiteTerrain.SpawnPoint(site, _turbines, _turbines[0]);

            float ground = SiteTerrain.HeightAt(site, _turbines, spawn.x, spawn.z);
            Assert.That(spawn.y, Is.EqualTo(ground).Within(1e-3f));
            Assert.That(Vector2.Distance(new Vector2(spawn.x, spawn.z), _turbines[0]),
                Is.GreaterThan(20f));
        }

        [Test]
        public void BuiltMeshReachesTheRotors()
        {
            GameObject terrain = SiteTerrain.Build(Site(11), _turbines, null);

            try
            {
                MeshFilter filter = terrain.GetComponent<MeshFilter>();
                Assert.That(filter, Is.Not.Null);
                Assert.That(filter.sharedMesh.vertices.Length, Is.GreaterThan(1600));
                Assert.That(terrain.GetComponent<MeshCollider>(), Is.Not.Null,
                    "the avatar must be able to stand on the ground");
                Assert.That(terrain.GetComponent<Renderer>(), Is.Not.Null,
                    "the ground must be visible, not just a collider");

                Bounds bounds = filter.sharedMesh.bounds;
                Assert.That(bounds.min.x, Is.LessThan(0f));
                Assert.That(bounds.max.x, Is.GreaterThan(430f), "the mesh must reach the far turbine");
                Assert.That(bounds.min.z, Is.LessThan(0f));
                Assert.That(bounds.max.z, Is.GreaterThan(380f), "the mesh must cover every turbine");
            }
            finally
            {
                Object.DestroyImmediate(terrain);
            }
        }

        [Test]
        public void MinimapTextureShowsTheTerrainRatherThanAFlatPlate()
        {
            SiteInfo site = Site(11);
            Vector2 center = SiteTerrain.Center(site, _turbines);
            float extent = SiteTerrain.Extent(site, _turbines);

            Texture2D map = SiteMap.Build(site, _turbines, center, extent);
            try
            {
                Assert.That(map.width, Is.GreaterThan(64));
                Assert.That(map.height, Is.EqualTo(map.width), "the terrain square must stay square");

                Color32[] pixels = map.GetPixels32();
                Assert.That(pixels.Length, Is.EqualTo(map.width * map.height));

                int varied = 0;
                for (int i = 1; i < pixels.Length; i++)
                {
                    if (pixels[i].r != pixels[0].r ||
                        pixels[i].g != pixels[0].g ||
                        pixels[i].b != pixels[0].b)
                    {
                        varied++;
                    }
                }

                Assert.That(varied, Is.GreaterThan(pixels.Length / 10),
                    "the map must show ground, canopy and shading, not one flat colour");
                Assert.That(pixels[0].a, Is.EqualTo(255), "the map must be opaque");
            }
            finally
            {
                Object.DestroyImmediate(map);
            }
        }

        [Test]
        public void MinimapPlacesTreesAtTheirWorldCoordinates()
        {
            SiteInfo site = Site(11);
            Vector2 center = SiteTerrain.Center(site, _turbines);
            float extent = SiteTerrain.Extent(site, _turbines);
            var tree = new Vector3(center.x + extent * 0.25f, 0f, center.y + extent * 0.25f);
            Texture2D ground = SiteMap.Build(site, _turbines, center, extent);
            Texture2D wooded = SiteMap.Build(site, _turbines, center, extent, new[] { tree });
            try
            {
                int x = Mathf.FloorToInt((tree.x - (center.x - extent)) / (extent * 2f) * ground.width);
                int y = Mathf.FloorToInt((tree.z - (center.y - extent)) / (extent * 2f) * ground.height);
                Assert.That(wooded.GetPixel(x, y), Is.Not.EqualTo(ground.GetPixel(x, y)));
                Assert.That(wooded.GetPixel(x, ground.height - 1 - y), Is.EqualTo(ground.GetPixel(x, ground.height - 1 - y)));
            }
            finally
            {
                Object.DestroyImmediate(ground);
                Object.DestroyImmediate(wooded);
            }
        }
    }
}
