# Slater MK1 '93

Model and textures by Daniel Zhabotinsky, from Sketchfab:
https://sketchfab.com/3d-models/none-8b0db2a59de243dab175090e3c9c98a7

Licence: CC Attribution (CC BY 4.0). Needs crediting like the Saba: root `CREDITS.md`,
the M menu's Credits tab (`Credits.cs`) and `docs/steam-credits.txt`.

- `source/Slatermk193.fbx`: the original download; `textures/`: its textures, unchanged.
- `slater93_rigged.fbx`: rigged for FourWheelVehicle by
  `tools/blender/rig_car.py -- source/Slatermk193.fbx slater93_rigged.fbx --recenter --yaw180`
  (bones root, wheel_*, wheel_*_steer, wheel_*_spin, steering_wheel, plus a
  collision_hull box the vmdl leaves out).
