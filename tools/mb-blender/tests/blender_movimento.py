"""Movimento de vídeo num esqueleto que já existe: ação nova, descanso e ações de antes intactos, prévia, apagar e exportar. Sem janela:

    blender -b --python-exit-code 3 --python tests/blender_movimento.py -- <pasta de saída>

Com o MPFB2 instalado, confere também que o .glb do personagem sai igual com e sem animação.
"""

import json
import math
import struct
import sys
from pathlib import Path

import bpy
from mathutils import Vector

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from mb_blender import character as ch, ops  # noqa: E402
from mb_blender.executor import OpError  # noqa: E402

# osso: (pai, posição em metros, Z para cima)
BONES = {"hips": (None, (0, 0, 1.0)), "spine": ("hips", (0, 0, 1.2)), "neck": ("spine", (0, 0, 1.5)), "head": ("neck", (0, 0, 1.6))}
for side, x in (("L", 1), ("R", -1)):
    BONES |= {f"upperarm.{side}": ("spine", (0.18 * x, 0, 1.45)), f"forearm.{side}": (f"upperarm.{side}", (0.45 * x, 0, 1.45)),
              f"hand.{side}": (f"forearm.{side}", (0.7 * x, 0, 1.45)), f"thigh.{side}": ("hips", (0.1 * x, 0, 0.95)),
              f"shin.{side}": (f"thigh.{side}", (0.1 * x, 0, 0.5)), f"foot.{side}": (f"shin.{side}", (0.1 * x, 0, 0.08))}


class Ex:
    allow_python = False


def run(op, **args):
    steps = ops.OPERATIONS[op].run(args, Ex())
    while True:
        try:
            next(steps)
        except StopIteration as e:
            bpy.context.view_layer.update()
            return e.value


def refused(op, **args) -> str:
    try:
        run(op, **args)
    except OpError as e:
        return str(e)
    raise AssertionError(f"{op} aceitou {args}")


def write_glb(path: Path) -> None:
    """Um segundo: o quadril anda um metro para a frente e o braço esquerdo gira."""
    names = list(BONES)
    nodes = []
    for name, (parent, at) in BONES.items():
        d = Vector(at) - (Vector(BONES[parent][1]) if parent else Vector())
        nodes.append({"name": name, "translation": [d.x, d.z, -d.y]})     # o glTF tem o Y para cima
        if parent:
            nodes[names.index(parent)].setdefault("children", []).append(names.index(name))
    turn = math.sin(math.radians(30))
    blocks = [struct.pack("<2f", 0, 1), struct.pack("<6f", 0, 1, 0, 0, 1, 1), struct.pack("<8f", 0, 0, 0, 1, 0, 0, turn, math.cos(math.radians(30)))]
    views, at = [], 0
    for b in blocks:
        views.append({"buffer": 0, "byteOffset": at, "byteLength": len(b)})
        at += len(b)
    kinds = ("SCALAR", "VEC3", "VEC4")
    doc = {"asset": {"version": "2.0"}, "scene": 0, "scenes": [{"nodes": [0]}], "nodes": nodes, "skins": [{"joints": list(range(len(names)))}],
           "buffers": [{"byteLength": at}], "bufferViews": views,
           "accessors": [{"bufferView": k, "componentType": 5126, "count": 2, "type": kind} for k, kind in enumerate(kinds)],
           "animations": [{"name": "andar", "samplers": [{"input": 0, "output": 1}, {"input": 0, "output": 2}],
                           "channels": [{"sampler": 0, "target": {"node": 0, "path": "translation"}},
                                        {"sampler": 1, "target": {"node": names.index("upperarm.L"), "path": "rotation"}}]}]}
    text = json.dumps(doc).encode()
    text += b" " * (-len(text) % 4)
    data = b"".join(blocks)
    path.write_bytes(b"glTF" + struct.pack("<II", 2, 28 + len(text) + len(data)) + struct.pack("<I4s", len(text), b"JSON") + text
                     + struct.pack("<I4s", len(data), b"BIN\0") + data)


