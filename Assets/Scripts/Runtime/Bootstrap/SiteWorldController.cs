using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using Vrar.Environment;
using Vrar.Fleet;
using Vrar.Presentation;
using Vrar.Turbine;

namespace Vrar.Bootstrap
{
    /// <summary>
    /// One site world: loads it, stands the machines on it, spawns the operator
    /// and keeps the data flowing to the ones worth having data.
    ///
    /// The load pipeline is the one the issue asks for: fetch the site, generate
    /// terrain from its seed, flatten a pad under every machine, instantiate the
    /// turbines from <see cref="TurbineFactory"/> at their positions, spawn the
    /// avatar on a pad. Everything after that is policy — which turbines get full
    /// frames, how often the fleet ranking is read, where alerts go.
    /// </summary>
    public sealed class SiteWorldController : MonoBehaviour
    {
        private const float FullFrameRadius = 150f;
        private const float AttentionIntervalSeconds = 0.35f;
        private const float TeleportOffset = 55f;
        private const float TeleportHeight = 24f;

        private readonly List<TurbineView> _turbines = new List<TurbineView>();
        private readonly List<FleetAlert> _alerts = new List<FleetAlert>();

        private AppState _app;
        private Transform _turbineRoot;
        private GameObject _terrain;
        private PlayerAvatar _avatar;
        private EventStreamClient _events;
        private SiteFleetPanel _panel;
        private Vector2 _terrainCenter;
        private float _terrainExtent;
        private float _attentionTimer;
        private bool _ready;
        private bool _streaming;
        private bool _returning;

        public bool IsReady => _ready;
        public AppState AppState => _app;
        public SiteInfo Site { get; private set; }
        public string SelectedTurbineId => _app != null ? _app.SelectedTurbineId : string.Empty;

        public List<TurbineView> Turbines => _turbines;
        public Vector3 AvatarPosition => _avatar != null ? _avatar.transform.position : Vector3.zero;
        public Vector3 SiteCenter => _terrainCenter;
        public float SiteExtent => _terrainExtent;
        public IReadOnlyList<FleetAlert> RecentAlerts => _alerts;

        /// <summary>
        /// Static hand-over for the scene flow: the map picked a site and this
        /// controller is about to build it. Null means "use the app state".
        /// </summary>
        public static SiteInfo PendingSite { get; set; }

        /// <summary>Inline tiles for tests that skip the mesh and any network.</summary>
        public static IReadOnlyList<TurbineInfo> PendingTurbines { get; set; }

        private void Awake()
        {
            _app = AppState.EnsureExists(pollImmediately: false);
            Site = PendingSite ?? _app.CurrentSite;
            PendingSite = null;
        }

        private IEnumerator Start()
        {
            if (_ready)
            {
                // Already built — a host that called BuildWorld itself, and a
                // second load must not re-fetch and re-place every machine.
                yield break;
            }

            if (Site == null)
            {
                // Opened directly, or the app state lost the site: take the first
                // one the service lists.
                yield return _app.Fleet.FetchSites(_ => { });
                IReadOnlyList<SiteInfo> sites = _app.Fleet.Sites;
                if (sites.Count == 0)
                {
                    yield break;
                }

                Site = sites[0];
            }

            var turbines = new List<TurbineInfo>();
            if (PendingTurbines != null && PendingTurbines.Count > 0)
            {
                turbines.AddRange(PendingTurbines);
                PendingTurbines = null;
            }
            else
            {
                yield return _app.Fleet.FetchSiteTurbines(Site.id, (payload, ok) =>
                {
                    if (ok && payload != null && payload.turbines != null)
                    {
                        turbines.Clear();
                        turbines.AddRange(payload.turbines);
                    }
                });
            }

            if (turbines.Count == 0)
            {
                // Offline: lay the machines out on a grid so the world still works,
                // rather than presenting an empty field and a dead teleport button.
                turbines.AddRange(FallbackTurbines(Site));
            }

            if (Site == null)
            {
                yield break;
            }

            BuildWorld(Site, turbines.ToArray());
            StartStreaming();
        }

