using System.Collections.Generic;
using UnityEngine;
using Vrar.Fleet;

namespace Vrar.Environment
{
    /// <summary>
    /// The ground one site stands on, generated from its <c>terrain_seed</c>.
    ///
    /// Terrain is a pure function of world position again — the same rule the
    /// single-machine landscape uses — but here the shape is anchored to the site:
    /// a rolling ridge field seeded per site, and a flattened pad under each
    /// turbine so the machine stands on level ground the way a real foundation
    /// would. Both are what a teleport needs: the pad is safe to land on, and
    /// everything around it can be different at every site.
    ///
    /// The mesh is sampled from <see cref="HeightAt"/>, so the collider and the
    /// camera can never disagree about where the ground is.
    /// </summary>
    public static class SiteTerrain
    {
        public const float PadRadius = 34f;
        private const float PadBlendWidth = 22f;
        private const float SiteMargin = 320f;

        /// <summary>
        /// Ground samples per side. A site can be three kilometres across, so this
        /// is the resolution the ground is seen at: the PoC used 224 over 2.8 km,
        /// which is the same order. Below ~190 the ridges read as folded cardboard
        /// once the grass and props are standing on them.
        /// </summary>
        private const int GridResolution = 193;
        private const float Amplitude = 26f;
        private const float TerrainScale = 210f;
        private const float SlopeEpsilon = 6f;
        private const float OcclusionRadius = 26f;

        /// <summary>Height of the ground at a world position.</summary>
        public static float HeightAt(SiteInfo site, IReadOnlyList<Vector2> turbinePositions, float x, float z)
        {
            float seed = site != null ? site.terrain_seed : 0f;
            float baseHeight = BaseHeight(seed, x, z);

            if (turbinePositions == null)
            {
                return baseHeight;
            }

            // Each pad flattens to the natural height under its own turbine: two
            // machines on different ground should not meet on one platform, and a
            // flat height chosen by a designer is an invitation to disagree with
            // the terrain the pad is cut into.
            float blended = baseHeight;
            for (int i = 0; i < turbinePositions.Count; i++)
            {
                Vector2 turbine = turbinePositions[i];
                float dx = x - turbine.x;
                float dz = z - turbine.y;
                float distance = Mathf.Sqrt(dx * dx + dz * dz);
                if (distance >= PadRadius + PadBlendWidth)
                {
                    continue;
                }

                float pad = BaseHeight(seed, turbine.x, turbine.y);
                // InverseLerp first, then SmoothStep: passing a distance straight
                // into Mathf.SmoothStep clamps at the lower bound and silently
                // flattens every point beyond the blend to a wild inverted weight.
                float weight = 1f - Mathf.SmoothStep(0f, 1f,
                    Mathf.InverseLerp(PadRadius, PadRadius + PadBlendWidth, distance));
                blended = baseHeight + (pad - baseHeight) * weight;
            }

            return blended;
        }

        /// <summary>The seeded field with no pads cut into it, for sight lines and tests.</summary>
        public static float RawHeight(float seed, float x, float z)
        {
            return BaseHeight(seed, x, z);
        }

        /// <summary>Ground slope at a point: 0 flat, 1 vertical-ish.</summary>
        public static float SlopeAt(SiteInfo site, IReadOnlyList<Vector2> turbinePositions, float x, float z)
        {
            float dx = HeightAt(site, turbinePositions, x + SlopeEpsilon, z)
                       - HeightAt(site, turbinePositions, x - SlopeEpsilon, z);
            float dz = HeightAt(site, turbinePositions, x, z + SlopeEpsilon)
                       - HeightAt(site, turbinePositions, x, z - SlopeEpsilon);
            return Mathf.Sqrt(dx * dx + dz * dz) / (2f * SlopeEpsilon);
        }

        /// <summary>
        /// Layer weights at a point, in the order the terrain shader expects:
        /// grass, rock, dirt. Rock takes the steep and the high ground, dirt rings
        /// each foundation pad, grass covers the rest.
        /// </summary>
        public static void WeightsAt(SiteInfo site, IReadOnlyList<Vector2> turbinePositions,
            float x, float z, out float grass, out float rock, out float dirt)
        {
            float height = HeightAt(site, turbinePositions, x, z);
            float slope = SlopeAt(site, turbinePositions, x, z);

            float steep = Mathf.InverseLerp(0.24f, 0.58f, slope);
            float alpine = Mathf.InverseLerp(Amplitude * 0.72f, Amplitude, height);
            rock = Mathf.Clamp01(Mathf.Max(steep, alpine));

            float padDistance = NearestPadDistance(turbinePositions, x, z);
            float bare = Mathf.InverseLerp(PadRadius * 1.4f, PadRadius * 0.82f, padDistance);
            dirt = Mathf.Clamp01(bare - rock * 0.6f);

            grass = Mathf.Clamp01(1f - rock - dirt);
        }

