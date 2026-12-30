using System;
using UnityEngine;

namespace Vrar.Turbine
{
    /// <summary>Paint bands and panel seams sampled along the authored turbine surfaces.</summary>
    internal static class TurbineLivery
    {
        private static readonly Color OffWhite = new Color32(237, 239, 234, 255);
        private static readonly Color BlueGrey = new Color32(61, 101, 118, 255);
        private static readonly Color AccentBlue = new Color32(87, 144, 155, 255);
        private static readonly Color RotorRed = new Color32(203, 65, 43, 255);

        private static Material _tower;
        private static Material _nacelle;
        private static Material _blade;

        public static Material Tower => _tower != null ? _tower
            : _tower = Painted("Tower polyurethane paint", 1, 512, 0.34f, TowerPaint);

        public static Material Nacelle => _nacelle != null ? _nacelle
            : _nacelle = Painted("Nacelle composite paint", 96, 256, 0.43f, NacellePaint);

        public static Material Blade => _blade != null ? _blade
            : _blade = Painted("Blade gelcoat and visibility bands", 1, 512, 0.39f, BladePaint);

        private static Color TowerPaint(float around, float height)
        {
            if (height < 0.085f)
            {
                return Color.Lerp(new Color32(41, 70, 85, 255), BlueGrey, height / 0.085f);
            }

            if (height < 0.099f)
            {
                return AccentBlue;
            }

            if (Mathf.Abs(height - 0.325f) < 0.0018f || Mathf.Abs(height - 0.6625f) < 0.0018f)
            {
                return new Color32(191, 201, 200, 255);
            }

            return OffWhite;
        }

        private static Color NacellePaint(float across, float length)
        {
            float lowerSide = across * 2f - 1f;
            if (lowerSide > 0.51f && length > 0.08f && length < 0.86f)
            {
                return lowerSide > 0.64f ? BlueGrey : AccentBlue;
            }

            if (Mathf.Abs(length - 0.18f) < 0.006f)
            {
                return new Color32(199, 208, 208, 255);
            }

            return OffWhite;
        }

        private static Color BladePaint(float around, float span)
        {
            if (span > 0.935f || span > 0.82f && span < 0.876f)
            {
                return RotorRed;
            }

            return span < 0.06f ? new Color32(210, 219, 219, 255) : OffWhite;
        }

        private static Material Painted(string name, int width, int height, float smoothness,
            Func<float, float, Color> sample)
        {
            var material = new Material(TurbineFactory.FlatMaterial(Color.white)) { name = name };
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, true)
            {
                name = name,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear
            };

            var pixels = new Color32[width * height];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    pixels[y * width + x] = sample((x + 0.5f) / width, (y + 0.5f) / height);
                }
            }

            texture.SetPixels32(pixels);
            texture.Apply();
            if (material.HasProperty("_BaseMap"))
            {
                material.SetTexture("_BaseMap", texture);
            }
            else if (material.HasProperty("_MainTex"))
            {
                material.SetTexture("_MainTex", texture);
            }

            if (material.HasProperty("_Smoothness"))
            {
                material.SetFloat("_Smoothness", smoothness);
            }

            return material;
        }
    }
}
