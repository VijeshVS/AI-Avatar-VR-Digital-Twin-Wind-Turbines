using System.Collections.Generic;
using UnityEngine;
using Vrar.Fleet;

namespace Vrar.Environment
{
    /// <summary>
    /// The ground the landscape is built on.
    ///
    /// The PoC has one hand-shaped terrain; a site has a seeded one per site. The
    /// prop, grass and herd scatterers are the same code in both cases, so they
    /// ask for the ground through this instead of calling <see cref="TerrainBuilder"/>
    /// directly — otherwise a tree placed in a site world would be standing at the
    /// PoC's height, in the air or under the ground.
    /// </summary>
    public interface IGroundQuery
    {
        float HeightAt(float x, float z);

        float SlopeAt(float x, float z);

        void WeightsAt(float x, float z, out float grass, out float rock, out float dirt);
    }

    /// <summary>The single-turbine PoC terrain, unchanged.</summary>
    public sealed class MvpGround : IGroundQuery
    {
        public static readonly MvpGround Instance = new MvpGround();

        public float HeightAt(float x, float z) => TerrainBuilder.HeightAt(x, z);

        public float SlopeAt(float x, float z)
        {
            const float epsilon = 6f;
            float dx = TerrainBuilder.HeightAt(x + epsilon, z) - TerrainBuilder.HeightAt(x - epsilon, z);
            float dz = TerrainBuilder.HeightAt(x, z + epsilon) - TerrainBuilder.HeightAt(x, z - epsilon);
            return Mathf.Sqrt(dx * dx + dz * dz) / (2f * epsilon);
        }

        public void WeightsAt(float x, float z, out float grass, out float rock, out float dirt)
        {
            TerrainBuilder.WeightsAt(x, z, out grass, out rock, out dirt);
        }
    }

    /// <summary>A site's seeded terrain, with its flattened turbine pads.</summary>
    public sealed class SiteGround : IGroundQuery
    {
        private readonly SiteInfo _site;
        private readonly Vector2[] _pads;

        public SiteGround(SiteInfo site, IReadOnlyList<Vector2> pads)
        {
            _site = site;
            _pads = new Vector2[pads?.Count ?? 0];
            for (int i = 0; i < _pads.Length; i++)
            {
                _pads[i] = pads![i];
            }
        }

        public SiteInfo Site => _site;

        public IReadOnlyList<Vector2> Pads => _pads;

        public float HeightAt(float x, float z) => SiteTerrain.HeightAt(_site, _pads, x, z);

        public float SlopeAt(float x, float z) => SiteTerrain.SlopeAt(_site, _pads, x, z);

        public void WeightsAt(float x, float z, out float grass, out float rock, out float dirt)
        {
            SiteTerrain.WeightsAt(_site, _pads, x, z, out grass, out rock, out dirt);
        }
    }
}
