using System;
using UnityEngine;

namespace Vrar.Turbine
{
    internal static class TurbineGeometry
    {
        private static Mesh _tower;
        private static Mesh _nacelle;
        private static Mesh _blade;

        public static Mesh Tower => _tower != null ? _tower : _tower = BuildTower();
        public static Mesh Nacelle => _nacelle != null ? _nacelle : _nacelle = BuildNacelle();
        public static Mesh Blade => _blade != null ? _blade : _blade = BuildBlade();

        private static Mesh BuildTower()
        {
            Vector2[] sections =
            {
                new(0f, 0f), new(0f, 3f), new(1f, 3f),
                new(26f, 2.64f), new(53f, 2.12f), new(TurbineFactory.HubHeight, 1.50f),
                new(TurbineFactory.HubHeight, 0f)
            };

            return Loft("Tapered steel tower", 32, sections.Length, (ring, angle) =>
            {
                Vector2 section = sections[ring];
                return new Vector3(section.y * Mathf.Cos(angle), section.x, section.y * Mathf.Sin(angle));
            }, ring => sections[ring].x / TurbineFactory.HubHeight);
        }

        private static Mesh BuildNacelle()
        {
            Vector2[] sections =
            {
                new(-6f, 0f), new(-6f, 0.68f), new(-5.4f, 0.91f), new(-4.2f, 1f),
                new(2.5f, 1f), new(4.8f, 0.90f), new(6f, 0.66f), new(6f, 0f)
            };

            return Loft("Rounded nacelle fairing", 24, sections.Length, (ring, angle) =>
            {
                Vector2 section = sections[ring];
                float x = Mathf.Cos(angle);
                float y = -Mathf.Sin(angle);
                return new Vector3(
                    Mathf.Sign(x) * Mathf.Sqrt(Mathf.Abs(x)) * TurbineFactory.NacelleWidth * 0.5f * section.y,
                    Mathf.Sign(y) * Mathf.Sqrt(Mathf.Abs(y)) * TurbineFactory.NacelleHeight * 0.5f * section.y,
                    section.x);
            }, ring => (sections[ring].x + 6f) / TurbineFactory.NacelleLength,
                point => Mathf.Clamp01(0.5f - point.y / TurbineFactory.NacelleHeight));
        }

        private static Mesh BuildBlade()
        {
            float[] span = { 1.5f, 2f, 4f, 8f, 15f, 25f, 37f, 48f, 55f, 59f, 60f };
            float[] chord = { 0f, 1.5f, 2.1f, 3.8f, 4.0f, 3.1f, 2.3f, 1.60f, 1.05f, 0.62f, 0f };

            return Loft("Twisted rotor airfoil", 20, span.Length, (ring, angle) =>
            {
                float t = span[ring] / TurbineFactory.RotorRadius;
                float x = (1f - Mathf.Cos(angle)) * 0.5f;
                float thickness = Mathf.Lerp(0.39f, 0.105f, t);
                float profile = -Mathf.Sin(angle) * thickness * (1f - x * 0.65f);
                var section = new Vector3((x - 0.34f) * chord[ring], 0f, profile * chord[ring]);
                Vector3 twisted = Quaternion.Euler(0f, Mathf.Lerp(18f, -3f, t), 0f) * section;
                return twisted + new Vector3(1.1f * t * t, span[ring], 1.35f * t * t);
            }, ring => span[ring] / TurbineFactory.RotorRadius);
        }

        // Each cross-section is wound clockwise when viewed along the loft.
        private static Mesh Loft(string name, int sides, int rings, Func<int, float, Vector3> point,
            Func<int, float> paintPosition, Func<Vector3, float> across = null)
        {
            var vertices = new Vector3[sides * rings];
            var uv = new Vector2[vertices.Length];
            var triangles = new int[sides * (rings - 1) * 6];
            int triangle = 0;

            for (int ring = 0; ring < rings; ring++)
            {
                for (int side = 0; side < sides; side++)
                {
                    int index = ring * sides + side;
                    vertices[index] = point(ring, side * (2f * Mathf.PI / sides));
                    float u = across != null ? across(vertices[index]) : 0.5f;
                    uv[index] = new Vector2(u, paintPosition(ring));
                    if (ring == rings - 1)
                    {
                        continue;
                    }

                    int next = ring * sides + (side + 1) % sides;
                    triangles[triangle++] = index;
                    triangles[triangle++] = index + sides;
                    triangles[triangle++] = next;
                    triangles[triangle++] = next;
                    triangles[triangle++] = index + sides;
                    triangles[triangle++] = next + sides;
                }
            }

            var mesh = new Mesh { name = name, vertices = vertices, triangles = triangles, uv = uv };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
