"""
Run tools/blender/rig_car.py on a model whose part names differ from the ones it matches, without
copying or editing it. Renames parts right after the FBX import, then runs rig_car.py unchanged:

  blender --background --python tools/blender/rig_car_renamed.py -- <in.fbx> <out.fbx> <prefix> OLD=NEW ...

Each OLD=NEW renames a part whose name starts with <prefix>OLD to <prefix>NEW plus the rest of its name.
Daniel Zhabotinsky's cars name their parts slightly differently from the Saba, e.g.
  Tozzo98:  WheelStock_=Wheel_ SW=Steering_Wheel
  Duke69:   WhellStock_=Wheel_          (sic: "Whell")
  Lolita91, Gallo99: WheelStock_=Wheel_
Written 2026-12-14 for the cars-b batch (Tozzo '98, Lolita '91, Duke '69, JDM Sport '99).
"""
import bpy, os, runpy, sys

args = sys.argv[sys.argv.index("--") + 1:]
prefix = args[2]
renames = [a.split("=", 1) for a in args[3:] if "=" in a]

_real = bpy.ops.import_scene

class _ImportShim:
    def fbx(self, *a, **kw):
        result = _real.fbx(*a, **kw)
        for o in bpy.context.scene.objects:
            for old, new in renames:
                if o.name.startswith(prefix + old):
                    renamed = prefix + new + o.name[len(prefix + old):]
                    print("RENAME", o.name, "->", renamed)
                    o.name = renamed
                    break
        return result

    def __getattr__(self, name):
        return getattr(_real, name)

# bpy.ops resolves operator groups through a module __getattr__, so a real attribute takes precedence
bpy.ops.import_scene = _ImportShim()
try:
    runpy.run_path(os.path.join(os.path.dirname(os.path.abspath(__file__)), "rig_car.py"), run_name="__main__")
finally:
    bpy.ops.import_scene = _real
