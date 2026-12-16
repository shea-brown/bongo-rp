"""
Rig a car model for Sandbox's FourWheelVehicle (game/Code/Vehicles/FourWheelVehicle.Rig.cs,
game/Assets/vehicles/buggy/RIG.md). Run headless:

  blender --background --python tools/blender/rig_car.py -- <in.fbx> <out.fbx> [prefix] [--recenter] [--yaw180]

Parts are found by name, ignoring any model prefix and Blender/3ds Max number suffixes ("001", ".001"):
wheels  ..._Wheel_FL, ..._WheelSport_FL, ..._WheelStock_FL, ..._WheelCustom_FL (and FR, RL, RR)
calipers ..._Caliper*_FL / ..._Calipers_FL (optional)
steering wheel ..._Steering_Wheel / Steeringwheel (optional)
<prefix> (e.g. "Saba95_") is optional and only kept for the old command line.

Bones go where the parts are measured to be: root at the origin, per corner wheel_{c} and wheel_{c}_spin at the
tyre's centre (front also wheel_{c}_steer), steering_wheel at the wheel's centre. Every part is skinned 100% to one
bone (wheels to spin, calipers to steer/knuckle, steering wheel to its bone, the rest to root), everything is joined
into one mesh, and a body-sized box "collision_hull" is added (the vmdl excludes it; the prefab uses a BoxCollider).

The model must end up with its front on +X and its left on +Y (the vmdl's import_rotation [0,-90,0] then makes it
face +X in game). Options for models that don't:
  --yaw180    turn the model 180 degrees about Z (front on -X in the download)
  --recenter  move the model so the middle of the four wheels is at x = y = 0 and the lowest tyre touches z = 0
Front wheels modelled steered (posed at an angle) are turned straight about their centre first.

Written 2026-12-03 for the Saba pilot (docs/research-2026-12-03-car-models.md); generalised 2026-12-14 for
Daniel Zhabotinsky's other cars (Murphy, Lightbody, Shvan, Slater).
"""
import bpy, sys, re, math
from mathutils import Vector, Matrix

args = sys.argv[sys.argv.index("--") + 1:]
flags = {a for a in args if a.startswith("--")}
pos = [a for a in args if not a.startswith("--")]
src, dst = pos[0], pos[1]
prefix = pos[2] if len(pos) > 2 else ""

bpy.ops.wm.read_factory_settings(use_empty=True)
try:
    bpy.ops.import_scene.fbx(filepath=src)
except RuntimeError:
    # the Python importer refuses ASCII FBX; Blender's built-in (ufbx) importer reads it
    bpy.ops.wm.fbx_import(filepath=src)

meshes = [o for o in bpy.context.scene.objects if o.type == 'MESH']

# unparent without losing parent transforms (hinged hoods and boots hang off empties), then drop the empties
world = {o.name: o.matrix_world.copy() for o in meshes}
for o in meshes:
    o.parent = None
    o.matrix_world = world[o.name]
for o in list(bpy.context.scene.objects):
    if o.type != 'MESH':
        bpy.data.objects.remove(o, do_unlink=True)

# bake every part's transform into its vertices so world space = mesh space
bpy.ops.object.select_all(action='DESELECT')
for o in meshes:
    o.select_set(True)
bpy.context.view_layer.objects.active = meshes[0]
bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)

if "--yaw180" in flags:
    for o in meshes:
        o.data.transform(Matrix.Rotation(math.pi, 4, 'Z'))

def bounds_of(vs):
    mn = Vector((min(v.x for v in vs), min(v.y for v in vs), min(v.z for v in vs)))
    mx = Vector((max(v.x for v in vs), max(v.y for v in vs), max(v.z for v in vs)))
    return mn, mx

def bounds(o):
    return bounds_of([v.co for v in o.data.vertices])

def short(name):
    n = name[len(prefix):] if prefix and name.startswith(prefix) else name
    return re.sub(r"(\.\d+|\d{3})$", "", n)

WHEEL = re.compile(r"(?:^|_)Wheel(?:Sport|Stock|Custom)?_(FL|FR|RL|RR)$", re.I)
CALIPER = re.compile(r"(?:^|_)Calipers?[A-Za-z]*_(FL|FR|RL|RR)$", re.I)
STEER = re.compile(r"(?:^|_)Steering_?Wheel$", re.I)

corners = ["fl", "fr", "rl", "rr"]
wheels, calipers, steer = {}, {}, None
for o in meshes:
    n = short(o.name)
    m = WHEEL.search(n)
    if m:
        c = m.group(1).lower()
        if c in wheels:
            raise SystemExit(f"two wheel parts for {c}: {wheels[c].name}, {o.name}")
        wheels[c] = o
        continue
    m = CALIPER.search(n)
    if m:
        calipers.setdefault(m.group(1).lower(), []).append(o)
        continue
    if STEER.search(n):
        steer = o
for c in corners:
    if c not in wheels:
        raise SystemExit(f"no wheel part for {c}")

# front wheels posed steered: turn them (and their calipers) straight, the angle that makes the tyre narrowest
for c in ("fl", "fr"):
    w = wheels[c]
    mn, mx = bounds(w)
    centre = (mn + mx) / 2
    def width(deg):
        r = Matrix.Rotation(math.radians(deg), 3, 'Z')
        ys = [(r @ (v.co - centre)).y for v in w.data.vertices]
        return max(ys) - min(ys)
    best = min((d * 0.5 for d in range(-90, 91)), key=width)
    if abs(best) > 2.0:
        m = Matrix.Translation(centre) @ Matrix.Rotation(math.radians(best), 4, 'Z') @ Matrix.Translation(-centre)
        for o in [w] + calipers.get(c, []):
            o.data.transform(m)
        print(f"RIG unsteered {c} by {best} degrees")

