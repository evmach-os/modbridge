"""Uma malha gerada entra com escala, origem e orientação certas, solta ou presa a um osso. No Blender sem janela, sem gerar imagem:

    blender -b --python-exit-code 3 --python tests/blender_malha.py [-- modelo.glb]

Sem um .glb, faz um de teste: fora da origem, com hierarquia, denso e com cor por vértice (como o do TripoSR).
"""

import math
import sys
import tempfile
from pathlib import Path

import bpy
from mathutils import Vector

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from mb_blender import character as ch, ops  # noqa: E402
from mb_blender.executor import OpError  # noqa: E402


class Ex:
    allow_python = False


def run(op: str, **args):
    steps = ops.OPERATIONS[op].run(args, Ex())
    while True:
        try:
            next(steps)
        except StopIteration as e:
            bpy.context.view_layer.update()
            print("MB_TESTE ok", op, flush=True)
            return e.value


def sample(folder: Path) -> Path:
    bpy.ops.mesh.primitive_uv_sphere_add(segments=128, ring_count=128, radius=0.5, location=(3, 2, 5), scale=(1, 2, 1))
    o = bpy.context.object
    colors = o.data.color_attributes.new("Color", "BYTE_COLOR", "POINT")
    for c in colors.data:
        c.color = (0.8, 0.1, 0.1, 1)
    bpy.ops.object.empty_add(location=(1, 0, 0), rotation=(0, 0, 0.5))
    empty = bpy.context.object
    o.parent = empty
    out = folder / "teste.glb"
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.export_scene.gltf(filepath=str(out), export_format="GLB", use_selection=True, export_vertex_color="ACTIVE",
                              export_all_vertex_colors=True)
    ch.remove([o, empty])
    return out


def box(o):
    points = [o.matrix_world @ v.co for v in o.data.vertices]
    return Vector(min(p[i] for p in points) for i in range(3)), Vector(max(p[i] for p in points) for i in range(3))


def main(glb: Path) -> None:
    before = set(bpy.data.objects)
    done = run("importar_malha", caminho=str(glb), gerada=True, nome="Bau", maior_lado_m=0.4, max_triangulos=5000)
    o = bpy.data.objects[done["objetos"][0]]
    assert len(set(bpy.data.objects) - before) == 1, "sobrou a hierarquia do .glb"
    lo, hi = box(o)
    assert abs(max(hi - lo) - 0.4) < 0.002 and abs(lo.z) < 0.002, (lo, hi)
    assert o.location.length < 1e-6 and abs(lo.x + hi.x) < 0.01, "a origem é a base do objeto"
    assert sum(len(p.vertices) - 2 for p in o.data.polygons) <= 5200
    links = o.data.materials[0].node_tree.links
    assert any(k.from_node.type == "VERTEX_COLOR" for k in links), "a cor por vértice aparece no material"

    run("transformar", objeto=o.name, girar=[0, 0, 90])
    turned = box(o)
    assert math.isclose(turned[1].x - turned[0].x, hi.y - lo.y, abs_tol=0.005)

    run("criar_corpo", nome="Teste", base="feminino")
    rig = ch.find_rig()
    for bone, target in (("mao_direita", "hand_r"), ("cabeca", "head")):
        done = run("importar_malha", caminho=str(glb), gerada=True, nome=bone, maior_lado_m=0.12, osso=bone,
                   autor="teste", licenca="MIT", redistribuir=True)
        o = bpy.data.objects[done["objetos"][0]]
        lo, hi = box(o)
        center = rig.matrix_world @ rig.data.bones[target].head_local
        assert ((lo + hi) / 2 - center).length < 0.35 and o.parent == rig and o.get(ch.ROLE) == "malha"
        assert o.vertex_groups[0].name == target, "presa só a este osso"
    assert len(ch.state_of(rig)["fontes"]) == 2
    held = bpy.data.objects["mao_direita"]
    rest = box(held)[0]
    deps = bpy.context.evaluated_depsgraph_get()
    run("pose", nome="acenar")
    deps.update()
    posed = held.evaluated_get(deps)
    assert (posed.matrix_world @ posed.data.vertices[0].co - rest).length > 0.1, "acompanha a mão"
    try:
        run("importar_malha", caminho=str(glb), gerada=True, maior_lado_m=0)
        raise AssertionError("aceitou tamanho zero")
    except OpError:
        pass
    print("MB_TESTE TUDO OK", flush=True)


given = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
if given:
    main(Path(given[0]))
else:
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp:
        main(sample(Path(tmp)))
