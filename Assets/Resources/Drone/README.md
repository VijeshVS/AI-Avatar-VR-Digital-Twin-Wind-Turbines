# Drone body

`Spaceship.glb` is the flying body the operator turns into with `V`: one mesh,
one atlas, no skeleton and no clips. It is loaded at runtime from
`Resources/Drone/Spaceship`; if the file is missing, the drone key falls back to
the old behaviour — the operator keeps their body and only the camera flies.

Source: `Spaceship_FernandoTheFlamingo.gltf`, supplied for this project (the
glTF carries no author or licence fields, so nothing is claimed here). The
download is a self-contained `.gltf` whose buffer is a data URI; `Spaceship.glb`
is the same file repacked as a single binary glTF, so `Resources` loads one asset
with no side files. The atlas texture is embedded in the buffer and imported by
`Unity glTFast` with the model.

The hull is authored eleven metres across and nose-along-`+Z`. `PlayerAvatar`
scales it from its measured bounds to `_droneSpan` (1.9 m) and, if a future hull
is exported facing the other way, `_droneYaw` turns it.

The fleet defaults to the runtime survey quadcopter from `SurveyDroneModel`. Set the operator's
optional Drone Resource to `Drone/Spaceship` to use this legacy model.