        /// <summary>Distance to the closest flattened pad, or a large number with none.</summary>
        public static float NearestPadDistance(IReadOnlyList<Vector2> turbinePositions, float x, float z)
        {
            if (turbinePositions == null || turbinePositions.Count == 0)
            {
                return float.MaxValue;
            }

            float nearest = float.MaxValue;
            for (int i = 0; i < turbinePositions.Count; i++)
            {
                float dx = x - turbinePositions[i].x;
                float dz = z - turbinePositions[i].y;
                nearest = Mathf.Min(nearest, Mathf.Sqrt(dx * dx + dz * dz));
            }

            return nearest;
        }

        /// <summary>
        /// Cheap baked ambient occlusion: ground sitting below its neighbourhood is
        /// in a hollow and is darkened. Shared with the PoC's terrain so the two
        /// landscapes shade the same way.
        /// </summary>
        public static float OcclusionAt(SiteInfo site, IReadOnlyList<Vector2> turbinePositions,
            float x, float z, float height)
        {
            float average = 0f;
            for (int i = 0; i < 4; i++)
            {
                float angle = i * Mathf.PI * 0.5f;
                average += HeightAt(site, turbinePositions,
                    x + Mathf.Cos(angle) * OcclusionRadius, z + Mathf.Sin(angle) * OcclusionRadius);
            }

            average *= 0.25f;

            float relative = height - average;
            float occlusion = Mathf.Clamp01(0.5f - relative * 0.06f);
            return Mathf.Lerp(0.55f, 1f, occlusion);
        }

        private static float BaseHeight(float seed, float x, float z)
        {
            float sx = x / TerrainScale + seed * 0.037f;
            float sz = z / TerrainScale - seed * 0.021f;

            float rolling = Fbm(sx, sz, 4);
            float ridge = 1f - Mathf.Abs(Fbm(sx * 2.1f + 5.3f, sz * 2.1f - 3.9f, 3) * 2f - 1f);
            return (rolling * 0.75f + ridge * 0.25f) * Amplitude;
        }

        /// <summary>World-space extent of the site, centred on the machines.</summary>
        public static Vector2 Center(SiteInfo site, IReadOnlyList<Vector2> turbinePositions)
        {
            Vector2 center = Vector2.zero;
            if (turbinePositions == null || turbinePositions.Count == 0)
            {
                return center;
            }

            foreach (Vector2 position in turbinePositions)
            {
                center += position;
            }

            return center / turbinePositions.Count;
        }

        public static float Extent(SiteInfo site, IReadOnlyList<Vector2> turbinePositions, float margin = SiteMargin)
        {
            Vector2 center = Center(site, turbinePositions);
            float extent = 400f;
            if (turbinePositions != null)
            {
                foreach (Vector2 position in turbinePositions)
                {
                    extent = Mathf.Max(extent,
                        Mathf.Max(Mathf.Abs(position.x - center.x), Mathf.Abs(position.y - center.y)));
                }
            }

            return extent + margin;
        }

        /// <summary>
        /// The direction the operator stands from a machine, chosen so the machine
        /// is seen against the blue half of the landscape HDRI. The HDRI's sun sits
        /// behind yaw ~140°, where the sky washes out to white; a camera looking
        /// back along yaw 300° has that sun behind it, so the machine is front-lit
        /// and the sky in shot is the blue part. Spawn and teleport share it, so
        /// "go to" never turns the view into the glare.
        /// </summary>
        public static readonly Vector2 ViewBearing = new Vector2(0.985f, -0.174f);

        /// <summary>
        /// A spawn point for the avatar: on a pad, clear of the machine.
        /// </summary>
        public static Vector3 SpawnPoint(SiteInfo site, IReadOnlyList<Vector2> turbinePositions, Vector2 first)
        {
            // Far enough back to frame the whole machine — a 140 m rotor does not
            // fit in a 60° view from 46 m, and the PoC's establishing shot is a
            // field-and-turbine composition, not a close-up of a tower.
            Vector2 point = first + ViewBearing * 165f;
            return new Vector3(point.x, HeightAt(site, turbinePositions, point.x, point.y), point.y);
        }

