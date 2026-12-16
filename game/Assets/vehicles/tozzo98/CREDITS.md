# Tozzo '98

Model and textures by Daniel Zhabotinsky, from Sketchfab:
https://sketchfab.com/3d-models/none-d43bb748da364af2b3f0a9348365f0fb

Licence: CC Attribution (CC BY 4.0). Credit it in the root `CREDITS.md`, the M menu's
Credits tab (`Credits.cs`) and `docs/steam-credits.txt`, like the Saba.

- `source/Tozzo98.fbx`: the original download (textures in `textures/`).
- `tozzo98_rigged.fbx`: rigged for FourWheelVehicle by `tools/blender/rig_car_renamed.py`
  (rig_car_renamed.py WheelStock_=Wheel_ SW=Steering_Wheel; part prefix `Tozzo98_`): bones root, wheel_*, wheel_*_steer, wheel_*_spin,
  steering_wheel, plus a collision_hull box (excluded by the vmdl; the prefab uses a BoxCollider).
- Measured in Blender (inches, model space): wheels radius 12.0, width 8.9;
  steering wheel at 17.96,13.72,29.17. Seat, hands and pedals are estimates from the interior
  geometry; tune them live (car-setup skill, step 4).
- The paint colour is the FBX material's base colour, as `g_vColorTint` in `materials/body.vmat`
  (the body texture is a plain white sheet).
