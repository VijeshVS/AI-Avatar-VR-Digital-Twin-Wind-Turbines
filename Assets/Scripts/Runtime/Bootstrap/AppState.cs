using System;
using System.Collections.Generic;
using UnityEngine;
using Vrar.Fleet;

namespace Vrar.Bootstrap
{
    /// <summary>
    /// The persistent managers of a running session: which site is loaded, which
    /// turbine is selected, and the one fleet client that answers for all of them.
    ///
    /// It lives on a <see cref="DontDestroyOnLoad"/> root created by the Boot
    /// scene, so SiteSelect and the additive SiteWorld are both talking to the
    /// same object. The endpoint resolution mirrors the single-turbine bootstrap
    /// (command-line argument, then environment variable, then localhost) because
    /// a developer who runs one scene runs the other.
    /// </summary>
    public sealed class AppState : MonoBehaviour
    {
        public const string SiteSelectScene = "SiteSelect";
        public const string SiteWorldScene = "SiteWorld";
        public const string FleetArgument = "-vrar-endpoint";
        public const string SiteArgument = "-vrar-site";
        public const string EndpointEnvironment = "VRAR_TELEMETRY_ENDPOINT";
        public const string SiteEnvironment = "VRAR_SITE_ID";

        private static readonly string[] Species = Array.Empty<string>();

        private static AppState _instance;

        public static AppState Instance => _instance;

        public FleetClient Fleet { get; private set; }
        public ProjectSettings Settings { get; } = new ProjectSettings();

        public string Endpoint { get; private set; } = string.Empty;
        public SiteInfo CurrentSite { get; private set; }
        public TurbineInfo[] CurrentTurbines { get; private set; }
        public string SelectedTurbineId { get; private set; } = string.Empty;

        public bool HasSite => CurrentSite != null;

        /// <summary>
        /// Put a persistent <see cref="AppState"/> in the scene if there is not
        /// one already. Safe to call from any scene, which is what lets the map,
        /// the world and the PlayMode tests each start on their own.
        /// </summary>
        public static AppState EnsureExists(bool pollImmediately = true)
        {
            if (_instance != null)
            {
                if (pollImmediately)
                {
                    _instance.Fleet?.StartPolling();
                }

                return _instance;
            }

            var existing = UnityEngine.Object.FindAnyObjectByType<AppState>();
            if (existing != null)
            {
                _instance = existing;
                if (pollImmediately)
                {
                    existing.Fleet?.StartPolling();
                }

                return _instance;
            }

            var host = new GameObject("AppState");
            _instance = host.AddComponent<AppState>();
            if (pollImmediately)
            {
                _instance.Fleet?.StartPolling();
            }

            return _instance;
        }

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(gameObject);
                return;
            }

            _instance = this;
            DontDestroyOnLoad(gameObject);

            Endpoint = ResolveEndpoint();
            Fleet = gameObject.GetComponent<FleetClient>() ?? gameObject.AddComponent<FleetClient>();
            Fleet.Configure(Endpoint);

            string forcedSite = ResolveSite();
            if (!string.IsNullOrEmpty(forcedSite))
            {
                // Loaded straight into a site scene: the way a demo build jumps
                // past the map, and the way the scene tests open the world.
                CurrentSite = new SiteInfo { id = forcedSite, name = forcedSite };
            }
        }

        private void OnDestroy()
        {
            if (_instance == this)
            {
                _instance = null;
            }
        }

        /// <summary>Remember the site that was picked, and forget the old one.</summary>
        public void SelectSite(SiteInfo site, TurbineInfo[] turbines)
        {
            CurrentSite = site;
            CurrentTurbines = turbines ?? new TurbineInfo[0];
            SelectedTurbineId = site != null && site.turbine_ids != null && site.turbine_ids.Length > 0
                ? site.turbine_ids[0]
                : string.Empty;
        }

        /// <summary>Set the turbine the operator is inspecting.</summary>
        public bool SelectTurbine(string turbineId)
        {
            if (string.IsNullOrEmpty(turbineId))
            {
                return false;
            }

            if (CurrentTurbines != null)
            {
                bool known = false;
                foreach (TurbineInfo turbine in CurrentTurbines)
                {
                    if (turbine != null && turbine.id == turbineId)
                    {
                        known = true;
                        break;
                    }
                }

                if (!known)
                {
                    return false;
                }
            }

            if (SelectedTurbineId == turbineId)
            {
                return false;
            }

            SelectedTurbineId = turbineId;
            return true;
        }

        public void ClearSite()
        {
            CurrentSite = null;
            CurrentTurbines = new TurbineInfo[0];
            SelectedTurbineId = string.Empty;
        }

        private static string ResolveEndpoint()
        {
            string[] arguments = System.Environment.GetCommandLineArgs();
            for (int i = 0; i < arguments.Length - 1; i++)
            {
                if (arguments[i] == FleetArgument && !string.IsNullOrWhiteSpace(arguments[i + 1]))
                {
                    return arguments[i + 1].TrimEnd('/');
                }
            }

            string fromEnvironment = System.Environment.GetEnvironmentVariable(EndpointEnvironment);
            return string.IsNullOrWhiteSpace(fromEnvironment) ? "http://127.0.0.1:8000" : fromEnvironment.TrimEnd('/');
        }

        private static string ResolveSite()
        {
            string[] arguments = System.Environment.GetCommandLineArgs();
            for (int i = 0; i < arguments.Length - 1; i++)
            {
                if (arguments[i] == SiteArgument && !string.IsNullOrWhiteSpace(arguments[i + 1]))
                {
                    return arguments[i + 1].Trim();
                }
            }

            string fromEnvironment = System.Environment.GetEnvironmentVariable(SiteEnvironment);
            return string.IsNullOrWhiteSpace(fromEnvironment) ? string.Empty : fromEnvironment.Trim();
        }
    }

    /// <summary>Session settings that survive the world being unloaded.</summary>
    [Serializable]
    public class ProjectSettings
    {
        public float droneSpeed = 16f;
        public bool minimapEnabled = true;
    }
}