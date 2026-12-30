import bpy, sys, math, random
from mathutils import Vector
a = sys.argv[sys.argv.index('--') + 1:]
src, out, what = a[0], a[1], a[2]
quick = len(a) > 3 and a[3] == 'quick'
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=src)
sc = bpy.context.scene
objs = [o for o in sc.objects if o.type == 'MESH']
lo = Vector((1e9,)*3); hi = -lo
for o in objs:
    for c in o.bound_box:
        w = o.matrix_world @ Vector(c)
        lo = Vector(map(min, lo, w)); hi = Vector(map(max, hi, w))
size = hi - lo
print('BOUNDS', lo, hi)
k = 1.575 / size.z                      # 高さ 1.575 にそろえる
root = bpy.data.objects.new('root', None); sc.collection.objects.link(root)
for o in list(sc.objects):
    if o is not root and o.parent is None: o.parent = root
root.scale = (k, k, k)
root.location = (-(lo.x+hi.x)/2*k, -(lo.y+hi.y)/2*k, -lo.z*k)
bpy.context.view_layer.update()

def mat(name, color, rough=0.5, metal=0.0, emit=0.0):
    m = bpy.data.materials.new(name); m.use_nodes = True
    b = m.node_tree.nodes['Principled BSDF']
    b.inputs['Base Color'].default_value = (*color, 1)
    b.inputs['Roughness'].default_value = rough
    b.inputs['Metallic'].default_value = metal
    if emit:
        b.inputs['Emission Color'].default_value = (*color, 1); b.inputs['Emission Strength'].default_value = emit
    return m
for m in bpy.data.materials:
    if not m.use_nodes: continue
    b = m.node_tree.nodes.get('Principled BSDF')
    if b:
        b.inputs['Roughness'].default_value = 0.42; b.inputs['Metallic'].default_value = 0
        c = b.inputs['Base Color'].default_value
        if what == 'photo' and c[2] > 0.9 and c[0] < 0.4:
            b.inputs['Emission Color'].default_value = c; b.inputs['Emission Strength'].default_value = 1.6

def cube(name, loc, s, m, bevel=0.0):
    bpy.ops.mesh.primitive_cube_add(size=1, location=loc); o = bpy.context.object; o.name = name; o.scale = s
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    if bevel:
        b = o.modifiers.new('b', 'BEVEL'); b.width = bevel; b.segments = 5
    o.data.materials.append(m); return o
def cyl(name, loc, r, h, m, rot=(0,0,0), v=48):
    bpy.ops.mesh.primitive_cylinder_add(radius=r, depth=h, location=loc, rotation=rot, vertices=v); o = bpy.context.object; o.name = name
    bpy.ops.object.shade_auto_smooth() if hasattr(bpy.ops.object, 'shade_auto_smooth') else None
    o.data.materials.append(m); return o
def area(loc, target, size, power, color=(1,1,1)):
    l = bpy.data.lights.new('a', 'AREA'); l.energy = power; l.size = size; l.color = color
    o = bpy.data.objects.new('a', l); sc.collection.objects.link(o); o.location = loc
    o.rotation_euler = (Vector(target) - Vector(loc)).to_track_quat('-Z', 'Y').to_euler(); return o
def camera(loc, target, lens=50, f=None):
    c = bpy.data.cameras.new('c'); c.lens = lens; o = bpy.data.objects.new('c', c); sc.collection.objects.link(o)
    o.location = loc; o.rotation_euler = (Vector(target) - Vector(loc)).to_track_quat('-Z', 'Y').to_euler(); sc.camera = o
    if f: c.dof.use_dof = True; c.dof.aperture_fstop = f; c.dof.focus_distance = (Vector(target) - Vector(loc)).length - 0.25
    return o
