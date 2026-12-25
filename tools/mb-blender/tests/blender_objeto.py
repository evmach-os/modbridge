"""Objeto solto → .glb: material direto, material procedural assado, filhos e modificadores. No Blender sem janela:

    blender -b --python-exit-code 3 --python tests/blender_objeto.py -- <pasta de saída>
"""

import json
import struct
import sys
from pathlib import Path

import bpy

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from mb_blender import ops  # noqa: E402
from mb_blender.executor import OpError  # noqa: E402


class Ex:
    allow_python = False


def run(op, **args):
    steps = ops.OPERATIONS[op].run(args, Ex())
    while True:
        try:
            next(steps)
        except StopIteration as e:
            return e.value


def doc(path):
    b = path.read_bytes()
    return json.loads(b[20:20 + struct.unpack_from("<I", b, 12)[0]])


out = Path(sys.argv[sys.argv.index("--") + 1])
out.mkdir(parents=True, exist_ok=True)
bpy.ops.object.select_all(action="SELECT")
bpy.ops.object.delete()

# caneca: corpo com modificador e uma alça filha, material procedural e metálico
bpy.ops.mesh.primitive_cylinder_add(radius=0.05, depth=0.12, location=(1, 2, 0.5))
mug = bpy.context.object
mug.name = "Caneca"
mug.modifiers.new("chanfro", "BEVEL").width = 0.005
bpy.ops.mesh.primitive_torus_add(major_radius=0.035, minor_radius=0.008, location=(1.06, 2, 0.5), rotation=(1.57, 0, 0))
handle = bpy.context.object
handle.parent = mug
handle.matrix_parent_inverse = mug.matrix_world.inverted()
mat = bpy.data.materials.new("ruido")
mat.use_nodes = True
nt = mat.node_tree
bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
ramp, noise = nt.nodes.new("ShaderNodeValToRGB"), nt.nodes.new("ShaderNodeTexNoise")
ramp.color_ramp.elements[0].color, ramp.color_ramp.elements[1].color = (0.6, 0.1, 0.05, 1), (0.9, 0.5, 0.2, 1)
nt.links.new(noise.outputs[0], ramp.inputs[0])
nt.links.new(ramp.outputs[0], bsdf.inputs["Base Color"])
bsdf.inputs["Metallic"].default_value = 1.0
mug.data.materials.append(mat)
handle.data.materials.append(mat)

bpy.ops.mesh.primitive_cube_add(size=0.3, location=(-1, 0, 0))
box = bpy.context.object
box.name = "Caixa"
plain = bpy.data.materials.new("liso")
plain.use_nodes = True
box.data.materials.append(plain)
bpy.context.view_layer.update()

state = run("estado")
assert set(state["itens"]) == {"Caneca", "Caixa", handle.name} and state["selecionados"] == ["Caixa"], state
before = sorted(o.name for o in bpy.data.objects)
run("exportar_objeto", objetos=["Caneca"], caminho=str(out / "caneca.glb"))
d = doc(out / "caneca.glb")
assert len(d["meshes"]) == 1 and len(d.get("images", [])) == 2, d.get("images")
acc = d["accessors"][d["meshes"][0]["primitives"][0]["attributes"]["POSITION"]]
size = [b - a for a, b in zip(acc["min"], acc["max"])]
assert abs(size[1] - 0.12) < 0.002 and size[0] > 0.12, size
run("exportar_objeto", caminho=str(out / "caixa.glb"))
assert not doc(out / "caixa.glb").get("images")
bpy.ops.mesh.primitive_uv_sphere_add(segments=128, ring_count=64, radius=0.2, location=(3, 0, 0))
bpy.context.object.name = "Bola"
bpy.context.object.data.materials.append(plain)
run("exportar_objeto", objetos=["Bola"], caminho=str(out / "bola.glb"), inteiro=str(out / "bola-inteira.glb"))
assert (out / "bola-inteira.glb").is_file(), "a malha pesada sai também sem redução"
bpy.data.objects.remove(bpy.data.objects["Bola"])
run("exportar_objeto", objetos=["Caixa"], caminho=str(out / "caixa2.glb"), inteiro=str(out / "caixa-inteira.glb"))
assert not (out / "caixa-inteira.glb").exists(), "a leve não precisa"
assert before == sorted(o.name for o in bpy.data.objects), "a cena do usuário não muda"
try:
    run("exportar_objeto", caminho=str(out / "caixa.glb"))
    raise AssertionError("gravou por cima sem confirmar")
except OpError:
    pass
print("MB_TESTE TUDO OK", flush=True)
