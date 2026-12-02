using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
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
        // The initial spawn stands further back (SiteTerrain.SpawnPoint) to fit the
        // rotor; "go to" is a closer look at the machine the operator picked.
        private const float TeleportOffset = 110f;
        private const float TeleportHeight = 55f;

        private readonly List<TurbineView> _turbines = new List<TurbineView>();
        private readonly List<FleetAlert> _alerts = new List<FleetAlert>();

        private AppState _app;
        private Transform _turbineRoot;
        private Transform _worldRoot;
        private GameObject _terrain;
        private IGroundQuery _ground;
        private PlayerAvatar _avatar;
        private EventStreamClient _events;
        private SiteFleetPanel _panel;
        private HudOverlay _hud;
        private TurbineInspection _inspection;
        private WorldAudio _audio;
        private string _hudTurbineId = string.Empty;
        private Vector2 _terrainCenter;
        private float _terrainExtent;
        private float _attentionTimer;
        private bool _ready;
        private bool _dressed;
        private bool _streaming;
        private bool _returning;

        public bool IsReady => _ready;

        /// <summary>True once the landscape dressing has finished building.</summary>
        public bool Dressed { get; private set; }
        public AppState AppState => _app;
        public SiteInfo Site { get; private set; }
        public string SelectedTurbineId => _app != null ? _app.SelectedTurbineId : string.Empty;

        public List<TurbineView> Turbines => _turbines;
        public Vector3 AvatarPosition => _avatar != null ? _avatar.transform.position : Vector3.zero;
        public PlayerAvatar Avatar => _avatar;
        public Vector3 SiteCenter => _terrainCenter;
        public float SiteExtent => _terrainExtent;
        public IReadOnlyList<FleetAlert> RecentAlerts => _alerts;

        /// <summary>The proximity prompt and the MVP-style component view, when built.</summary>
        public TurbineInspection Inspection => _inspection;

        /// <summary>The component readout, so the fleet panel can stay clear of it.</summary>
        public HudOverlay Hud => _hud;

        /// <summary>The footstep, drone, turbine and herd soundscape, when dressed.</summary>
        public WorldAudio Audio => _audio;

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
                    if (!ok || payload == null)
                    {
                        return;
                    }

                    // Opening the world directly (no map) leaves only a site id in
                    // the app state. The payload carries the real record, and the
                    // terrain seed and wind direction come from it.
                    if (payload.site != null)
                    {
                        Site = payload.site;
                    }

                    if (payload.turbines != null)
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
            DressWorld();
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

            if (_app != null)
            {
                _app.EndpointChanged += HandleEndpointChanged;
            }
        }

        private void OnDisable()
        {
            if (_app != null && _app.Fleet != null)
            {
                _app.Fleet.RiskUpdated -= ApplyRisk;
            }

            if (_app != null)
            {
                _app.EndpointChanged -= HandleEndpointChanged;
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
            _worldRoot = holder.transform;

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

            // One answer to "how high is the ground here", shared by the terrain,
            // the scatterers and the flying drone: a raycast would find the turbine
            // it is flying past and mistake a blade for the ground.
            _ground = new SiteGround(site, positions);

            _terrain = SiteTerrain.Build(site, positions, EnvironmentMaterials.Terrain ?? GroundMaterial(),
                holder.transform);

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
            _panel.SelectionRequested += id =>
            {
                // While a machine is open, the fleet list is context, not a
                // navigator: the readout and camera belong to the machine in reach.
                if (_inspection == null || !_inspection.IsActive)
                {
                    Select(id);
                }
            };

            // The selected machine gets the MVP's own component readout, on the
            // right so it does not fight the fleet list for the left margin.
            _hud = gameObject.AddComponent<HudOverlay>();
            _hud.SetAnchorRight(true);
            _hud.SetWidth(640f);
            BindHudTurbine(_turbines.Count > 0 ? _turbines[0].Id : string.Empty);

            // Walking shows the world, not a component panel: the readout and Tab
            // belong to the inspection view, which P opens at the machine in reach.
            _hud.SetPanelEnabled(false);
            _hud.SetOperatorView(true);

            _inspection = gameObject.AddComponent<TurbineInspection>();
            _inspection.Bind(_avatar, _hud, _turbines, id => Select(id));

            _ready = true;
        }

        /// <summary>
        /// Stand the MVP landscape on the site: the same HDRI sky, textured ground,
        /// conifers, boulders, tussock grass and herds, built around the operator's
        /// spawn instead of the PoC's single pad. Visual only — the world is already
        /// complete without it, which is why the load pipeline can be tested on its
        /// own.
        /// </summary>
        private void DressWorld()
        {
            if (_dressed || !_ready)
            {
                return;
            }

            _dressed = true;

            Vector3 anchor = _turbines.Count > 0 ? _turbines[0].WorldPosition : Vector3.zero;
            anchor.y = 0f;
            Vector3 viewpoint = AvatarPosition;
            IGroundQuery ground = _ground ?? new SiteGround(Site, Positions());

            // The machine the operator lands beside is guaranteed to be T1 at the
            // site origin, so the dressing is centred there rather than on the
            // fleet's centroid, which can be kilometres down the ridge.
            float reach = Mathf.Clamp(_terrainExtent, 1200f, 2000f);
            float area = (reach / 1150f) * (reach / 1150f);
            int conifers = Mathf.Min(1500, Mathf.RoundToInt(700f * area));
            int boulders = Mathf.Min(600, Mathf.RoundToInt(260f * area));

            // Every machine gets its own belt of trees. The main scatter only
            // reaches so far from T1, so on a site that runs two kilometres down
            // the ridge the far machines used to stand on bare ground.
            var belts = new List<Vector3>(Mathf.Max(0, _turbines.Count - 1));
            for (int i = 1; i < _turbines.Count; i++)
            {
                Vector3 belt = _turbines[i].WorldPosition;
                belt.y = 0f;
                belts.Add(belt);
            }

            GameObject props = LandscapeProps.Build(
                EnvironmentMaterials.ConiferFoliage,
                EnvironmentMaterials.ConiferBark,
                EnvironmentMaterials.BoulderRock,
                anchor, viewpoint, ground, KeepClear, reach, conifers, boulders, 120f,
                belts, 150, 620f);
            props.transform.SetParent(_worldRoot, true);

            // Grass is centred on the operator, not on the machine. The MVP's field
            // is spread across the whole map and read from a hundred metres up; the
            // operator here stands in it, and a field whose density falls off from a
            // pad behind the camera leaves the foreground as flat green. Density
            // follows the eye, the pads are still kept clear, and the blades are
            // scaled down to human height.
            var grassCentre = new Vector3(viewpoint.x, 0f, viewpoint.z);
            GameObject grass = GrassField.Build(EnvironmentMaterials.Grass, 26000,
                340f, 90f, grassCentre, viewpoint, ground, KeepClear, 4f, 0.35f);
            grass.transform.SetParent(_worldRoot, true);

            // Herds are authored for a camera framing a 140 m machine. The operator
            // here is two metres tall, so they are scaled into the world instead of
            // towering over it.
            GameObject herds = Livestock.Build(anchor, viewpoint, ground, KeepClear, 0.22f);
            herds.transform.SetParent(_worldRoot, true);

            // The soundscape is built last: it needs the operator, the machines and
            // the herds, and it synthesises its clips rather than importing them.
            _audio = gameObject.AddComponent<WorldAudio>();
            _audio.Bind(_avatar, _turbines);

            Dressed = true;
        }

        /// <summary>
        /// Ground the landscape must leave alone: a pad under a machine, and
        /// everything past the edge of the terrain mesh.
        ///
        /// The scatterers sample a square around the first turbine, but the
        /// terrain is a square around the fleet centroid. At a site whose machines
        /// run kilometres down the ridge those are not the same square, so without
        /// this check conifers and herds appear in mid-air beyond the mesh.
        /// </summary>
        private bool KeepClear(Vector3 point)
        {
            return IsOnTerrain(point) && IsClearOfMachines(point);
        }

        /// <summary>
        /// Whether a point sits inside the generated terrain square, with enough
        /// margin for the widest prop so a canopy never overhangs the mesh edge.
        /// </summary>
        public bool IsOnTerrain(Vector3 point)
        {
            const float edgeMargin = 80f;
            float limit = _terrainExtent - edgeMargin;
            return Mathf.Abs(point.x - _terrainCenter.x) <= limit &&
                   Mathf.Abs(point.z - _terrainCenter.y) <= limit;
        }

        private bool IsClearOfMachines(Vector3 point)
        {
            const float clearance = SiteTerrain.PadRadius + 4f;
            float sqr = clearance * clearance;

            foreach (TurbineView view in _turbines)
            {
                float dx = point.x - view.WorldPosition.x;
                float dz = point.z - view.WorldPosition.z;
                if (dx * dx + dz * dz < sqr)
                {
                    return false;
                }
            }

            return true;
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
            // The HDRI is the same sky the MVP scene is lit and framed against.
            EnvironmentMaterials.ApplySkybox();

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
            RenderSettings.fogEndDistance = 1800f;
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

            // The drone clamps to the terrain collider itself, not to a ray: the
            // mesh is the true ground, and a ray would also find the machine it is
            // flying past. Walking scatters still use the analytic height.
            _avatar.SetGround(_terrain != null ? _terrain.GetComponent<Collider>() : null);

            // Third person by default: the operator is a rigged character now, and
            // the establishing shot is worth showing them in. C drops to first
            // person, where the body is hidden so the camera is not inside a head.
            _avatar.SetFirstPerson(false);

            // Create only faces the walk direction; the pitch comes from the aim,
            // which is the whole difference between a machine in frame and eight
            // degrees of turf.
            _avatar.TeleportTo(spawn, look);

            // Playing: the mouse looks, WASD walks. Escape releases the pointer for
            // the HUD, and a click in the view takes it back.
            _avatar.SetCursorCaptured(true);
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
                    position = FallbackPosition(i, site.terrain_seed),
                    noise_level = 1f
                });
            }

            return turbines.ToArray();
        }

        /// <summary>
        /// A deterministic scatter for the offline fallback. The first machine
        /// keeps the site origin so the spawn stays anchored; the rest walk a
        /// golden-angle spiral with a little jitter, which keeps them clear of one
        /// another without the parade-ground grid the fallback used to draw.
        /// </summary>
        private static TurbinePosition FallbackPosition(int index, int seed)
        {
            if (index == 0)
            {
                return new TurbinePosition { x = 0f, y = 0f };
            }

            var random = new System.Random(seed * 7919 + index * 131);
            float angle = index * 2.39996323f + (float)random.NextDouble() * 0.8f;
            float radius = 430f * Mathf.Sqrt(index) + (float)random.NextDouble() * 180f;
            return new TurbinePosition
            {
                x = Mathf.Cos(angle) * radius,
                y = Mathf.Sin(angle) * radius
            };
        }

        // -- runtime ---------------------------------------------------------

        private void Update()
        {
            if (!_ready)
            {
                return;
            }

            UpdateCursor();
            UpdateHud();

            _attentionTimer -= Time.deltaTime;
            if (_attentionTimer > 0f)
            {
                return;
            }

            _attentionTimer = AttentionIntervalSeconds;
            UpdateAttention();
        }

        /// <summary>
        /// Playing means the mouse is captured: the view turns with the mouse, no
        /// button held. Escape hands the pointer back so the HUD can be clicked, and
        /// a click in the view takes it again — but only a click that misses both
        /// panels, or pressing "Go to" would grab the mouse back mid-press.
        /// </summary>
        private void UpdateCursor()
        {
            if (_avatar == null || _avatar.CursorCaptured)
            {
                return;
            }

            // The inspection view owns the pointer: it is free so the component
            // panel is clickable, and a click in the scene must not capture it and
            // hide the cursor out from under the switcher.
            if (_inspection != null && _inspection.IsActive)
            {
                return;
            }

            Mouse mouse = Mouse.current;
            if (mouse == null || !mouse.leftButton.wasPressedThisFrame)
            {
                return;
            }

            bool overPanel = (_hud != null && _hud.PointerOver) || (_panel != null && _panel.PointerOver);
            if (!overPanel)
            {
                _avatar.SetCursorCaptured(true);
            }
        }

        /// <summary>
        /// Follow the selection with the component readout: the fleet list can pick
        /// another machine at any time, and the HUD must be describing the one the
        /// beacons are highlighting, not the one it was built for.
        /// </summary>
        private void UpdateHud()
        {
            if (_hud == null)
            {
                return;
            }

            string selected = SelectedTurbineId;
            if (!string.IsNullOrEmpty(selected) && selected != _hudTurbineId)
            {
                // While the inspection view is open the readout belongs to the
                // machine in front of the operator, not to whatever the fleet list
                // was clicked to afterwards.
                bool locked = _inspection != null && _inspection.IsActive &&
                              selected != _inspection.InspectingTurbineId;
                if (!locked)
                {
                    BindHudTurbine(selected);
                }
            }

            TurbineView view = Find(_hudTurbineId);
            if (view == null)
            {
                return;
            }

            bool connected = view.Client != null && view.Client.Connected;
            string status = connected
                ? $"{Site?.DisplayName ?? "site"}  ·  {view.Id}"
                : $"offline  ·  {Site?.DisplayName ?? "site"}  ·  {view.Id}";
            _hud.SetFrame(view.Client?.LastFrame, connected, status);
        }

        private void BindHudTurbine(string turbineId)
        {
            TurbineView view = Find(turbineId);
            if (_hud == null || view == null)
            {
                return;
            }

            _hudTurbineId = turbineId;
            _hud.SetRig(view.Rig);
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

        /// <summary>
        /// The operator changed the backend from the in-world panel: point the
        /// alert stream and every machine's client at it without rebuilding the
        /// world. The map and the fleet ranking are already reconfigured by
        /// <see cref="AppState.SetEndpoint"/>.
        /// </summary>
        private void HandleEndpointChanged(string endpoint)
        {
            _events?.Connect(endpoint, Site?.id);

            foreach (TurbineView view in _turbines)
            {
                view.Client?.Bind(endpoint, view.Id, view.Rig);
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
            // Going to another machine is a walking action: close the inspection
            // view first so the camera and pointer come back to the operator.
            _inspection?.Exit();

            TurbineView view = Find(turbineId);
            if (view == null || _avatar == null)
            {
                return false;
            }

            Vector3 away = view.WorldPosition;
            Vector2 ground = new Vector2(away.x, away.z) + SiteTerrain.ViewBearing * TeleportOffset;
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
            _inspection?.Exit();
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
                // Ties break on the machine id so a healthy fleet does not
                // reshuffle between polls: List.Sort is not stable, and rows that
                // swap places while nothing has changed read as a glitch.
                int byHealth = left.Health.CompareTo(right.Health);
                return byHealth != 0 ? byHealth : string.CompareOrdinal(left.Id, right.Id);
            });

            return sorted;
        }
    }
}