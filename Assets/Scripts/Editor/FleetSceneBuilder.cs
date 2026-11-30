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
            EditorSceneManager.MarkSceneDirty(scene);
            return Save(scene, root, BootPath);
        }

        public static GameObject BuildSiteSelect()
        {
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var root = new GameObject("SiteSelect");
            root.AddComponent<SiteSelectController>();
            EditorSceneManager.MarkSceneDirty(scene);
            return Save(scene, root, SiteSelectPath);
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