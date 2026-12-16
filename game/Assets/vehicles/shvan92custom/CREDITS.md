# Shvan 92 Custom

Model and textures by Daniel Zhabotinsky, from Sketchfab:
https://sketchfab.com/3d-models/none-46ebb084bed64843b8311d87fb0459d4

Licence: CC Attribution (CC BY 4.0). Needs crediting like the Saba: root `CREDITS.md`,
the M menu's Credits tab (`Credits.cs`) and `docs/steam-credits.txt`.

- `source/Shvan92_INF.fbx`: the original download; `textures/`: its textures, unchanged.
- `shvan92custom_rigged.fbx`: rigged for FourWheelVehicle by
  `tools/blender/rig_car.py -- source/Shvan92_INF.fbx shvan92custom_rigged.fbx --recenter`
  (bones root, wheel_*, wheel_*_steer, wheel_*_spin, steering_wheel, plus a
  collision_hull box the vmdl leaves out).
