# Phase 5: site selection, world loading and avatar

Three sites, twenty turbines, one operator. The client stops showing *a*
turbine and starts showing a *site*: you pick a site from the map, spawn in it,
walk between the machines and read the fleet's risk ranking as a panel and a
set of beacons.

Scene flow:

```
Boot (persistent managers)
  └─ SiteSelect             choose a site; cards read /api/sites + /api/fleet/risk
       └─ SiteWorld         loaded additively while SiteSelect stays alive
            └─ SiteSelect   returns: the world unloads, the map comes back
```

## Run it

Two terminals, as for the single-turbine
[PoC](POC.md):

```bash
cd tools/telemetry && uv run uvicorn telemetry.main:app --port 8000 --reload
```

Build the three scenes from code, then open `Boot`:

```bash
Unity -batchmode -quit -projectPath . \
  -executeMethod Vrar.EditorTools.FleetSceneBuilder.BuildFromCommandLine
```

The Editor menu **VRAR → Phase 5 → Build Scene Set** does the same from the GUI.
`Boot` is first in the build list, so a build opens the map.

### Skip the map

```
-vrar-site site-b            # jump straight into a site (also VRAR_SITE_ID)
-vrar-endpoint http://host:8000
-vrar-sample                 # replay the bundled frames when no service is running
```

## Controls

| Key | |
| --- | --- |
| `WASD` | walk |
| `Shift` | run |
| `Space` | jump |
| right-drag | look |
| `C` | first / third person |
| `V` | drone mode (free-fly, `Q`/`E` down/up) |

Drone mode is the old free-fly camera, kept on purpose: covering the distance
between machines is a flight, not a walk, and the camera the operator was using
follows them into it. Walking is a `CharacterController` and the third-person
camera is a boom behind the shoulder — first or third person, but not Starter
Assets or Cinemachine: the pilot stays zero-paid-asset, and the player must
exist in a headless test with no imported input asset. Input still goes through
the Input System devices, so overlaying XR bindings does not require a package.

## Data policy

| Reader | Rate | Scope |
| --- | --- | --- |
| `FleetClient` | 2 s | `GET /api/fleet/risk`, all turbines in the site |
| `TurbineClient` | 4 Hz | selected turbine, `GET /api/turbines/{id}/state` |
| `TurbineClient` | 1 Hz | turbines within 150 m of the operator |
| `EventStreamClient` | stream | `GET /api/events?site={id}`, Server-Sent Events |

Distant machines are beacons, not streams: they take their colour from the fleet
ranking and cost one row. A rig refuses a frame whose `turbine_id` is not its
own, so one machine can never show another's health.

## Terrain

`SiteTerrain` generates the ground as a pure function of world position, seeded
by the site's `terrain_seed` — three sites, three landscapes — and flattens a pad
at each turbine's natural height, so a machine stands on level ground without the
whole farm meeting on one platform. The mesh is sampled from `HeightAt`, so the
collider, the camera framing and the spawn point can never disagree.

## Where things live

| Path | |
| --- | --- |
| `Assets/Scenes/Boot|SiteSelect|SiteWorld` | the three scenes, generated from code |
| `Assets/Scripts/Runtime/Bootstrap/` | `AppState`, scene flow, map and world controllers |
| `Assets/Scripts/Runtime/Fleet/` | wire models, `FleetClient`, `TurbineClient`, SSE |
| `Assets/Scripts/Runtime/Environment/SiteTerrain.cs` | seeded terrain and pads |
| `Assets/Scripts/Runtime/Presentation/SiteFleetPanel.cs` | risk list, teleport, minimap, alerts |
| `Assets/Scripts/Runtime/Turbine/TurbineFactory.cs` | one machine at one position |

## Tests

```bash
Unity -batchmode -nographics -projectPath . -runTests -testPlatform PlayMode \
  -testResults /tmp/results.xml
```

The Phase-5 suite (`FleetContractTests`, `EventStreamParserTests`,
`SiteTerrainTests`, `SiteWorldTests`, `PlayerAvatarTests`) runs without a
service. Two tests fail on the baseline of this project and are unrelated to
this phase: `FocusFlightTests` convergence and `SceneRigTests` camera framing,
plus two `FocusIsolationTests` cases that expect a `Ground` object in the rig.