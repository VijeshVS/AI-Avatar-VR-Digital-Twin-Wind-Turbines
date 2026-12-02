using System.Collections.Generic;
using UnityEngine;
using Vrar.Fleet;

namespace Vrar.Environment
{
    /// <summary>
    /// Bakes a top-down, satellite-style image of a site's generated terrain.
    ///
    /// The minimap used to be a flat plate with a handful of dots on it. This
    /// samples the same height and layer functions the terrain mesh is built
    /// from, shades the slopes from a north-west sun, and tints the grass with
    /// the same fbm noise that decides where the conifers grow, so the map shows
    /// the place the operator is standing in rather than a schematic.
    ///
    /// One texture per site, built once when the panel first draws.
    /// </summary>
    public static class SiteMap
    {
        /// <summary>
        /// Pixels per side. The map is drawn at roughly 380 px, so 448 keeps the
        /// ridges crisp without making the one-off bake noticeable.
        /// </summary>
        private const int Resolution = 448;

        /// <summary>
        /// Render the terrain square into an RGBA texture.
        /// </summary>
        /// <param name="center">World x/z centre of the terrain square.</param>
        /// <param name="extent">Half the side of the terrain square, in metres.</param>
        public static Texture2D Build(SiteInfo site, IReadOnlyList<Vector2> turbines,
            Vector2 center, float extent)
        {
            int n = Resolution;
            extent = Mathf.Max(60f, extent);
            float cell = extent * 2f / n;

            // Row zero is the visual bottom of the texture (Unity's v = 0), which
            // is -z here: the minimap reads north-up, with +z at the top.
            var heights = new float[n * n];
            float minHeight = float.MaxValue;
            float maxHeight = float.MinValue;
            for (int y = 0; y < n; y++)
            {
                float z = center.y - extent + (y + 0.5f) * cell;
                for (int x = 0; x < n; x++)
                {
                    float wx = center.x - extent + (x + 0.5f) * cell;
                    float height = SiteTerrain.HeightAt(site, turbines, wx, z);
                    heights[y * n + x] = height;
                    minHeight = Mathf.Min(minHeight, height);
                    maxHeight = Mathf.Max(maxHeight, height);
                }
            }

            float heightRange = Mathf.Max(1f, maxHeight - minHeight);

            var pixels = new Color32[n * n];
            var light = new Vector3(-0.55f, 0.75f, -0.36f).normalized;

            for (int y = 0; y < n; y++)
            {
                float z = center.y - extent + (y + 0.5f) * cell;
                for (int x = 0; x < n; x++)
                {
                    float wx = center.x - extent + (x + 0.5f) * cell;
                    int index = y * n + x;

                    int left = y * n + Mathf.Max(0, x - 1);
                    int right = y * n + Mathf.Min(n - 1, x + 1);
                    int down = Mathf.Max(0, y - 1) * n + x;
                    int up = Mathf.Min(n - 1, y + 1) * n + x;

                    // Rows run south to north, so the up sample is the larger z.
                    float dx = (heights[right] - heights[left]) / (2f * cell);
                    float dz = (heights[up] - heights[down]) / (2f * cell);
                    float slope = Mathf.Sqrt(dx * dx + dz * dz);

                    var normal = new Vector3(-dx, 1f, -dz).normalized;
                    float shade = Mathf.Lerp(0.35f, 1.35f,
                        Mathf.Clamp01(Vector3.Dot(normal, light)));

                    float pad = SiteTerrain.NearestPadDistance(turbines, wx, z);
                    float rock = Mathf.InverseLerp(0.24f, 0.58f, slope);
                    float bare = Mathf.InverseLerp(SiteTerrain.PadRadius * 1.4f,
                        SiteTerrain.PadRadius * 0.82f, pad);
                    float dirt = Mathf.Clamp01(bare - rock * 0.6f);
                    float grass = Mathf.Clamp01(1f - rock - dirt);

                    // Normalise the elevation so the ridge reads even when the
                    // site only rolls a few metres.
                    float elevation = Mathf.Clamp01((heights[index] - minHeight) / heightRange);
                    Color grassColour = elevation < 0.5f
                        ? Color.Lerp(new Color(0.17f, 0.26f, 0.12f),
                            new Color(0.30f, 0.38f, 0.18f), elevation * 2f)
                        : Color.Lerp(new Color(0.30f, 0.38f, 0.18f),
                            new Color(0.44f, 0.45f, 0.28f), (elevation - 0.5f) * 2f);

                    Color colour = grassColour * grass
                                   + new Color(0.47f, 0.46f, 0.43f) * rock
                                   + new Color(0.42f, 0.36f, 0.26f) * dirt;

                    // Pale meadow patches break up the uniform green the way
                    // pasture does from the air.
                    float meadow = Mathf.Clamp01(
                        (SiteTerrain.Fbm(wx * 0.0042f - 8.7f, z * 0.0042f + 3.2f, 2) - 0.46f) * 3f);
                    colour = Color.Lerp(colour, new Color(0.43f, 0.47f, 0.24f),
                        meadow * 0.32f * grass);

                    // Darker patches where the conifer scatter would accept a
                    // tree: same grass/slope rule, different noise offset.
                    float forest = SiteTerrain.Fbm(wx * 0.0075f + 11.3f, z * 0.0075f - 6.1f, 3);
                    float canopy = Mathf.Clamp01((forest - 0.48f) * 4f)
                                   * grass
                                   * (1f - Mathf.InverseLerp(0.22f, 0.42f, slope))
                                   * Mathf.InverseLerp(SiteTerrain.PadRadius * 0.9f,
                                       SiteTerrain.PadRadius * 1.6f, pad);
                    colour = Color.Lerp(colour, new Color(0.11f, 0.19f, 0.10f), canopy * 0.8f);

                    // The flattened foundation pads read as sandy clearings.
                    float clearing = 1f - Mathf.InverseLerp(SiteTerrain.PadRadius * 0.7f,
                        SiteTerrain.PadRadius * 1.5f, pad);
                    colour = Color.Lerp(colour, new Color(0.48f, 0.42f, 0.31f), clearing * 0.55f);

                    float grain = 0.93f + 0.14f * SiteTerrain.ValueNoise(wx * 0.75f, z * 0.75f);
                    colour *= shade * grain;
                    colour.a = 1f;
                    pixels[index] = colour;
                }
            }

            var texture = new Texture2D(n, n, TextureFormat.RGBA32, false)
            {
                name = "SiteMap",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            texture.SetPixels32(pixels);
            texture.Apply(false, false);
            return texture;
        }
    }
}