        private void OnEnable()
        {
            if (_app == null)
            {
                _app = AppState.Instance;
            }

            if (_app != null && _app.Fleet != null)
            {
                _app.Fleet.RiskUpdated += ApplyRisk;
            }
        }

        private void OnDisable()
        {
            if (_app != null && _app.Fleet != null)
            {
                _app.Fleet.RiskUpdated -= ApplyRisk;
            }

            _events?.Disconnect();
        }

        // -- construction ----------------------------------------------------

        /// <summary>
        /// The whole load pipeline, callable with or without a service.
        /// </summary>
        public void BuildWorld(SiteInfo site, TurbineInfo[] turbines)
        {
            if (_ready)
            {
                // Rebuilding would leave the first field of machines orphaned in
                // the scene, with clients still pointing at the old rigs.
                Debug.LogWarning("[VRAR] site world already built; ignoring a second call");
                return;
            }

            Site = site;
            _turbines.Clear();

            // Register the machines with the app state: it is what
            // <see cref="Select"/> validates against, so a world that never told
            // it the fleet could never pick anything out of it.
            _app?.SelectSite(site, turbines);

            var holder = new GameObject("SiteWorld");
            holder.transform.SetParent(transform, false);

            BuildLighting(holder.transform);

            var positions = new List<Vector2>();
            foreach (TurbineInfo turbine in turbines)
            {
                if (turbine != null)
                {
                    positions.Add(turbine.GroundPosition);
                }
            }

            _terrainCenter = SiteTerrain.Center(site, positions);
            _terrainExtent = SiteTerrain.Extent(site, positions);
            _terrain = SiteTerrain.Build(site, positions, GroundMaterial(), holder.transform);

            _turbineRoot = new GameObject("Turbines").transform;
            _turbineRoot.SetParent(holder.transform, false);

            // Machines stand at their site position; the pad under each one is
            // flat at its own ground height, so this cannot float or sink.
            for (int i = 0; i < turbines.Length; i++)
            {
                TurbineInfo turbine = turbines[i];
                if (turbine == null)
                {
                    continue;
                }

                Vector2 ground = turbine.GroundPosition;
                float y = SiteTerrain.HeightAt(site, positions, ground.x, ground.y);
                var position = new Vector3(ground.x, y, ground.y);
                float yaw = site != null ? site.wind_dir : 0f;

                TurbineRig rig = TurbineFactory.Build(turbine.id, position, yaw, _turbineRoot);
                TurbineClient client = rig.gameObject.AddComponent<TurbineClient>();
                client.Bind(_app.Endpoint, turbine.id, rig);

                Transform anchor = rig.transform.Find("DriveTrain") is Transform driveTrain
                    ? driveTrain
                    : rig.transform;
                TurbineBeacon beacon = TurbineBeacon.Attach(
                    anchor, turbine.id, FleetRisk.ColorFor(null));

                _turbines.Add(new TurbineView
                {
                    Info = turbine,
                    WorldPosition = position,
                    Rig = rig,
                    Client = client,
                    Beacon = beacon
                });
            }

            SpawnAvatar(holder.transform);
            if (_app != null && _app.SelectedTurbineId.Length == 0)
            {
                _app.SelectTurbine(_turbines.Count > 0 ? _turbines[0].Id : string.Empty);
            }

            _panel = gameObject.AddComponent<SiteFleetPanel>();
            _panel.Bind(this);
            _panel.SelectionRequested += id => Select(id);

            _ready = true;
        }