w = bpy.data.worlds.new('w'); sc.world = w; w.use_nodes = True
bg = w.node_tree.nodes['Background']
sc.render.engine = 'BLENDER_EEVEE' if 'BLENDER_EEVEE' in [e.identifier for e in type(sc.render).bl_rna.properties['engine'].enum_items] else 'BLENDER_EEVEE_NEXT'
sc.view_settings.view_transform = 'AgX'
try: sc.view_settings.look = 'AgX - Medium High Contrast'
except Exception as e: print(e)
sc.eevee.taa_render_samples = 16 if quick else 48
try: sc.eevee.use_raytracing = True
except Exception: pass

if what == 'cut':
    # 背景の無い切り抜き（資料に貼る）: 斜め・反対・後ろ・分解
    sc.render.film_transparent = True
    bg.inputs['Color'].default_value = (1, 1, 1, 1); bg.inputs['Strength'].default_value = 0.75
    area((-3.2, -3.4, 4.2), (0, 0, 0.8), 2.4, 260, (1, 0.97, 0.93)); area((3.6, -1.5, 2.6), (0, 0, 0.8), 2.0, 110, (0.85, 0.92, 1)); area((0.5, 3.2, 3.0), (0, 0, 0.9), 1.5, 120)
    sc.render.resolution_x, sc.render.resolution_y = 1100, 1300
    sc.render.image_settings.file_format = 'PNG'; sc.render.image_settings.color_mode = 'RGBA'
    print('NAMES', [o.name for o in objs])
    def shot(name, yaw, elev=1.6, dist=5.6, aim=0.80, lens=70):
        r = math.radians(yaw); camera((dist*math.sin(r), -dist*math.cos(r), elev), (0, 0, aim), lens)
        sc.render.filepath = f'{out}/{name}.png'; bpy.ops.render.render(write_still=True)
    shot('front', -26); shot('front2', 32); shot('back', 205)
    up = {'頭': 0.5, '顔': 0.5, '目': 0.5, 'ほほ': 0.5, '耳': 0.5, '口': 0.5, 'アンテナ': 0.75, '首': 0.2}
    for o in objs:
        n = o.name; w = o.matrix_world.copy(); d = Vector((0, 0, 0))
        for key, v in up.items():
            if key in n: d.z = v
        if '耳' in n: d.x = 0.16 if '左' in n else -0.16
        if '顔' in n or '目' in n or 'ほほ' in n or '口' in n: d.y = -0.22
        if '胸' in n or '歯車' in n or 'ボタン' in n: d.y = -0.30
        if '歯車' in n or 'ボタン' in n: d.y = -0.44
        if '腕' in n or '手' in n or '肩' in n: d.x = 0.26 if '左' in n else -0.26
        if '足' in n: d.z = -0.28
        if '脚' in n: d.z = -0.12
        w.translation += d; o.matrix_world = w
    bpy.context.view_layer.update()
    shot('explode', -30, 1.9, 7.6, 0.93, 70)
