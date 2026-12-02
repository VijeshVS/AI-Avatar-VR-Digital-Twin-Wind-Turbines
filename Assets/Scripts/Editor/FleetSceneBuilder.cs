using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Vrar.Bootstrap;

namespace Vrar.EditorTools
{
    /// <summary>
    /// Generates the three Phase-5 scenes from code, the same way the PoC scene
    /// is generated: the repository carries no binary scene diffs, and CI can
    /// rebuild the set headlessly:
    ///
    ///   Unity -batchmode -quit -projectPath . \
    ///     -executeMethod Vrar.EditorTools.FleetSceneBuilder.BuildFromCommandLine
    ///
    /// The scenes are deliberately near-empty. Everything that moves — terrain,
    /// turbines, avatar, HUD, lights — is built in <see cref="SiteWorldController"/>
    /// at run time, so a scene file stays three objects and a GUID, and the world
    /// loads on any machine without an imported asset.
    /// </summary>
    public static class FleetSceneBuilder
    {
        public const string BootPath = "Assets/Scenes/Boot/Boot.unity";
        public const string SiteSelectPath = "Assets/Scenes/SiteSelect/SiteSelect.unity";
        public const string SiteWorldPath = "Assets/Scenes/SiteWorld/SiteWorld.unity";

        [MenuItem("VRAR/Phase 5/Build Scene Set")]
        public static void BuildFromMenu()
        {
            BuildAll();
            Debug.Log("[VRAR] Phase 5 scene set built.");
        }

        /// <summary>Batchmode entry point: build the three scenes, then quit.</summary>
        public static void BuildFromCommandLine()
        {
            BuildAll();
            EditorApplication.Exit(0);
        }

        public static void BuildAll()
        {
            // A site world is dressed at run time from these, so they must exist
            // before any scene that can open one is saved.
            EnvironmentAssets.EnsureRuntimeMaterials();

            BuildBoot();
            BuildSiteSelect();
            BuildSiteWorld();
            AddToBuildSettings();
        }

        public static GameObject BuildBoot()
        {
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var root = new GameObject("Boot");
            root.AddComponent<BootController>();
            BuildBackdrop();
            EditorSceneManager.MarkSceneDirty(scene);
            return Save(scene, root, BootPath);
        }

        public static GameObject BuildSiteSelect()
        {
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var root = new GameObject("SiteSelect");
            root.AddComponent<SiteSelectController>();
            BuildBackdrop();
            EditorSceneManager.MarkSceneDirty(scene);
            return Save(scene, root, SiteSelectPath);
        }

        /// <summary>
        /// The MVP's viewing conditions without its landscape: the same HDRI sky,
        /// the same two directional lights and a skybox-clearing camera. Boot and
        /// the map are otherwise empty scenes, and an empty scene renders as Unity's
        /// "No cameras rendering" void behind the IMGUI.
        ///
        /// Lights and the camera are switched off while a site world is loaded (see
        /// <see cref="SceneFlow"/>), so a sky-only backdrop cannot double the world's
        /// sun or draw over its camera.
        /// </summary>
        private static void BuildBackdrop()
        {
            EnvironmentAssets.ApplySkybox();

            var sunObject = new GameObject("Directional Light");
            Light sun = sunObject.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = 1.35f;
            sun.color = new Color(1f, 0.97f, 0.9f);
            sunObject.transform.rotation = Quaternion.Euler(42f, 140f, 0f);

            var fillObject = new GameObject("Fill Light");
            Light fill = fillObject.AddComponent<Light>();
            fill.type = LightType.Directional;
            fill.intensity = 0.55f;
            fill.color = new Color(0.72f, 0.82f, 1f);
            fillObject.transform.rotation = Quaternion.Euler(28f, -70f, 0f);

            var cameraObject = new GameObject("PlayerCamera") { tag = "MainCamera" };
            var camera = cameraObject.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.Skybox;
            camera.backgroundColor = new Color(0.55f, 0.68f, 0.82f);
            camera.fieldOfView = 60f;
            camera.nearClipPlane = 0.1f;
            camera.farClipPlane = 4000f;
            // The MVP's own sky, framed on the part of the HDRI without the sun in
            // it: the equirect's sun sits around yaw 140, where the sky washes out
            // to white, and a menu needs a blue backdrop, not a glare.
            cameraObject.transform.rotation = Quaternion.Euler(-6f, 300f, 0f);
            cameraObject.AddComponent<AudioListener>();
        }

        public static GameObject BuildSiteWorld()
        {
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var root = new GameObject("SiteWorld");
            root.AddComponent<SiteWorldController>();
            EditorSceneManager.MarkSceneDirty(scene);
            return Save(scene, root, SiteWorldPath);
        }

        /// <summary>
        /// Put the three Phase-5 scenes in the build list, Boot first, and leave
        /// the existing entries alone: the PoC scene is still a valid build.
        /// </summary>
        public static void AddToBuildSettings()
        {
            var scenes = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            scenes.RemoveAll(scene => SceneIsPartOfTheSet(scene.path));

            var boot = new EditorBuildSettingsScene(BootPath, true);
            scenes.Insert(0, boot);
            scenes.Insert(1, new EditorBuildSettingsScene(SiteSelectPath, true));
            scenes.Insert(2, new EditorBuildSettingsScene(SiteWorldPath, true));
            EditorBuildSettings.scenes = scenes.ToArray();
        }

        private static bool SceneIsPartOfTheSet(string path)
        {
            return path == BootPath || path == SiteSelectPath || path == SiteWorldPath;
        }

        private static GameObject Save(Scene scene, GameObject root, string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            EditorSceneManager.SaveScene(scene, path);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            return root;
        }
    }
}