        /// <summary>
        /// Start talking to the service: the fleet ranking, the per-turbine
        /// clients and the alert stream. Split from
        /// <see cref="BuildWorld"/> so the load pipeline is testable with no
        /// network at all — building a world and streaming one are different jobs.
        /// </summary>
        public void StartStreaming()
        {
            if (_streaming)
            {
                return;
            }

            _events = transform.gameObject.GetComponent<EventStreamClient>() ?? transform.gameObject.AddComponent<EventStreamClient>();
            _events.Connect(_app.Endpoint, Site?.id);
            _events.AlertReceived -= HandleAlert;
            _events.AlertReceived += HandleAlert;

            _app.Fleet.RiskUpdated -= ApplyRisk;
            _app.Fleet.RiskUpdated += ApplyRisk;
            _app.Fleet.StartPolling();
            _app.Fleet.Refresh();

            _streaming = true;
            UpdateAttention();
        }

        private static void BuildLighting(Transform parent)
        {
            var lights = new GameObject("Lighting").transform;
            lights.SetParent(parent, false);

            var sunObject = new GameObject("Sun");
            sunObject.transform.SetParent(lights, false);
            var sun = sunObject.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = 1.3f;
            sun.color = new Color(1f, 0.97f, 0.9f);
            sunObject.transform.rotation = Quaternion.Euler(48f, 140f, 0f);

            var fillObject = new GameObject("Fill");
            fillObject.transform.SetParent(lights, false);
            var fill = fillObject.AddComponent<Light>();
            fill.type = LightType.Directional;
            fill.intensity = 0.45f;
            fill.color = new Color(0.72f, 0.82f, 1f);
            fillObject.transform.rotation = Quaternion.Euler(35f, -70f, 0f);

            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.48f, 0.55f, 0.64f);
            RenderSettings.ambientEquatorColor = new Color(0.32f, 0.34f, 0.33f);
            RenderSettings.ambientGroundColor = new Color(0.15f, 0.16f, 0.15f);
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogStartDistance = 400f;
            RenderSettings.fogEndDistance = 1600f;
            RenderSettings.fogColor = new Color(0.62f, 0.70f, 0.80f);
        }

        private Material GroundMaterial()
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit")
                             ?? Shader.Find("Standard")
                             ?? Shader.Find("Sprites/Default");
            var material = new Material(shader) { name = "SiteGround" };
            if (material.HasProperty("_BaseColor"))
            {
                material.SetColor("_BaseColor", new Color(0.29f, 0.34f, 0.25f));
            }

            if (material.HasProperty("_Smoothness"))
            {
                material.SetFloat("_Smoothness", 0.05f);
            }