elif what == 'photo':
    bg.inputs['Color'].default_value = (1.0, 0.93, 0.85, 1); bg.inputs['Strength'].default_value = 0.55
    desk = mat('desk', (0.62, 0.42, 0.25), 0.45); wall = mat('wall', (0.93, 0.83, 0.68), 0.9)
    cube('desk', (0, 0.5, -0.05), (9, 6, 0.1), desk); cube('wall', (0, 2.6, 2), (12, 0.1, 6), wall)
    pot = mat('pot', (0.93, 0.93, 0.9), 0.35); leaf = mat('leaf', (0.12, 0.42, 0.16), 0.5); soil = mat('soil', (0.12, 0.07, 0.04), 0.9)
    cyl('pot', (1.65, 1.1, 0.3), 0.36, 0.6, pot); cyl('soil', (1.65, 1.1, 0.6), 0.33, 0.02, soil)
    random.seed(4)
    for i in range(16):
        ang = random.uniform(0, 6.28); t = random.uniform(0.25, 0.75)
        bpy.ops.mesh.primitive_uv_sphere_add(radius=0.2, location=(1.65 + 0.3*math.cos(ang)*t*1.6, 1.1 + 0.3*math.sin(ang)*t*1.6, 0.85 + random.uniform(0, 0.75)), segments=24, ring_count=12)
        o = bpy.context.object; o.scale = (0.55, 0.12, 1.25); o.rotation_euler = (t*0.9*math.sin(ang), t*0.9*math.cos(ang), ang); o.data.materials.append(leaf); bpy.ops.object.shade_smooth()
    spool = mat('spool', (0.1, 0.1, 0.12), 0.4); fil = mat('fil', (0.02, 0.45, 0.40), 0.4)
    for x, m in ((-1.75, fil), ):
        cyl('f', (x, 1.15, 0.62), 0.5, 0.42, m, (math.pi/2, 0, 0.75)); 
        for dy in (-0.24, 0.24): cyl('s', (x - dy*math.sin(0.75), 1.15 + dy*math.cos(0.75), 0.62), 0.62, 0.05, spool, (math.pi/2, 0, 0.75))
        cyl('hub', (x, 1.15, 0.62), 0.16, 0.56, mat('hub', (0.5, 0.5, 0.52), 0.4), (math.pi/2, 0, 0.75))
    root.rotation_euler = (0, 0, math.radians(-16)); bpy.context.view_layer.update()
    area((-3.2, -3.4, 4.2), (0, 0, 0.8), 2.2, 330, (1, 0.94, 0.86)); area((3.6, -1.5, 2.6), (0, 0, 0.8), 2.0, 90, (0.8, 0.9, 1)); area((0.5, 2.2, 4.0), (0, 0.5, 0.9), 1.5, 120)
    camera((0.35, -5.0, 1.75), (0.0, 0.1, 0.80), 62, 3.2)
    sc.render.resolution_x, sc.render.resolution_y = 2400, 1600
    if quick: sc.render.resolution_percentage = 40
    sc.render.image_settings.file_format = 'JPEG'; sc.render.image_settings.quality = 92
    sc.render.filepath = out; bpy.ops.render.render(write_still=True)