        /// <summary>
        /// Build the terrain mesh for a site. Returns the GameObject; the material
        /// comes from the caller because only the Editor can reach the asset
        /// database at build time.
        /// </summary>
        public static GameObject Build(
            SiteInfo site, IReadOnlyList<Vector2> turbinePositions, Material material, Transform parent = null)
        {
            Vector2 center = Center(site, turbinePositions);
            float extent = Extent(site, turbinePositions);
            float cell = extent * 2f / GridResolution;

            int vertices = GridResolution + 1;
            var positions = new Vector3[vertices * vertices];
            var normals = new Vector3[vertices * vertices];
            var colors = new Color[vertices * vertices];
            var indices = new int[GridResolution * GridResolution * 6];

            for (int gz = 0; gz < vertices; gz++)
            {
                for (int gx = 0; gx < vertices; gx++)
                {
                    float x = center.x - extent + gx * cell;
                    float z = center.y - extent + gz * cell;
                    float height = HeightAt(site, turbinePositions, x, z);

                    int index = gz * vertices + gx;
                    positions[index] = new Vector3(x, height, z);

                    float dx = HeightAt(site, turbinePositions, x + cell, z)
                               - HeightAt(site, turbinePositions, x - cell, z);
                    float dz = HeightAt(site, turbinePositions, x, z + cell)
                               - HeightAt(site, turbinePositions, x, z - cell);
                    normals[index] = new Vector3(-dx, 2f * cell, -dz).normalized;

                    // Rock on the ridges, dirt on the pads, grass between: the
                    // vertex-colour layer weights, same scheme as the terrain shader.
                    WeightsAt(site, turbinePositions, x, z, out float grass, out float rock, out float dirt);
                    // Alpha carries baked ambient occlusion; the site shader reads it
                    // exactly as the PoC terrain does.
                    float occlusion = OcclusionAt(site, turbinePositions, x, z, height);
                    colors[index] = new Color(grass, rock, dirt, occlusion);
                }
            }

            int triangle = 0;
            for (int gz = 0; gz < GridResolution; gz++)
            {
                for (int gx = 0; gx < GridResolution; gx++)
                {
                    int i = gz * vertices + gx;
                    int right = i + 1;
                    int up = i + vertices;
                    int upRight = up + 1;

                    // Wound so the face points up, matching the wind direction of
                    // no convention at all: this is just the counter-clockwise way.
                    indices[triangle++] = i;
                    indices[triangle++] = up;
                    indices[triangle++] = right;
                    indices[triangle++] = right;
                    indices[triangle++] = up;
                    indices[triangle++] = upRight;
                }
            }

            var mesh = new Mesh { name = "SiteTerrain" };
            mesh.indexFormat = vertices * vertices > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
            mesh.vertices = positions;
            mesh.normals = normals;
            mesh.colors = colors;
            mesh.SetTriangles(indices, 0);
            mesh.RecalculateBounds();

            var holder = new GameObject("SiteTerrain");
            if (parent != null)
            {
                holder.transform.SetParent(parent, false);
            }

            var filter = holder.AddComponent<MeshFilter>();
            filter.sharedMesh = mesh;

            var renderer = holder.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material != null ? material : DefaultMaterial();

            // The avatar walks on it: without a collider the character controller
            // would fall through the world and the pad would be decorative.
            holder.AddComponent<MeshCollider>().sharedMesh = mesh;

            return holder;
        }

        /// <summary>Deterministic value noise, shared with the site shape.</summary>
        public static float Fbm(float x, float y, int octaves)
        {
            float total = 0f;
            float amplitude = 0.5f;
            float frequency = 1f;
            for (int i = 0; i < octaves; i++)
            {
                total += ValueNoise(x * frequency, y * frequency) * amplitude;
                frequency *= 2.03f;
                amplitude *= 0.5f;
            }

            return total;
        }

        public static float ValueNoise(float x, float y)
        {
            int xi = Mathf.FloorToInt(x);
            int yi = Mathf.FloorToInt(y);
            float xf = x - xi;
            float yf = y - yi;

            float u = xf * xf * xf * (xf * (xf * 6f - 15f) + 10f);
            float v = yf * yf * yf * (yf * (yf * 6f - 15f) + 10f);

            float a = Hash(xi, yi);
            float b = Hash(xi + 1, yi);
            float c = Hash(xi, yi + 1);
            float d = Hash(xi + 1, yi + 1);

            return Mathf.Lerp(Mathf.Lerp(a, b, u), Mathf.Lerp(c, d, u), v);
        }

        private static float Hash(int x, int y)
        {
            unchecked
            {
                int h = x * 374761393 + y * 668265263;
                h = (h ^ (h >> 13)) * 1274126177;
                return ((h ^ (h >> 16)) & 0x7fffffff) / (float)0x7fffffff;
            }
        }

        private static Material DefaultMaterial()
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit")
                             ?? Shader.Find("Standard")
                             ?? Shader.Find("Sprites/Default");
            var material = new Material(shader) { name = "SiteTerrain" };
            if (material.HasProperty("_BaseColor"))
            {
                material.SetColor("_BaseColor", new Color(0.29f, 0.34f, 0.25f));
            }

            if (material.HasProperty("_Smoothness"))
            {
                material.SetFloat("_Smoothness", 0.05f);
            }

            return material;
        }
    }
}