            return material;
        }

        private void SpawnAvatar(Transform parent)
        {
            if (_turbines.Count == 0)
            {
                return;
            }

            Vector2 ground = _turbines[0].Info.GroundPosition;
            Vector3 spawn = SiteTerrain.SpawnPoint(Site, Positions(), ground);
            Vector3 look = _turbines[0].WorldPosition + Vector3.up * TeleportHeight;
            _avatar = PlayerAvatar.Create(spawn, look, parent);
            _avatar.SetDroneMode(false);
        }

        private List<Vector2> Positions()
        {
            var positions = new List<Vector2>();
            foreach (TurbineView view in _turbines)
            {
                positions.Add(new Vector2(view.WorldPosition.x, view.WorldPosition.z));
            }

            return positions;
        }

        private static TurbineInfo[] FallbackTurbines(SiteInfo site)
        {
            var turbines = new List<TurbineInfo>();
            string[] ids = site?.turbine_ids;
            if (ids == null || ids.Length == 0)
            {
                return turbines.ToArray();
            }

            for (int i = 0; i < ids.Length; i++)
            {
                turbines.Add(new TurbineInfo
                {
                    id = ids[i],
                    site_id = site.id,
                    position = new TurbinePosition { x = (i % 4) * 430f, y = (i / 4) * 430f },
                    noise_level = 1f
                });
            }

            return turbines.ToArray();
        }

        // -- runtime ---------------------------------------------------------

        private void Update()
        {
            if (!_ready)
            {
                return;
            }

            _attentionTimer -= Time.deltaTime;
            if (_attentionTimer > 0f)
            {
                return;
            }

            _attentionTimer = AttentionIntervalSeconds;
            UpdateAttention();
        }

        /// <summary>
        /// Who gets a full frame right now.
        ///
        /// The selected turbine runs at 4 Hz, its visible neighbours at 1 Hz, and
        /// the rest stay on the fleet beacon alone. Distance is measured from the
        /// operator, not the selection: walking away from a machine is the point at
        /// which the world should stop paying for it.
        /// </summary>
        private void UpdateAttention()
        {
            if (!_streaming || _turbines.Count == 0)
            {
                return;
            }

            string selected = SelectedTurbineId;
            Vector3 origin = AvatarPosition;

            foreach (TurbineView view in _turbines)
            {
                float distance = (view.WorldPosition - origin).magnitude;
                TurbineAttention attention = TurbineAttention.None;
                if (view.Id == selected)
                {
                    attention = TurbineAttention.Selected;
                }
                else if (distance <= FullFrameRadius)
                {
                    attention = TurbineAttention.Nearby;
                }

                view.Client?.SetAttention(attention);
            }
        }

        private void ApplyRisk()
        {
            if (!_ready)
            {
                return;
            }

            FleetRiskPayload risk = _app.Fleet.RiskPayload;
            if (risk == null)
            {
                return;
            }

            foreach (TurbineView view in _turbines)
            {
                view.Row = risk.Row(view.Id);
                view.Beacon?.SetRow(view.Row);
            }
        }

        private void HandleAlert(FleetAlert alert)
        {
            if (alert == null)
            {
                return;
            }

            _alerts.Insert(0, alert);
            while (_alerts.Count > 8)
            {
                _alerts.RemoveAt(_alerts.Count - 1);
            }
        }

        // -- operator commands ----------------------------------------------

        public bool Select(string turbineId)
        {
            return _app != null && _app.SelectTurbine(turbineId);
        }

        /// <summary>Stand the operator next to a machine, turned toward it.</summary>
        public bool TeleportTo(string turbineId)
        {
            TurbineView view = Find(turbineId);
            if (view == null || _avatar == null)
            {
                return false;
            }

            Vector3 away = view.WorldPosition;
            Vector2 direction = new Vector2(away.x - _terrainCenter.x, away.z - _terrainCenter.y);
            if (direction.sqrMagnitude < 1f)
            {
                direction = new Vector2(0f, 1f);
            }

            direction.Normalize();
            Vector2 ground = new Vector2(away.x, away.z) + direction * TeleportOffset;
            float y = SiteTerrain.HeightAt(Site, Positions(), ground.x, ground.y);
            var feet = new Vector3(ground.x, y + 0.2f, ground.y);
            Vector3 look = view.WorldPosition + Vector3.up * TeleportHeight;

            _avatar.TeleportTo(feet, look);
            Select(turbineId);
            UpdateAttention();
            return true;
        }

        public void ReturnToMap()
        {
            if (_returning)
            {
                return;
            }

            _returning = true;
            StartCoroutine(ReturnRoutine());
        }

        private IEnumerator ReturnRoutine()
        {
            _events?.Disconnect();
            foreach (TurbineView view in _turbines)
            {
                view.Client?.Cancel();
            }

            yield return SceneFlow.ReturnToSiteSelect();
            _returning = false;
        }

        private TurbineView Find(string turbineId)
        {
            foreach (TurbineView view in _turbines)
            {
                if (view.Id == turbineId)
                {
                    return view;
                }
            }

            return null;
        }

        /// <summary>Worst-first, the order the panel owes the operator.</summary>
        public List<TurbineView> Sorted(List<TurbineView> turbines)
        {
            var sorted = new List<TurbineView>(turbines);
            sorted.Sort((left, right) =>
            {
                float riskRight = right.Health;
                float riskLeft = left.Health;
                return riskLeft.CompareTo(riskRight);
            });

            return sorted;
        }
    }
}