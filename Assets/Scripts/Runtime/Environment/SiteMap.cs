using System.Collections.Generic;
using UnityEngine;
using Vrar.Fleet;

namespace Vrar.Environment
{
    /// <summary>
    /// Bakes an aerial-style map using the site's terrain and planted trees.
    /// </summary>
    public static class SiteMap
    {
        /// <summary>
        /// Pixels per side. Keeping this above the rendered map size keeps
        /// contours, pads and grid lines crisp across high-DPI displays.
        /// </summary>
        private const int Resolution = 512;

        /// <summary>
        /// Render the terrain square into an opaque RGBA texture.
        /// </summary>
        /// <param name="center">World x/z centre of the terrain square.</param>
        /// <param name="extent">Half the side of the terrain square, in metres.</param>
        public static Texture2D Build(SiteInfo site, IReadOnlyList<Vector2> turbines,
            Vector2 center, float extent, IReadOnlyList<Vector3> trees = null)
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
            var light = new Vector3(-0.55f, 0.72f, -0.42f).normalized;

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
                    float ndl = Mathf.Clamp01(Vector3.Dot(normal, light));
                    float shade = Mathf.Lerp(0.66f, 1.25f, ndl);

                    float pad = SiteTerrain.NearestPadDistance(turbines, wx, z);
                    float rock = Mathf.InverseLerp(0.24f, 0.56f, slope);
                    float bare = Mathf.InverseLerp(SiteTerrain.PadRadius * 1.45f,
                        SiteTerrain.PadRadius * 0.82f, pad);
                    float dirt = Mathf.Clamp01(bare - rock * 0.55f);
                    float grass = Mathf.Clamp01(1f - rock - dirt);

                    // Natural earth tones retain the actual site's height and pad shapes.
                    float elevation = Mathf.Clamp01((heights[index] - minHeight) / heightRange);
                    Color grassColour = elevation < 0.5f
                        ? Color.Lerp(new Color(0.18f, 0.25f, 0.15f),
                            new Color(0.29f, 0.36f, 0.21f), elevation * 2f)
                        : Color.Lerp(new Color(0.29f, 0.36f, 0.21f),
                            new Color(0.38f, 0.41f, 0.27f), (elevation - 0.5f) * 2f);

                    Color colour = grassColour * grass
                                   + new Color(0.39f, 0.39f, 0.34f) * rock
                                   + new Color(0.39f, 0.34f, 0.26f) * dirt;

                    // Subtle meadow variation so broad slopes retain organic texture.
                    float meadow = Mathf.Clamp01(
                        (SiteTerrain.Fbm(wx * 0.0042f - 8.7f, z * 0.0042f + 3.2f, 2) - 0.45f) * 2.8f);
                    colour = Color.Lerp(colour, new Color(0.36f, 0.42f, 0.24f),
                        meadow * 0.35f * grass);

                    // Darker conifer pockets matching the world's forest scatter rules.
                    float forest = SiteTerrain.Fbm(wx * 0.0075f + 11.3f, z * 0.0075f - 6.1f, 3);
                    float canopy = Mathf.Clamp01((forest - 0.48f) * 3.8f)
                                   * grass
                                   * (1f - Mathf.InverseLerp(0.22f, 0.42f, slope))
                                   * Mathf.InverseLerp(SiteTerrain.PadRadius * 0.9f,
                                       SiteTerrain.PadRadius * 1.6f, pad);
                    colour = Color.Lerp(colour, new Color(0.12f, 0.20f, 0.13f), canopy * 0.48f);

                    // Cleared turbine pad with a subtle crisp gravel apron ring.
                    float clearing = 1f - Mathf.InverseLerp(SiteTerrain.PadRadius * 0.65f,
                        SiteTerrain.PadRadius * 1.35f, pad);
                    colour = Color.Lerp(colour, new Color(0.43f, 0.41f, 0.35f), clearing * 0.56f);

                    float grain = 0.95f + 0.10f * SiteTerrain.ValueNoise(wx * 0.6f, z * 0.6f);
                    colour *= shade * grain;

                    colour.a = 1f;
                    pixels[index] = colour;
                }
            }

            if (trees != null)
            {
                foreach (Vector3 tree in trees)
                {
                    int x = Mathf.FloorToInt((tree.x - (center.x - extent)) / cell);
                    int y = Mathf.FloorToInt((tree.z - (center.y - extent)) / cell);
                    if (x < 1 || x >= n - 1 || y < 1 || y >= n - 1)
                    {
                        continue;
                    }

                    int index = y * n + x;
                    pixels[index - n + 1] = Color.Lerp(pixels[index - n + 1], Color.black, 0.32f);
                    pixels[index] = Color.Lerp(pixels[index], new Color(0.08f, 0.17f, 0.09f), 0.85f);
                    pixels[index + n] = Color.Lerp(pixels[index + n], new Color(0.28f, 0.36f, 0.18f), 0.4f);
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
