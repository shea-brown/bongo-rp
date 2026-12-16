# Lightbody '90 MD Pickup

Model and textures by Daniel Zhabotinsky, from Sketchfab:
https://sketchfab.com/3d-models/none-3b3ac59245c44872b06ad85673be9643

Licence: CC Attribution (CC BY 4.0). Needs crediting like the Saba: root `CREDITS.md`,
the M menu's Credits tab (`Credits.cs`) and `docs/steam-credits.txt`.

- `source/Utility90_Pickup.fbx`: the original download; `textures/`: its textures, unchanged.
- `lightbody90pickup_rigged.fbx`: rigged for FourWheelVehicle by
  `tools/blender/rig_car.py -- source/Utility90_Pickup.fbx lightbody90pickup_rigged.fbx --recenter`
  (bones root, wheel_*, wheel_*_steer, wheel_*_spin, steering_wheel, plus a
  collision_hull box the vmdl leaves out).
