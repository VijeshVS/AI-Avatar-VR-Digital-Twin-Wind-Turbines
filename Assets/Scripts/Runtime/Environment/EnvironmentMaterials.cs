using UnityEngine;

namespace Vrar.Environment
{
    /// <summary>
    /// The shared landscape materials, loaded at run time.
    ///
    /// The PoC scene can reach the AssetDatabase because it is generated in the
    /// Editor; a site world cannot. These materials therefore live under
    /// <c>Assets/Resources/Environment</c> and are created there by
    /// <c>Vrar.EditorTools.EnvironmentAssets</c>. Everything a site world stands on
    /// the landscape — ground, grass, conifers, boulders, sky — comes from here, so
    /// the fleet scene is dressed with the same maps and shaders as the MVP scene
    /// rather than a flat green mesh.
    /// </summary>
    public static class EnvironmentMaterials
    {
        public const string ResourceFolder = "Environment";

        private static Material _terrain;
        private static Material _grass;
        private static Material _foliage;
        private static Material _bark;
        private static Material _rock;
        private static Material _sky;

        public static Material Terrain => Load(ref _terrain, "TerrainBlend");

        public static Material Grass => Load(ref _grass, "GrassWind");

        public static Material ConiferFoliage => Load(ref _foliage, "ConiferFoliage");

        public static Material ConiferBark => Load(ref _bark, "ConiferBark");

        public static Material BoulderRock => Load(ref _rock, "BoulderRock");

        public static Material Sky => Load(ref _sky, "EnvironmentSky");

        /// <summary>Point the active scene's sky at the landscape HDRI.</summary>
        public static bool ApplySkybox()
        {
            Material sky = Sky;
            if (sky == null)
            {
                return false;
            }

            RenderSettings.skybox = sky;
            RenderSettings.sun = null;
            return true;
        }

        /// <summary>Drop the cache so a rebuilt asset is picked up without a domain reload.</summary>
        public static void ClearCache()
        {
            _terrain = null;
            _grass = null;
            _foliage = null;
            _bark = null;
            _rock = null;
            _sky = null;
        }

        private static Material Load(ref Material cache, string name)
        {
            if (cache == null)
            {
                cache = Resources.Load<Material>($"{ResourceFolder}/{name}");
            }

            return cache;
        }
    }
}
