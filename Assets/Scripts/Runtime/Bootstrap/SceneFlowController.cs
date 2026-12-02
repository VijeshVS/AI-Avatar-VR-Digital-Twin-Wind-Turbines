using System;
using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;
using Vrar.Fleet;

namespace Vrar.Bootstrap
{
    /// <summary>
    /// Boot: the persistent managers come up, then the map scene loads.
    ///
    /// Nothing else happens here on purpose. Boot is the only scene the build
    /// list opens first, and its only job is to hand over work that must survive
    /// the map/world round trip.
    /// </summary>
    public sealed class BootController : MonoBehaviour
    {
        [SerializeField] private bool _skipIfWorldSceneArgument;

        private void Awake()
        {
            AppState.EnsureExists();
        }

        private IEnumerator Start()
        {
            if (_skipIfWorldSceneArgument || HasWorldArgument())
            {
                // SiteWorld was opened directly; the world controller reads the
                // site from the command line and builds itself.
                yield break;
            }

            yield return SceneFlow.LoadSiteSelect();
            SceneManager.SetActiveScene(SceneManager.GetSceneByName(AppState.SiteSelectScene));
        }

        private static bool HasWorldArgument()
        {
            foreach (string argument in System.Environment.GetCommandLineArgs())
            {
                if (argument == "-vrar-site" || argument == "-vrar-world")
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>Scene graph: Boot → SiteSelect ⇄ SiteWorld.</summary>
    public static class SceneFlow
    {
        /// <summary>The world scene that is loaded while a site is open.</summary>
        public static Scene WorldScene { get; private set; }
        public static bool Loading { get; private set; }

        public static IEnumerator LoadSiteSelect()
        {
            Scene active = SceneManager.GetActiveScene();
            if (active.IsValid() && active.name == AppState.SiteSelectScene)
            {
                yield break;
            }

            yield return SceneManager.LoadSceneAsync(AppState.SiteSelectScene, LoadSceneMode.Single);
            SceneManager.SetActiveScene(SceneManager.GetSceneByName(AppState.SiteSelectScene));
            WorldScene = default;
        }

        /// <summary>
        /// Enter a site: pick it, then add the world scene on top of the map.
        /// Additive, because returning to the map is one unload away, and because
        /// the map keeps its scroll state while the world is open.
        /// </summary>
        public static IEnumerator EnterSite(SiteInfo site, Action onLoaded, Action<string> onFailed)
        {
            if (site == null || Loading)
            {
                yield break;
            }

            AppState state = AppState.EnsureExists();
            Loading = true;

            // Hand the site over *before* the add: the world controller wakes on
            // load and must not fall back to "the first site the service lists",
            // which would open North Ridge every time Harbour Flats was picked.
            SiteWorldController.PendingSite = site;
            state.SelectSite(site, state.CurrentTurbines);

            AsyncOperation operation = SceneManager.LoadSceneAsync(
                AppState.SiteWorldScene, LoadSceneMode.Additive);
            if (operation == null)
            {
                Loading = false;
                onFailed?.Invoke($"scene '{AppState.SiteWorldScene}' is not in the build");
                yield break;
            }

            while (!operation.isDone)
            {
                yield return null;
            }

            WorldScene = SceneManager.GetSceneByName(AppState.SiteWorldScene);
            SceneManager.SetActiveScene(WorldScene);
            Loading = false;

            // The map keeps its own camera and lights so its first frame is not a
            // void. While a world is open they must stand down: two suns light the
            // fleet twice, and two audio listeners is a warning per frame.
            SetMapRendering(false);

            // The controller consumes PendingSite in Awake; make sure the app knows too.
            if (state.CurrentSite == null || state.CurrentSite.id != site.id)
            {
                state.SelectSite(site, state.CurrentTurbines);
            }

            onLoaded?.Invoke();
        }

        /// <summary>Leave the site: unload the world, release its clients.</summary>
        public static IEnumerator ReturnToSiteSelect()
        {
            if (!WorldScene.IsValid())
            {
                yield break;
            }

            Scene world = WorldScene;
            WorldScene = default;
            AppState.Instance?.ClearSite();

            AsyncOperation operation = SceneManager.UnloadSceneAsync(world);
            while (operation != null && !operation.isDone)
            {
                yield return null;
            }

            // Whatever the world left behind — pooled renders, stray decals — goes
            // with it: an unloaded scene must not keep a second fleet client alive
            // talking to the service behind the operator's back.
            Scene map = SceneManager.GetSceneByName(AppState.SiteSelectScene);
            if (map.IsValid())
            {
                SceneManager.SetActiveScene(map);
                SetMapRendering(true);
            }
        }

        /// <summary>
        /// Stand the map scene's camera and lights down while a site world is on top
        /// of it, and bring them back when the world unloads.
        /// </summary>
        private static void SetMapRendering(bool enabled)
        {
            Scene map = SceneManager.GetSceneByName(AppState.SiteSelectScene);
            if (!map.IsValid())
            {
                return;
            }

            foreach (GameObject root in map.GetRootGameObjects())
            {
                foreach (Camera camera in root.GetComponentsInChildren<Camera>(true))
                {
                    camera.enabled = enabled;
                }

                foreach (AudioListener listener in root.GetComponentsInChildren<AudioListener>(true))
                {
                    listener.enabled = enabled;
                }

                foreach (Light light in root.GetComponentsInChildren<Light>(true))
                {
                    light.enabled = enabled;
                }
            }
        }
    }
}