def armature(name: str):
    rig = bpy.data.objects.new(name, bpy.data.armatures.new(name))
    bpy.context.scene.collection.objects.link(rig)
    bpy.context.view_layer.objects.active = rig
    rig.select_set(True)
    bpy.ops.object.mode_set(mode="EDIT")
    made = {}
    for bone, (parent, at) in BONES.items():
        e = made[bone] = rig.data.edit_bones.new(bone)
        e.head, e.tail = at, Vector(at) + Vector((0, 0, 0.08))
        e.parent = made.get(parent)
    bpy.ops.object.mode_set(mode="OBJECT")
    return rig


def rest(rig) -> dict:
    return {b.name: [round(v, 6) for row in b.matrix_local for v in row] for b in rig.data.bones}


out = Path(sys.argv[sys.argv.index("--") + 1]).resolve()
out.mkdir(parents=True, exist_ok=True)
glb = out / "movimento.glb"
write_glb(glb)
ch.remove(list(bpy.data.objects))

assert "esqueleto" in refused("aplicar_movimento", caminho=str(glb))
rig = armature("Pessoa")
mine = bpy.data.actions.new("Minha")
rig.animation_data_create().action = mine
before = rest(rig)

assert "não encontrado" in refused("aplicar_movimento", caminho="movimento.glb")
assert "não encontrado" in refused("aplicar_movimento", caminho=str(out / "falta.glb"))
assert "Outro" in refused("aplicar_movimento", caminho=str(glb), armadura="Outro")
assert run("listar_animacoes")["animacoes"] == []

first = run("aplicar_movimento", caminho=str(glb), armadura="pessoa", nome="Andar")
assert first["armadura"] == "Pessoa" and first["quadros"] > 10, first
assert rest(rig) == before, "a pose de descanso não muda"
assert "Minha" in bpy.data.actions and rig.animation_data.action.name == first["animacao"]
bpy.context.scene.frame_set(first["fim"])
assert (rig.pose.bones["hips"].head - Vector(BONES["hips"][1])).length > 0.5, "o corpo se desloca"

still = run("aplicar_movimento", caminho=str(glb), nome="Andar", no_lugar=True)
assert still["animacao"] != first["animacao"], "cada pedido cria uma ação nova"
bpy.context.scene.frame_set(still["fim"])
assert (rig.pose.bones["hips"].head - Vector(BONES["hips"][1])).xy.length < 0.01, "no lugar"

assert {a["nome"] for a in run("listar_animacoes")["animacoes"]} == {first["animacao"], still["animacao"]}
found = run("listar_armaduras")["armaduras"]
assert found == [{"nome": "Pessoa", "ossos": len(BONES), "personagem": False, "selecionada": True, "animacao": still["animacao"]}], found
assert "ModBridge" in refused("apagar_animacao", animacao="Minha")
refused("tocar_animacao", animacao=still["animacao"])      # sem janela não há prévia
run("apagar_animacao", animacao=still["animacao"])
assert rig.animation_data.action == mine, "volta a ação do usuário"
run("apagar_animacao", animacao=first["animacao"])
assert "Minha" in bpy.data.actions and run("listar_animacoes")["animacoes"] == []

try:
    ch.modules()
except OpError:
    print("MB_TESTE sem o MPFB2: a exportação do personagem não foi conferida", flush=True)
else:
    name = run("criar_corpo", nome="Teste", base="feminino")["nome"]
    run("exportar_glb", personagem=name, caminho=str(out / "antes.glb"), rascunho=True, confirmado=True)
    run("aplicar_movimento", caminho=str(glb), armadura=name)
    bpy.context.scene.frame_set(15)
    run("exportar_glb", personagem=name, caminho=str(out / "depois.glb"), rascunho=True, confirmado=True)
    docs = []
    for file in ("antes.glb", "depois.glb"):
        b = (out / file).read_bytes()
        docs.append(json.loads(b[20:20 + struct.unpack_from("<I", b, 12)[0]]))
    assert not docs[1].get("animations") and docs[0]["nodes"] == docs[1]["nodes"], "os ossos saem no descanso"
    bounds = [[(a.get("min"), a.get("max"), a["count"]) for a in d["accessors"]] for d in docs]
    assert bounds[0] == bounds[1], "a malha sai igual"
print("MB_TESTE TUDO OK", flush=True)
