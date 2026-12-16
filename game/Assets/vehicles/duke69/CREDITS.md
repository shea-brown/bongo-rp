# Duke '69

Model and textures by Daniel Zhabotinsky, from Sketchfab:
https://sketchfab.com/3d-models/none-46fed79f600c4fc69e060991f9e3e4f9

Licence: CC Attribution (CC BY 4.0). Credit it in the root `CREDITS.md`, the M menu's
Credits tab (`Credits.cs`) and `docs/steam-credits.txt`, like the Saba.

- `source/Duke_69.fbx`: the original download (textures in `textures/`).
- `duke69_rigged.fbx`: rigged for FourWheelVehicle by `tools/blender/rig_car_renamed.py`
  (rig_car_renamed.py WhellStock_=Wheel_; part prefix `Duke69_`): bones root, wheel_*, wheel_*_steer, wheel_*_spin,
  steering_wheel, plus a collision_hull box (excluded by the vmdl; the prefab uses a BoxCollider).
- Measured in Blender (inches, model space): wheels radius 12.4, width 10.5;
  steering wheel at 12.77,13.35,33.76. Seat, hands and pedals are estimates from the interior
  geometry; tune them live (car-setup skill, step 4).
- The Duke download has no `Generic_bodymat_dif.jpg` (the plain white paint sheet the body material
  uses); `textures/Generic_bodymat_dif.jpg` is the identical file from the same author's Tozzo '98
  download (CC BY 4.0). The paint colour is the FBX material's, as a tint in `materials/body.vmat`.
