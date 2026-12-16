# Kiri '94 Racemod

Model and textures by Daniel Zhabotinsky, from Sketchfab:
https://sketchfab.com/3d-models/none-64d5d6f074a84717ac6d764f35c95285

Licence: CC Attribution (CC BY 4.0). Credit it in the root `CREDITS.md`, the M menu's
Credits tab (`Credits.cs`) and `docs/steam-credits.txt`, like the Saba.

- `source/KIRI94RM.fbx`: the original download (textures in `textures/`).
- `kiri94rm_rigged.fbx`: rigged for FourWheelVehicle by `tools/blender/rig_car.py`
  (rig_car.py (unchanged); part prefix `KIRI95_`): bones root, wheel_*, wheel_*_steer, wheel_*_spin,
  steering_wheel, plus a collision_hull box (excluded by the vmdl; the prefab uses a BoxCollider).
- Measured in Blender (inches, model space): wheels radius 12.4, width 11.5;
  steering wheel at 12.18,13,32.43. Seat, hands and pedals are estimates from the interior
  geometry; tune them live (car-setup skill, step 4).
- The paint colour is the FBX material's base colour, as `g_vColorTint` in `materials/body.vmat`
  (the body texture is a plain white sheet).