else:
    bg.inputs['Color'].default_value = (0.16, 0.19, 0.24, 1); bg.inputs['Strength'].default_value = 0.6
    bed = mat('bed', (0.03, 0.035, 0.045), 0.45); metal = mat('metal', (0.62, 0.65, 0.7), 0.3, 1.0); frame = mat('frame', (0.05, 0.055, 0.065), 0.4); org = mat('org', (1.0, 0.25, 0.04), 0.4)
    glow = mat('glow', (1.0, 0.35, 0.08), 0.5, 0, 6)
    cube('bed', (0, 0, -0.04), (3.0, 3.0, 0.08), bed, 0.03)
    grid = mat('grid', (0.16, 0.18, 0.22), 0.5)
    for i in range(-5, 6):
        cube('g', (i*0.27, 0, 0.001), (0.006, 2.8, 0.002), grid); cube('g', (0, i*0.27, 0.001), (2.8, 0.006, 0.002), grid)
    for s in (-1, 1): cube('post', (s*1.75, 0.55, 1.2), (0.16, 0.22, 2.9), frame, 0.02)
    cube('back', (0, 3.2, 1.2), (12, 0.1, 9), mat('back', (0.10, 0.13, 0.18), 0.9))
    cube('floor', (0, 0, -0.35), (12, 12, 0.1), mat('floor', (0.09, 0.11, 0.15), 0.6))
    beam = cube('beam', (0, 0.55, 0), (3.4, 0.12, 0.16), metal, 0.01)
    head = cube('head', (0, 0, 0), (0.40, 0.40, 0.34), frame, 0.04); cap = cube('cap', (0, 0, 0), (0.41, 0.08, 0.10), org, 0.01)
    arm = cube('arm', (0, 0, 0), (0.2, 0.6, 0.1), frame, 0.01)
    bpy.ops.mesh.primitive_cone_add(radius1=0.012, radius2=0.06, depth=0.13); noz = bpy.context.object; noz.data.materials.append(metal)
    bpy.ops.mesh.primitive_uv_sphere_add(radius=0.022); tip = bpy.context.object; tip.data.materials.append(glow)
    root.rotation_euler = (0, 0, math.radians(0)); bpy.context.view_layer.update()
    # 積み上げた高さより上を透明にする（材質に高さのしきい値を足す）
    clips = []
    for m in {s.material for o in objs for s in o.material_slots if s.material}:
        nt = m.node_tree; outn = next(n for n in nt.nodes if n.type == 'OUTPUT_MATERIAL'); surf = outn.inputs['Surface'].links[0].from_socket
        geo = nt.nodes.new('ShaderNodeNewGeometry'); sep = nt.nodes.new('ShaderNodeSeparateXYZ'); gt = nt.nodes.new('ShaderNodeMath'); gt.operation = 'GREATER_THAN'
        mix = nt.nodes.new('ShaderNodeMixShader'); tr = nt.nodes.new('ShaderNodeBsdfTransparent')
        nt.links.new(geo.outputs['Position'], sep.inputs[0]); nt.links.new(sep.outputs['Z'], gt.inputs[0]); nt.links.new(gt.outputs[0], mix.inputs[0]); nt.links.new(surf, mix.inputs[1]); nt.links.new(tr.outputs[0], mix.inputs[2]); nt.links.new(mix.outputs[0], outn.inputs['Surface'])
        # 積層の筋
        wave = nt.nodes.new('ShaderNodeTexWave'); wave.bands_direction = 'Z'; wave.inputs['Scale'].default_value = 12; wave.inputs['Distortion'].default_value = 0
        bump = nt.nodes.new('ShaderNodeBump'); bump.inputs['Strength'].default_value = 0.12; bump.inputs['Distance'].default_value = 0.01
        nt.links.new(geo.outputs['Position'], wave.inputs['Vector']); nt.links.new(wave.outputs[1], bump.inputs['Height'])
        p = nt.nodes.get('Principled BSDF')
        if p: nt.links.new(bump.outputs[0], p.inputs['Normal'])
        try: m.surface_render_method = 'DITHERED'
        except Exception: pass
        clips.append(gt.inputs[1])
    area((-3.0, -3.2, 3.8), (0, 0, 0.7), 2.0, 260, (1, 0.95, 0.9)); area((3.4, -1.0, 2.4), (0, 0, 0.7), 1.6, 130, (0.55, 0.75, 1)); area((0, 2.6, 3.4), (0, 0, 0.8), 1.6, 160, (1, 0.8, 0.6))
    sc.render.resolution_x, sc.render.resolution_y = 1280, 720
    sc.render.image_settings.file_format = 'PNG'
    N = 270; build = 215
    frames = [60, 150, 260] if quick else range(N)
    cam = camera((0, -5, 1.5), (0, 0, 0.8), 45)
    for f in frames:
        t = min(1, f / build); z = 0.0 + 1.60 * t
        for c in clips: c.default_value = z
        if t < 1:
            hx = 0.42 * math.sin(f * 1.35) * (0.4 + 0.6*abs(math.sin(f*0.31))); hy = 0.22 * math.sin(f * 0.9 + 1)
            lift = 0
        else:
            u = (f - build) / (N - build); s = u*u*(3-2*u); hx = 0.9*s; hy = 0.2*s; lift = 0.35 * s
        zz = z + lift
        tip.location = (hx, hy, z + 0.01); tip.hide_render = t >= 1
        noz.location = (hx, hy, zz + 0.08); noz.rotation_euler = (0, 0, 0)
        head.location = (hx, hy, zz + 0.31); cap.location = (hx, hy - 0.17, zz + 0.27); arm.location = (hx, hy + 0.4, zz + 0.31); beam.location = (0, 0.75, zz + 0.31)
        ang = math.radians(-24 + 42 * f / N)
        cam.location = (4.9 * math.sin(ang), -4.9 * math.cos(ang), 1.75)
        cam.rotation_euler = (Vector((0, 0, 0.86)) - cam.location).to_track_quat('-Z', 'Y').to_euler()
        sc.render.filepath = f'{out}/{f:04d}.png'; bpy.ops.render.render(write_still=True)
