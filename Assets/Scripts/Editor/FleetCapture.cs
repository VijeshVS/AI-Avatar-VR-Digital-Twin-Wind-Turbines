using System;
using System.Collections;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Vrar.Bootstrap;
using Vrar.Fleet;
using Vrar.Presentation;

namespace Vrar.EditorTools
{
    /// <summary>
    /// Headless visual check of the fleet flow: opens the Boot scene, enters play
    /// mode, lets the map come up, optionally enters a site, and captures the Game
    /// view. Used to verify that the map and the world look like the MVP scene
    /// rather than an empty scene and a bare field.
    ///
    /// Unity -batchmode -projectPath . \
    ///   -executeMethod Vrar.EditorTools.FleetCapture.CaptureFromCommandLine \
    ///   -vrar-capture-target both -vrar-capture-out Artifacts/fleet
    ///
    /// Needs the telemetry service on :8000, because the map is filled from it.
    /// </summary>
    public static class FleetCapture
    {
        private const string BootScenePath = "Assets/Scenes/Boot/Boot.unity";

        public static void CaptureFromCommandLine()
        {
            string target = ReadArgument("-vrar-capture-target") ?? "both";
            string prefix = ReadArgument("-vrar-capture-out") ?? "Artifacts/fleet";
            string siteId = ReadArgument("-vrar-capture-site") ?? "site-a";
            string turbineId = ReadArgument("-vrar-capture-turbine");
            Capture(target, prefix, siteId, turbineId);
        }

        public static void Capture(string target, string prefix, string siteId, string turbineId = null)
        {
            if (!File.Exists(BootScenePath))
            {
                Debug.LogError($"[VRAR] scene missing: {BootScenePath}");
                EditorApplication.Exit(2);
                return;
            }

            EditorSceneManager.OpenScene(BootScenePath);

            bool wantMap = target is "map" or "both";
            bool wantWorld = target is "world" or "both";
            bool mapCaptured = !wantMap;
            bool worldStarted = false;
            bool dropped = false;
            DateTime riskDeadline = default;
            int mapSettle = 0;
            int worldSettle = 0;
            int attempts = 0;
            string pending = null;
            bool exitWhenDone = false;
            DateTime pendingDeadline = default;

            EditorApplication.EnterPlaymode();

            EditorApplication.CallbackFunction tick = null;
            tick = () =>
            {
                if (!EditorApplication.isPlaying)
                {
                    return;
                }

                // One shot in flight: the API is asynchronous, so wait for the file
                // to land before the next state change unloads the scene it came
                // from.
                if (pending != null)
                {
                    if (File.Exists(pending) && new FileInfo(pending).Length > 0)
                    {
                        Debug.Log($"[VRAR] wrote {pending}");
                        pending = null;
                        if (exitWhenDone)
                        {
                            Shutdown(tick, 0, "capture complete");
                        }

                        return;
                    }

                    if (DateTime.UtcNow > pendingDeadline)
                    {
                        Debug.LogWarning($"[VRAR] screenshot never landed: {pending}");
                        pending = null;
                        if (exitWhenDone)
                        {
                            Shutdown(tick, 3, "capture failed");
                        }
                    }

                    return;
                }

                if (++attempts > 4000)
                {
                    Shutdown(tick, 4, "fleet capture timed out");
                    return;
                }

                AppState app = AppState.Instance;
                if (app == null || !app.Fleet.Online)
                {
                    return;
                }

                if (!mapCaptured)
                {
                    if (++mapSettle < 30)
                    {
                        return;
                    }

                    pending = Queue(prefix + "-map.png", out pendingDeadline);
                    mapCaptured = true;
                    return;
                }

                if (!wantWorld)
                {
                    Shutdown(tick, 0, "map captured");
                    return;
                }

                if (!worldStarted)
                {
                    SiteInfo site = FindSite(app, siteId);
                    SiteSelectController map = UnityEngine.Object.FindAnyObjectByType<SiteSelectController>();
                    if (site == null || map == null)
                    {
                        return;
                    }

                    Debug.Log($"[VRAR] entering {site.DisplayName}");
                    map.StartCoroutine(SceneFlow.EnterSite(site, null, null));
                    worldStarted = true;
                    return;
                }

                if (!dropped)
                {
                    SiteWorldController world = UnityEngine.Object.FindAnyObjectByType<SiteWorldController>();
                    if (world == null || !world.IsReady || !world.Dressed)
                    {
                        return;
                    }

                    // The list draws dashes until the first risk poll lands, which
                    // is honest but makes a capture taken half a second after entry
                    // look like an empty panel. Give the poll its window so the
                    // artifact shows what the operator actually sees.
                    if (riskDeadline == default)
                    {
                        riskDeadline = DateTime.UtcNow.AddSeconds(3.5);
                    }

                    if (DateTime.UtcNow < riskDeadline)
                    {
                        bool riskReady = true;
                        foreach (TurbineView view in world.Turbines)
                        {
                            if (view.Row == null)
                            {
                                riskReady = false;
                                break;
                            }
                        }

                        if (!riskReady)
                        {
                            return;
                        }
                    }

                    // Captured from the spawn the operator actually sees on entry:
                    // teleporting here would replace the establishing shot with a
                    // closer look and make the artifact lie about the first frame.
                    if (!string.IsNullOrEmpty(turbineId))
                    {
                        world.TeleportTo(turbineId);
                    }

                    dropped = true;
                    return;
                }

                if (++worldSettle < 40)
                {
                    return;
                }

                pending = Queue(prefix + "-world.png", out pendingDeadline);
                exitWhenDone = true;
            };

            EditorApplication.update += tick;
        }

        private static string Queue(string path, out DateTime deadline)
        {
            string absolute = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(absolute)!);
            deadline = DateTime.UtcNow.AddSeconds(10);
            ScreenCapture.CaptureScreenshot(absolute);
            return absolute;
        }

        private static void Shutdown(EditorApplication.CallbackFunction tick, int code, string message)
        {
            EditorApplication.update -= tick;
            Debug.Log($"[VRAR] {message}");
            EditorApplication.Exit(code);
        }

        private static SiteInfo FindSite(AppState app, string siteId)
        {
            SiteInfo[] sites = app.Fleet.SitesPayload?.sites;
            if (sites == null || sites.Length == 0)
            {
                return null;
            }

            foreach (SiteInfo site in sites)
            {
                if (site != null && site.id == siteId)
                {
                    return site;
                }
            }

            return sites[0];
        }

        private static string ReadArgument(string name)
        {
            string[] arguments = System.Environment.GetCommandLineArgs();
            for (int i = 0; i < arguments.Length - 1; i++)
            {
                if (arguments[i] == name)
                {
                    return arguments[i + 1];
                }
            }

            return null;
        }
    }
}
