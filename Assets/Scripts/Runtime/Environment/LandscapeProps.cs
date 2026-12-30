using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Vrar.Environment
{
    /// <summary>
    /// Procedural vegetation and boulders, batched into a few combined meshes.
    ///
    /// Deliberately procedural rather than downloaded: a thousand imported tree
    /// models would blow the pilot's asset budget. A few shared conifer meshes
    /// give the treeline irregular silhouettes while keeping the batched renderer.
    ///
    /// Placement is rejection sampling against the terrain's own height, slope and
    /// layer-weight functions, so nothing floats, nothing grows on a cliff, and
    /// nothing stands on the turbine's foundation pad.
    /// </summary>
    public static class LandscapeProps
    {
        /// <summary>Emits one prop's mesh parts into shared batches.</summary>
        public delegate void ShapeBuilder(Batches batches, Vector3 position, float scale, float rotation);

        /// <summary>
        /// Parts bucketed by material. CombineInstance cannot carry a per-part
        /// material, so a prop with two materials is split into two combined
        /// meshes rather than being flattened to one.
        /// </summary>
        public sealed class Batches
        {
            public readonly List<CombineInstance> Primary = new List<CombineInstance>();
            public readonly List<CombineInstance> Secondary = new List<CombineInstance>();

            /// <summary>
            /// Collision-only parts: the trunk of a tree, the body of a boulder.
            /// Kept apart from the rendered batches because a collider needs no
            /// material and can use a cheaper proxy mesh than the silhouette.
            /// </summary>
            public readonly List<CombineInstance> Solid = new List<CombineInstance>();

            public void Add(PrimitiveType type, Matrix4x4 matrix, bool secondary = false)
            {
                Add(GetMesh(type), matrix, secondary);
            }

            public void Add(Mesh mesh, Matrix4x4 matrix, bool secondary = false)
            {
                if (mesh == null)
                {
                    return;
                }

                var instance = new CombineInstance
                {
                    mesh = mesh,
                    transform = matrix,
                    subMeshIndex = 0
                };

                (secondary ? Secondary : Primary).Add(instance);
            }

            /// <summary>Add a part that exists only to be walked into.</summary>
            public void AddSolid(PrimitiveType type, Matrix4x4 matrix)
            {
                Mesh mesh = GetMesh(type);
                if (mesh == null)
                {
                    return;
                }

                Solid.Add(new CombineInstance
                {
                    mesh = mesh,
                    transform = matrix,
                    subMeshIndex = 0
                });
            }
        }

        private const float Seed = 20261016f;
        private const float ViewpointClearRadius = 70f;
        private const float PropExtent = 1150f;
        private const int ConiferCount = 700;
        private const int BoulderCount = 260;

        /// <summary>
        /// Rejection sampling that has to clear terrain, clearances, density falloff
        /// and prop spacing will accept far fewer than one in every attempt, so every
        /// pass gets several attempts per prop it wants to place. Without the
        /// multiplier, adding the spacing test would silently thin the treeline.
        /// </summary>
        private const int AttemptsPerProp = 6;

        /// <summary>
        /// Gap forced between two neighbouring footprints, as a fraction of the
        /// distance that would just touch. Above one so crowns do not brush, which
        /// is what makes the treeline read as separate trees.
        /// </summary>
        private const float SpacingFactor = 1.05f;

        /// <param name="site">World origin: the foundation pad, kept clear.</param>
        /// <param name="viewpoint">
        /// Where the camera stands. Cleared as well, or a 20 m conifer two metres
        /// from the lens fills the frame and swallows the machine it is there to
        /// give scale to.
        /// </param>
        /// <param name="clearance">
        /// Radius around <paramref name="site"/> kept free of props. The PoC frames
        /// one machine from far away and wants a large apron; a site world drops
        /// the operator just outside the pad and wants the treeline close enough to
        /// read, so it passes something much tighter.
        /// </param>
        public static GameObject Build(Material foliage, Material bark, Material rock,
            Vector3 site, Vector3 viewpoint, IGroundQuery ground = null,
            System.Func<Vector3, bool> keepClear = null, float extent = PropExtent,
            int conifers = ConiferCount, int boulders = BoulderCount, float clearance = 240f,
            IReadOnlyList<Vector3> belts = null, int beltTrees = 0, float beltExtent = 620f)
        {
            var holder = new GameObject("Landscape");
            ground ??= MvpGround.Instance;

            // Both passes report into the same field, so the boulder pass also knows
            // where the conifers went and cannot bury one in a rock.
            ObstacleField.Clear();

            var foliageBatches = new Batches();
            var rockBatches = new Batches();

            if (foliage != null || bark != null)
            {
                Scatter(foliageBatches, conifers, BuildConifer, WantsTree, clearance,
                    site, viewpoint, ground, keepClear, extent, ConiferFootprint, (int)Seed);

                // A site is kilometres long and the main scatter is centred on the
                // machine the operator lands beside. Without these belts the far
                // machines stand in bare ground because no tree was ever sampled
                // within a kilometre of them.
                if (belts != null && beltTrees > 0)
                {
                    for (int i = 0; i < belts.Count; i++)
                    {
                        Scatter(foliageBatches, beltTrees, BuildConifer, WantsTree, clearance,
                            belts[i], viewpoint, ground, keepClear, beltExtent, ConiferFootprint,
                            (int)Seed + 97 + i * 53);
                    }
                }
            }

            if (rock != null)
            {
                // A different seed per pass. Sharing one made every pass draw the
                // same candidate sequence, so boulders were only ever tested at
                // positions the conifers had already tried.
                Scatter(rockBatches, boulders, BuildBoulder, WantsBoulder,
                    clearance * 0.8f, site, viewpoint, ground, keepClear, extent,
                    BoulderFootprint, (int)Seed + 1);
            }

            Emit(holder.transform, foliage, foliageBatches.Primary, "foliage");
            if (bark != null)
            {
                Emit(holder.transform, bark, foliageBatches.Secondary, "bark");
            }

            Emit(holder.transform, rock, rockBatches.Primary, "boulder");

            // Trees and boulders are solid. The collision mesh is separate from
            // the rendered one: it is one static MeshCollider per prop type, made
            // of cheap trunk/box proxies, so a thousand props cost two colliders
            // rather than a thousand GameObjects.
            EmitSolid(holder.transform, foliageBatches.Solid, "trunk_colliders");
            EmitSolid(holder.transform, rockBatches.Solid, "boulder_colliders");

            var footprints = holder.AddComponent<LandscapeFootprints>();
            footprints.Capture();

            return holder;
        }

        /// <summary>
        /// Ground footprint of the widest lower branch whorl.
        /// </summary>
        private static float ConiferFootprint(float scale) => 4.5f * scale;

        /// <summary>Ground footprint of a boulder, the widest axis of the squashed sphere.</summary>
        private static float BoulderFootprint(float scale) => 0.6f * scale;

        /// <summary>
        /// Rejection-sample positions, then emit combined meshes. One draw call
        /// per material per prop type rather than one per prop.
        /// </summary>
        private static void Scatter(Batches batches, int count,
            ShapeBuilder shape, System.Func<float, float, float, bool> wants, float siteClear,
            Vector3 site, Vector3 viewpoint, IGroundQuery ground,
            System.Func<Vector3, bool> keepClear, float extent,
            System.Func<float, float> footprint, int seed)
        {
            var random = new System.Random(seed);
            var nearby = new List<int>(16);

            for (int i = 0; i < count; i++)
            {
                for (int attempt = 0; attempt < AttemptsPerProp; attempt++)
                {
                    float x = site.x + (float)(random.NextDouble() * 2.0 - 1.0) * extent;
                    float z = site.z + (float)(random.NextDouble() * 2.0 - 1.0) * extent;
                    float distance = Mathf.Sqrt((x - site.x) * (x - site.x) + (z - site.z) * (z - site.z));

                    // Keep the foundation pad and its apron clear.
                    if (distance < siteClear)
                    {
                        continue;
                    }

                    float fromViewpoint = (x - viewpoint.x) * (x - viewpoint.x) +
                                          (z - viewpoint.z) * (z - viewpoint.z);
                    if (fromViewpoint < ViewpointClearRadius * ViewpointClearRadius)
                    {
                        continue;
                    }

                    // The caller owns the things that are not ours: turbine pads,
                    // service roads, the operator's spawn.
                    if (keepClear != null && !keepClear(new Vector3(x, 0f, z)))
                    {
                        continue;
                    }

                    float y = ground.HeightAt(x, z);
                    float slope = ground.SlopeAt(x, z);
                    ground.WeightsAt(x, z, out float grass, out float rockWeight, out _);

                    if (!wants(grass, rockWeight, slope))
                    {
                        continue;
                    }

                    // Thin with distance so the near field reads dense and the horizon
                    // sparse, which is how a real treeline falls away.
                    float density = Mathf.Lerp(1f, 0.30f, Mathf.InverseLerp(300f, extent, distance));
                    if (random.NextDouble() > density)
                    {
                        continue;
                    }

                    var position = new Vector3(x, y - 0.5f, z);
                    float scale = Mathf.Lerp(0.55f, 0.95f, (float)random.NextDouble());
                    float rotation = (float)random.NextDouble() * 360f;

                    // The spacing test needs the final scale, which is only known
                    // after the density roll, so it cannot be folded into the loop
                    // conditions above.
                    float radius = footprint(scale);
                    if (ObstacleField.Query(position, radius, nearby))
                    {
                        bool blocked = false;
                        for (int h = 0; h < nearby.Count; h++)
                        {
                            float reach = (radius + ObstacleField.Radius(nearby[h])) * SpacingFactor;
                            float dx = position.x - ObstacleField.Position(nearby[h]).x;
                            float dz = position.z - ObstacleField.Position(nearby[h]).z;
                            if (dx * dx + dz * dz < reach * reach)
                            {
                                blocked = true;
                                break;
                            }
                        }

                        if (blocked)
                        {
                            continue;
                        }
                    }

                    ObstacleField.Add(position, radius);
                    shape(batches, position, scale, rotation);
                    break;
                }
            }
        }

        private static void Emit(Transform parent, Material material, List<CombineInstance> parts, string suffix)
        {
            if (material == null || parts.Count == 0)
            {
                return;
            }

            Mesh combined = Combine(parts, material.name + "_" + suffix);

            var go = new GameObject(material.name + "_" + suffix);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = combined;
            go.AddComponent<MeshRenderer>().sharedMaterial = material;
        }

        /// <summary>
        /// Emit one static collider from the collision-only parts. No renderer: the
        /// player walks into the trunk or boulder, not into a second copy of it.
        /// </summary>
        private static void EmitSolid(Transform parent, List<CombineInstance> parts, string name)
        {
            if (parts.Count == 0)
            {
                return;
            }

            Mesh combined = Combine(parts, name);

            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = combined;
            go.AddComponent<MeshCollider>().sharedMesh = combined;
        }

        /// <summary>Merge parts into one mesh, wide enough for the whole batch.</summary>
        private static Mesh Combine(List<CombineInstance> parts, string name)
        {
            var combined = new Mesh { name = name };

            // Wide enough for the whole treeline in one index format. CombineMeshes
            // merges into the target mesh's format, and a fresh Mesh defaults to
            // UInt16, which caps the batch at 65535 vertices and throws.
            int vertices = 0;
            for (int i = 0; i < parts.Count; i++)
            {
                if (parts[i].mesh != null)
                {
                    vertices += parts[i].mesh.vertexCount;
                }
            }

            combined.indexFormat = vertices > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            combined.CombineMeshes(parts.ToArray(), true, true);
            combined.RecalculateBounds();
            return combined;
        }

        private static bool WantsTree(float grass, float rockWeight, float slope)
        {
            return grass > 0.45f && slope < 0.34f;
        }

        private static bool WantsBoulder(float grass, float rockWeight, float slope)
        {
            return rockWeight > 0.16f || slope > 0.26f;
        }

        private static readonly Mesh[] Crowns = new Mesh[4];

        private static void BuildConifer(Batches batches, Vector3 position, float scale, float rotation)
        {
            int variant = Mathf.FloorToInt(rotation) % Crowns.Length;
            Mesh crown = Crowns[variant];
            if (crown == null)
            {
                crown = Crowns[variant] = BuildCrown(variant);
            }

            var matrix = Matrix4x4.TRS(position, Quaternion.Euler(0f, rotation, 0f), Vector3.one * scale);
            Matrix4x4 trunk = matrix *
                Matrix4x4.TRS(new Vector3(0f, 4.5f, 0f), Quaternion.identity, new Vector3(0.72f, 4.5f, 0.72f));
            batches.Add(PrimitiveType.Cylinder, trunk, secondary: true);
            batches.AddSolid(PrimitiveType.Cube, matrix *
                Matrix4x4.TRS(new Vector3(0f, 4.5f, 0f), Quaternion.identity, new Vector3(0.72f, 9f, 0.72f)));
            batches.Add(crown, matrix);
        }

        private static Mesh BuildCrown(int variant)
        {
            const int sides = 16;
            const int whorls = 7;
            var random = new System.Random(1531 + variant * 23);
            var vertices = new List<Vector3>(whorls * sides * 3);
            var triangles = new List<int>(whorls * sides * 12);

            for (int whorl = 0; whorl < whorls; whorl++)
            {
                int start = vertices.Count;
                float baseHeight = 7.0f + whorl * (2.28f + variant * 0.09f);
                float radius = 4.45f * (1f - whorl / (whorls + 0.12f));
                float spin = (float)random.NextDouble() * Mathf.PI;
                var centre = new Vector3(0.05f * whorl, baseHeight, -0.045f * whorl);
                for (int ring = 0; ring < 3; ring++)
                {
                    for (int side = 0; side < sides; side++)
                    {
                        float angle = spin + side * (2f * Mathf.PI / sides);
                        float branch = side % 2 == 0 ? 0.98f : 0.65f;
                        float irregularity = 0.83f + (float)random.NextDouble() * 0.17f;
                        float spread = radius * (ring == 1 ? branch * irregularity : ring == 0 ? 0.24f : 0.045f);
                        float y = ring == 0 ? -0.44f : ring == 1
                            ? 0.06f + (float)random.NextDouble() * 0.72f : 4.6f - whorl * 0.10f;

                        vertices.Add(centre + new Vector3(Mathf.Cos(angle) * spread, y, Mathf.Sin(angle) * spread));

                        if (ring < 2)
                        {
                            int index = start + ring * sides + side;
                            int next = start + ring * sides + (side + 1) % sides;
                            triangles.Add(index);
                            triangles.Add(index + sides);
                            triangles.Add(next);
                            triangles.Add(next);
                            triangles.Add(index + sides);
                            triangles.Add(next + sides);
                        }
                    }
                }
            }

            var mesh = new Mesh { name = $"Fir crown {variant + 1}" };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            return mesh;
        }

        /// <summary>A boulder: a stretched, tilted low-poly sphere.</summary>
        private static void BuildBoulder(Batches batches, Vector3 position, float scale, float rotation)
        {
            var matrix = Matrix4x4.TRS(
                position,
                Quaternion.Euler(rotation * 0.13f % 40f - 20f, rotation, rotation * 0.07f % 30f - 15f),
                new Vector3(scale, scale * 0.72f, scale * 1.15f));

            Matrix4x4 body = matrix *
                Matrix4x4.TRS(new Vector3(0f, 0.35f * scale, 0f), Quaternion.identity, Vector3.one);
            batches.Add(PrimitiveType.Sphere, body);

            // A box the size of the sphere's bounds: the boulder is squat and
            // rounded, and a box is a far cheaper collider than 500-vertex sphere
            // triangles for something the player only has to bump into.
            batches.AddSolid(PrimitiveType.Cube, body);
        }

        private static readonly Dictionary<PrimitiveType, Mesh> MeshCache = new Dictionary<PrimitiveType, Mesh>();

        /// <summary>
        /// GetPrimitiveMesh, not CreatePrimitive: no collider and no GameObject per
        /// part. Creating thousands of throwaway objects and destroying them again
        /// is the single easiest way to make scene generation take minutes.
        /// </summary>
        private static Mesh GetMesh(PrimitiveType type)
        {
            if (MeshCache.TryGetValue(type, out Mesh cached) && cached != null)
            {
                return cached;
            }

            var temporary = GameObject.CreatePrimitive(type);
            Mesh mesh = temporary.GetComponent<MeshFilter>().sharedMesh;
            if (Application.isPlaying)
            {
                Object.Destroy(temporary);
            }
            else
            {
                Object.DestroyImmediate(temporary);
            }

            MeshCache[type] = mesh;
            return mesh;
        }
    }
}