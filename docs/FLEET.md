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

On first launch `Boot` asks for the telemetry service URL, prefilled with
`http://127.0.0.1:8000`. The URL is validated and remembered on the device, so
later launches open straight into the map. Change it from **Backend** in the map
footer (or in the in-world fleet panel): the fleet ranking, the turbine clients
and the alert stream all rebind without a restart. `-vrar-configure` asks again
even when a URL is already saved, and `-vrar-endpoint` still wins for development.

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
| `B` | on the map: edit the backend URL |
| `Shift` | run |
| `Space` | jump |
| mouse | look (the pointer is captured while playing) |
| `Esc` | release the pointer so the HUD can be clicked (in the turbine view: return to the operator) |
| `C` | first / third person (the operator, not the drone) |
| `V` | swap the operator for the drone (and back); in flight `Shift` boosts, `Option`/`Alt` climbs, `Ctrl` dives |
| `P` | near a machine: open its component view |
| `Tab`, `←` `→`, `1-5` | in the turbine view: cycle or pick a component |

Drone mode is the old free-fly camera, kept on purpose: covering the distance
between machines is a flight, not a walk, and the operator's own view follows
them into it. `V` now swaps the body rather than just the handling: the operator
is hidden and `Resources/Drone/Spaceship.glb` — the hull supplied for the site —
takes their place. The same key swaps them back. `WASD` flies, `Shift` boosts the
horizontal leg, `Option`/`Alt` climbs and `Ctrl` dives (`Q`/`E` still work, for
hands that learned the old free-fly), and the machine hovers with a finger-width
of bob so it does not read as a prop stuck to the lens. The hull is scaled from
its measured bounds, not its file units: the download is eleven metres across.

The chase lens sits behind the hull and looks at a point just above it, so the
drone rides under the crosshair instead of filling the shot. That point is on
the aim line, so the view follows the look exactly while the boom is free — and
when the operator aims up at a nacelle from the ground, the view stops climbing
rather than burying itself in the grass, and the drone stays in the shot. That
is the point of watching it rather than wearing it.

Walking is a `CharacterController` and the third-person
camera is a boom behind the shoulder — first or third person, but not Starter
Assets or Cinemachine: the pilot stays zero-paid-asset, and the player must
exist in a headless test with no imported input asset. Input still goes through
the Input System devices, so overlaying XR bindings does not require a package.
The boom follows yaw only and the pitch aims the lens: a boom that also followed
the pitch swung down into the hillside whenever the operator looked up at a
nacelle, and the terrain cast then held the camera at ankle height and pumped it
in and out while they ran. Its length is eased, its position never allowed below
the ground under it, and it pulls in at once when something blocks it.

The body is a rigged humanoid, `Resources/Character/Worker.glb` — the Quaternius
"Worker" site technician (CC0), a hi-vis vest and hard hat rather than the
military model the world started with — imported by `Unity glTFast`, scaled to
the controller height and driven by its `Idle`, `Walk` and `Run` clips through a
`PlayableGraph` mixer weighted by the speed the walk actually produced. The pack
ships 24 clips, so clips are matched by exact name first: a substring match on
"idle" would have chosen `Idle_Gun` and handed the operator a rifle. Third person
shows the body; first person hides it rather than putting the camera inside the
head. If the model or the importer is missing, the old capsule is built instead,
so a bare checkout still runs.

The model ships no jump clip, so the jump is a real pose rather than a walk cycle
carried through the air: in `LateUpdate`, after the graph has written the bones,
the knees tuck on the way up, the legs reach down on the way down, the arms come
out for balance, and the landing is taken in the knees. The bones are found by
name and both rig conventions are understood (`LeftUpLeg` from Mixamo,
`UpperLeg.L` from the Blender export), so a body swap does not quietly turn the
jump back into a standing pose. Locomotion fades out while airborne, and falling
uses 1.5 g so the arc does not hang.

The pose is applied as an offset from the animated pose, not painted onto the
bones: before each frame's swings the bones are put back the way the clips left
them. That sounds over-careful and is not — Unity does not rewrite an animation
channel whose curve is constant, and the worker's abdomen is a fixed tilt in all
three clips, so a swing written there stayed for the next frame to add to. The
torso wound round by a third of a turn during a jump and was still twisted after
landing. `RestoreAnimationPose` keeps the lean a lean, and a PlayMode test now
holds the upper body to it.

Walking close to a machine raises a plate: press `P` for the turbine view. It is
the MVP's own reading of a machine — the component panel on the right, `Tab`
cycling the parts, the camera flying to whichever one is focused while everything
else fades to a shell — but it uses the operator's camera and their side of the
turbine, and `Esc` hands body and pointer back. The component panel is hidden
while walking, so `Tab` and `Esc` only mean something once a machine is open. The
site's "Go to" button already stands the operator inside the prompt's 120 m
radius; the spawn point is further out, so a world never opens with a prompt. The
view shares its framing maths with the MVP (`ComponentFraming`), which is what
keeps the two from drifting apart when one is tuned.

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