if "--recenter" in flags:
    mids = [sum(bounds(wheels[c]), Vector()) / 2 for c in corners]
    ground = min(bounds(wheels[c])[0].z for c in corners)
    shift = Vector((-sum(m.x for m in mids) / 4, -sum(m.y for m in mids) / 4, -ground))
    for o in meshes:
        o.data.transform(Matrix.Translation(shift))
    print("RIG recentred by", tuple(round(v, 4) for v in shift))

wheel_center, wheel_size = {}, {}
for c in corners:
    mn, mx = bounds(wheels[c])
    wheel_center[c] = (mn + mx) / 2
    wheel_size[c] = mx - mn

steer_center = None
if steer:
    mn, mx = bounds(steer)
    steer_center = (mn + mx) / 2

# skeleton
arm_data = bpy.data.armatures.new("rig")
arm = bpy.data.objects.new("rig", arm_data)
bpy.context.scene.collection.objects.link(arm)
bpy.context.view_layer.objects.active = arm
bpy.ops.object.mode_set(mode='EDIT')

def bone(name, head, tail, parent=None):
    b = arm_data.edit_bones.new(name)
    b.head = head
    b.tail = tail
    if parent:
        b.parent = arm_data.edit_bones[parent]
    return b

up = Vector((0, 0, 0.1))
bone("root", Vector((0, 0, 0)), up)
for c in corners:
    center = wheel_center[c]
    axle = Vector((0, 0.1 if c.endswith("l") else -0.1, 0))  # spin bone along the axle
    bone(f"wheel_{c}", center, center + up, "root")
    if c.startswith("f"):
        bone(f"wheel_{c}_steer", center, center + up, f"wheel_{c}")
        bone(f"wheel_{c}_spin", center, center + axle, f"wheel_{c}_steer")
    else:
        bone(f"wheel_{c}_spin", center, center + axle, f"wheel_{c}")
if steer_center is not None:
    bone("steering_wheel", steer_center, steer_center + Vector((0.1, 0, 0)), "root")
bpy.ops.object.mode_set(mode='OBJECT')

# skin: every part 100% to one bone
def bone_for(o):
    for c in corners:
        if wheels[c] is o:
            return f"wheel_{c}_spin"
        if o in calipers.get(c, []):
            return f"wheel_{c}_steer" if c.startswith("f") else f"wheel_{c}"
    if o is steer:
        return "steering_wheel"
    return "root"

part_names = ("wheels", {c: wheels[c].name for c in corners}, "steering", steer.name if steer else None,
              "calipers", {c: [o.name for o in v] for c, v in calipers.items()})
for o in meshes:
    g = o.vertex_groups.new(name=bone_for(o))
    g.add([v.index for v in o.data.vertices], 1.0, 'REPLACE')

bpy.ops.object.select_all(action='DESELECT')
for o in meshes:
    o.select_set(True)
bpy.context.view_layer.objects.active = meshes[0]
bpy.ops.object.join()
body = bpy.context.view_layer.objects.active
body.name = "car"
body.parent = arm
mod = body.modifiers.new("rig", 'ARMATURE')
mod.object = arm

# collision: a box over the body, from just above the tyres' bottoms to the roof, not reaching the ground
mn, mx = bounds(body)
lowest_wheel_top = min(wheel_center[c].z for c in corners)
bpy.ops.mesh.primitive_cube_add(size=1)
hull = bpy.context.active_object
hull.name = "collision_hull"
hull.scale = ((mx.x - mn.x) * 0.98, (mx.y - mn.y) * 0.92, (mx.z - lowest_wheel_top) * 0.95)
hull.location = ((mx.x + mn.x) / 2, (mx.y + mn.y) / 2, (mx.z + lowest_wheel_top) / 2)
bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
hull.parent = arm
hg = hull.vertex_groups.new(name="root")
hg.add([v.index for v in hull.data.vertices], 1.0, 'REPLACE')
hm = hull.modifiers.new("rig", 'ARMATURE')
hm.object = arm

IN = 39.3701  # metres to inches, what the vmdl's import_scale ends up doing
print("RIG bones:", [b.name for b in arm_data.bones])
print("RIG parts:", *part_names)
print("RIG wheel centres:", {c: tuple(round(v, 3) for v in wheel_center[c]) for c in corners})
for c in corners:
    s = wheel_size[c]
    print(f"RIG wheel {c}: centre in ({wheel_center[c].x * IN:.1f}, {wheel_center[c].y * IN:.1f}, {wheel_center[c].z * IN:.1f})"
          f" radius {s.z / 2 * IN:.1f} in, width {s.y * IN:.1f} in")
if steer_center is not None:
    print("RIG steering wheel centre in:", tuple(round(v * IN, 1) for v in steer_center))
print("RIG body bounds:", tuple(round(v, 3) for v in mn), tuple(round(v, 3) for v in mx))
print("RIG body bounds in:", tuple(round(v * IN, 1) for v in mn), tuple(round(v * IN, 1) for v in mx))

bpy.ops.export_scene.fbx(filepath=dst, use_selection=False, object_types={'ARMATURE', 'MESH'},
                         add_leaf_bones=False, bake_anim=False, apply_unit_scale=True, mesh_smooth_type='FACE')
print("RIG exported", dst)
