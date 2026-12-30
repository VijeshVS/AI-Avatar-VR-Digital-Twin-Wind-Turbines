using System.Collections.Generic;
using UnityEngine;
using Vrar.Fleet;

namespace Vrar.Environment
{
    /// <summary>
    /// Bakes a top-down topographic terrain image for the site map panel.
    ///
    /// Samples the same height and layer functions the terrain mesh is built
    /// from, shades the slopes from a north-west sun, draws crisp anti-aliased
    /// elevation contours and a subtle coordinate grid, and grades the palette
    /// to sit naturally inside the dark operator UI.
    ///
    /// One texture per site, built once when the panel first draws.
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
            float contourStep = ChooseContourStep(heightRange);

            var pixels = new Color32[n * n];
            var light = new Vector3(-0.55f, 0.72f, -0.42f).normalized;
            var gridColour = new Color(0.56f, 0.72f, 0.80f);
            var contourColour = new Color(0.66f, 0.83f, 0.80f);
            var vignetteColour = new Color(0.04f, 0.08f, 0.12f);

            for (int y = 0; y < n; y++)
            {
                float z = center.y - extent + (y + 0.5f) * cell;
                float v = (y + 0.5f) / n;
                for (int x = 0; x < n; x++)
                {
                    float wx = center.x - extent + (x + 0.5f) * cell;
                    float u = (x + 0.5f) / n;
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
                    float shade = Mathf.Lerp(0.52f, 1.32f, ndl);

                    float pad = SiteTerrain.NearestPadDistance(turbines, wx, z);
                    float rock = Mathf.InverseLerp(0.24f, 0.56f, slope);
                    float bare = Mathf.InverseLerp(SiteTerrain.PadRadius * 1.45f,
                        SiteTerrain.PadRadius * 0.82f, pad);
                    float dirt = Mathf.Clamp01(bare - rock * 0.55f);
                    float grass = Mathf.Clamp01(1f - rock - dirt);

                    // Cool slate-green topographic ramp matched to the dark operator UI.
                    float elevation = Mathf.Clamp01((heights[index] - minHeight) / heightRange);
                    Color grassColour = elevation < 0.5f
                        ? Color.Lerp(new Color(0.08f, 0.16f, 0.17f),
                            new Color(0.13f, 0.23f, 0.20f), elevation * 2f)
                        : Color.Lerp(new Color(0.13f, 0.23f, 0.20f),
                            new Color(0.22f, 0.31f, 0.26f), (elevation - 0.5f) * 2f);

                    Color colour = grassColour * grass
                                   + new Color(0.25f, 0.30f, 0.35f) * rock
                                   + new Color(0.28f, 0.26f, 0.22f) * dirt;

                    // Subtle meadow variation so broad slopes retain organic texture.
                    float meadow = Mathf.Clamp01(
                        (SiteTerrain.Fbm(wx * 0.0042f - 8.7f, z * 0.0042f + 3.2f, 2) - 0.45f) * 2.8f);
                    colour = Color.Lerp(colour, new Color(0.20f, 0.29f, 0.22f),
                        meadow * 0.28f * grass);

                    // Darker conifer pockets matching the world's forest scatter rules.
                    float forest = SiteTerrain.Fbm(wx * 0.0075f + 11.3f, z * 0.0075f - 6.1f, 3);
                    float canopy = Mathf.Clamp01((forest - 0.48f) * 3.8f)
                                   * grass
                                   * (1f - Mathf.InverseLerp(0.22f, 0.42f, slope))
                                   * Mathf.InverseLerp(SiteTerrain.PadRadius * 0.9f,
                                       SiteTerrain.PadRadius * 1.6f, pad);
                    colour = Color.Lerp(colour, new Color(0.06f, 0.12f, 0.13f), canopy * 0.72f);

                    // Cleared turbine pad with a subtle crisp gravel apron ring.
                    float clearing = 1f - Mathf.InverseLerp(SiteTerrain.PadRadius * 0.65f,
                        SiteTerrain.PadRadius * 1.35f, pad);
                    colour = Color.Lerp(colour, new Color(0.29f, 0.31f, 0.30f), clearing * 0.55f);

                    float padEdge = Mathf.Clamp01(
                        1f - Mathf.Abs(pad - SiteTerrain.PadRadius * 1.15f) / (cell * 1.5f));
                    colour = Color.Lerp(colour, new Color(0.45f, 0.56f, 0.60f), padEdge * 0.26f);

                    float grain = 0.95f + 0.10f * SiteTerrain.ValueNoise(wx * 0.6f, z * 0.6f);
                    colour *= shade * grain;

                    // Anti-aliased topographic contour lines scaled by local slope so
                    // lines stay a consistent visual weight on both flats and ridges.
                    float grad = slope * cell;
                    if (grad > 0.0001f)
                    {
                        float level = (heights[index] - minHeight) / contourStep;
                        float frac = Mathf.Abs(level - Mathf.Round(level));
                        float distPx = frac * contourStep / grad;
                        float major = Mathf.Abs(Mathf.Round(level) % 4f) < 0.01f ? 1f : 0f;
                        float lineAlpha = Mathf.Clamp01(1.15f - distPx) * (major > 0.5f ? 0.24f : 0.11f);
                        colour = Color.Lerp(colour, contourColour, lineAlpha * (1f - clearing * 0.7f));
                    }

                    // Crisp subtle 4x4 reference grid.
                    float gx = Mathf.Abs(u * 4f - Mathf.Round(u * 4f)) * (n / 4f);
                    float gy = Mathf.Abs(v * 4f - Mathf.Round(v * 4f)) * (n / 4f);
                    if (u > 0.02f && u < 0.98f && v > 0.02f && v < 0.98f)
                    {
                        float gridLine = Mathf.Max(
                            Mathf.Clamp01(0.85f - gx),
                            Mathf.Clamp01(0.85f - gy));
                        colour = Color.Lerp(colour, gridColour, gridLine * 0.08f);
                    }

                    // Soft edge vignette so the terrain blends into the dark panel.
                    float edgeX = Mathf.Abs(u - 0.5f) * 2f;
                    float edgeY = Mathf.Abs(v - 0.5f) * 2f;
                    float edge = Mathf.InverseLerp(0.68f, 1.02f, Mathf.Max(edgeX, edgeY));
                    colour = Color.Lerp(colour, vignetteColour, edge * edge * 0.45f);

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

        private static float ChooseContourStep(float heightRange)
        {
            if (heightRange <= 12f)
            {
                return 1f;
            }

            if (heightRange <= 30f)
            {
                return 2.5f;
            }

            if (heightRange <= 75f)
            {
                return 5f;
            }

            return 10f;
        }
    }
}
