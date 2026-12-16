# Lightbody '90 MD Tow Truck

Model and textures by Daniel Zhabotinsky, from Sketchfab:
https://sketchfab.com/3d-models/none-5cba208001c64e8ea164f89e4dde91e7

Licence: CC Attribution (CC BY 4.0). Needs crediting like the Saba: root `CREDITS.md`,
the M menu's Credits tab (`Credits.cs`) and `docs/steam-credits.txt`.

- `source/Utility90_Towtruck.fbx`: the original download; `textures/`: its textures, unchanged.
- `lightbody90tow_rigged.fbx`: rigged for FourWheelVehicle by
  `tools/blender/rig_car.py -- source/Utility90_Towtruck.fbx lightbody90tow_rigged.fbx --recenter`
  (bones root, wheel_*, wheel_*_steer, wheel_*_spin, steering_wheel, plus a
  collision_hull box the vmdl leaves out).
