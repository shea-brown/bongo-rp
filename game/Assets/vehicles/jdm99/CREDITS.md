# JDM Sport '99

Model and textures by Daniel Zhabotinsky, from Sketchfab:
https://sketchfab.com/3d-models/none-6dd4ae19c454414d9eed2bc524515d78

Licence: CC Attribution (CC BY 4.0). Credit it in the root `CREDITS.md`, the M menu's
Credits tab (`Credits.cs`) and `docs/steam-credits.txt`, like the Saba.

- `source/Gallo99.fbx`: the original download (textures in `textures/`).
- `jdm99_rigged.fbx`: rigged for FourWheelVehicle by `tools/blender/rig_car_renamed.py`
  (rig_car_renamed.py WheelStock_=Wheel_; part prefix `Gallo99_`): bones root, wheel_*, wheel_*_steer, wheel_*_spin,
  steering_wheel, plus a collision_hull box (excluded by the vmdl; the prefab uses a BoxCollider).
- Measured in Blender (inches, model space): wheels radius 12.8, width 10.4;
  steering wheel at 12.97,13.88,30.95. Seat, hands and pedals are estimates from the interior
  geometry; tune them live (car-setup skill, step 4).
- The paint colour is the FBX material's base colour, as `g_vColorTint` in `materials/body.vmat`
  (the body texture is a plain white sheet).
