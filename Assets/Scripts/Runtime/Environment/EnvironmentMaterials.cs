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
        public const string ProceduralSkyShaderName = "VRAR/ProceduralSky";

        private static Material _terrain;
        private static Material _grass;
        private static Material _foliage;
        private static Material _bark;
        private static Material _rock;
        private static Material _sky;
        private static Material _proceduralSky;

        public static Material Terrain => Load(ref _terrain, "TerrainBlend");

        public static Material Grass => Load(ref _grass, "GrassWind");

        public static Material ConiferFoliage => Load(ref _foliage, "ConiferFoliage");

        public static Material ConiferBark => Load(ref _bark, "ConiferBark");

        public static Material BoulderRock => Load(ref _rock, "BoulderRock");

        public static Material Sky => Load(ref _sky, "EnvironmentSky");

        /// <summary>
        /// Point the active scene's sky at the procedural cloudy atmosphere, syncing
        /// its sun and cloud lighting to <paramref name="sun"/> when supplied. Falls
        /// back to the bundled HDRI material if the shader is unavailable.
        /// </summary>
        public static bool ApplySkybox(Light sun = null)
        {
            Shader procedural = Shader.Find(ProceduralSkyShaderName);
            if (procedural != null)
            {
                if (_proceduralSky == null || _proceduralSky.shader != procedural)
                {
                    _proceduralSky = new Material(procedural)
                    {
                        name = "ProceduralSky",
                        hideFlags = HideFlags.HideAndDontSave
                    };
                }

                if (sun != null)
                {
                    Vector3 toSun = -sun.transform.forward;
                    _proceduralSky.SetVector("_SunDir", new Vector4(toSun.x, toSun.y, toSun.z, 0f));
                }

                RenderSettings.skybox = _proceduralSky;
                RenderSettings.sun = sun;
                return true;
            }

            Material sky = Sky;
            if (sky == null)
            {
                return false;
            }

            RenderSettings.skybox = sky;
            RenderSettings.sun = sun;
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
            if (_proceduralSky != null)
            {
                if (Application.isPlaying)
                {
                    Object.Destroy(_proceduralSky);
                }
                else
                {
                    Object.DestroyImmediate(_proceduralSky);
                }

                _proceduralSky = null;
            }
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
