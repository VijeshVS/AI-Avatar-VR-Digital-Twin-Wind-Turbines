# Player character

`Worker.glb` is the rigged humanoid used as the operator's body in the site
world: a site technician in a hi-vis vest and hard hat, with a plain
`Idle` / `Walk` / `Run` set (and 21 more clips the world does not use). It is
loaded at runtime from `Resources/Character/Worker`.

Source: the "Worker" outfit from the **Ultimate Modular Men Pack** by Quaternius
(<https://quaternius.com/packs/ultimatemodularcharacters.html>), CC0 1.0 — free
for commercial use, no attribution required. The download ships the character as
`.gltf` with an embedded buffer; `Worker.glb` is the same file repacked as a
single binary glTF so `Resources` loads one asset with no side files. The
local version tunes the material roughness and colours for the operator's
hard hat, high-visibility vest, work trousers and boots, and adds a procedural
woven normal map to cloth. The original skinning and animations are preserved.

The rig uses Blender bone names (`UpperLeg.L`, `LowerArm.R`, …), not Mixamo's
(`LeftUpLeg`, `LeftForeArm`). `PlayerAvatar.CacheJumpBones` matches both, so the
procedural jump pose still works if the body is swapped again.

The previous body, `Soldier.glb` (the three.js examples' Mixamo "Swat"
character), is kept out of `Resources` under `Assets/Art/Characters` so its
`Idle`/`Walk`/`Run` clips cannot collide with the worker's when the folder is
scanned.

If the model or the `Unity glTFast` package is missing, `PlayerAvatar` falls
back to the capsule body it used before, so the site world still runs.
