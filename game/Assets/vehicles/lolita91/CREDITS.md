# Lolita '91

Model and textures by Daniel Zhabotinsky, from Sketchfab:
https://sketchfab.com/3d-models/none-128691a403ec4dd5af28c2e7c9037a3a

Licence: CC Attribution (CC BY 4.0). Credit it in the root `CREDITS.md`, the M menu's
Credits tab (`Credits.cs`) and `docs/steam-credits.txt`, like the Saba.

- `source/Lolita91.fbx`: the original download (textures in `textures/`).
- `lolita91_rigged.fbx`: rigged for FourWheelVehicle by `tools/blender/rig_car_renamed.py`
  (rig_car_renamed.py WheelStock_=Wheel_; part prefix `Lolita91_`): bones root, wheel_*, wheel_*_steer, wheel_*_spin,
  steering_wheel, plus a collision_hull box (excluded by the vmdl; the prefab uses a BoxCollider).
- Measured in Blender (inches, model space): wheels radius 11.4, width 8.3;
  steering wheel at 6.88,13.44,27.54. Seat, hands and pedals are estimates from the interior
  geometry; tune them live (car-setup skill, step 4).
- The paint colour is the FBX material's base colour, as `g_vColorTint` in `materials/body.vmat`
  (the body texture is a plain white sheet).
