"""Operações que o Studio pode pedir. Cada uma é um gerador: ``yield "texto"`` = um passo visível; ``return {...}`` = resultado.

Não há operação que apague o que o usuário já tinha na cena: tudo entra na coleção "ModBridge". Gravar por cima de um arquivo
existente exige ``confirmado`` (o Studio pergunta ao usuário; a IA não manda esse campo). Python livre só com a permissão dada
pelo Studio nesta sessão, a pedido do usuário.
"""

from __future__ import annotations

import contextlib
import io
import json
import math
import os
import shutil
import subprocess
import tempfile
import traceback
import unicodedata
from dataclasses import dataclass
from pathlib import Path
from typing import Callable

import bpy
from mathutils import Euler, Matrix, Quaternion, Vector

from . import acessorios as ac
from . import character as ch
from . import movimento, view
from .character import set_authoring  # noqa: F401 — usado pelo __init__
from .executor import OpError

OPERATIONS: dict[str, "Operation"] = {}


@dataclass
class Operation:
    run: Callable
    title: str
    undoable: bool = True


def operation(name: str, title: str, undoable: bool = True):
    def wrap(fn):
        OPERATIONS[name] = Operation(fn, title, undoable)
        return fn
    return wrap


def _bounds(objects):
    points = [o.matrix_world @ Vector(c) for o in objects if o.type == "MESH" and not o.hide_get() for c in o.bound_box]
    if not points:
        return Vector((0, 0, 0.9)), 1.8
    lo = Vector(min(p[i] for p in points) for i in range(3))
    hi = Vector(max(p[i] for p in points) for i in range(3))
    return (lo + hi) / 2, max(0.1, (hi - lo).length * 0.62)


def _describe(rig) -> dict:
    s = ch.state_of(rig)
    body = ch.owned(rig, "corpo")
    height = round(max((body[0].matrix_world @ Vector(c)).z for c in body[0].bound_box), 2) if body else None
    names = {v: k for k, v in ch.MACROS.items()}
    return {"nome": rig.name, "base": s["base"], "altura_m": height,
            "corpo": {names[k]: round(v, 2) for k, v in s["macros"].items() if k in names}, "medidas": s["medidas"],
            "roupa": s["roupa"], "malha_neutra": bool(ch.owned(rig, "neutra")), "cabelo": s["cabelo"],
            "objetos": [o.name for o in ch.owned(rig, *ch.BUILT, "forma", "malha")]}


# ---------------------------------------------------------------------------------------------------------------- consulta
@operation("estado", "estado", undoable=False)
def estado(_args, ex):
    yield None
    file = bpy.data.filepath
    others = [o.name for o in bpy.context.scene.objects if ch.OWNER not in o and ch.STATE not in o][:40]
    return {"arquivo": file or None, "alterado": bpy.data.is_dirty, "personagens": [_describe(r) for r in ch.rigs()],
            "outros_objetos": others, "itens": _items(), "selecionados": [o.name for o in _selected_items()],
            "python_permitido": ex.allow_python}


def _is_item(o) -> bool:
    """Pode virar um item do jogo: tem superfície e não é parte de um personagem criado aqui (malha importada pode)."""
    return o.type in {"MESH", "CURVE", "SURFACE", "FONT", "META"} and o.get(ch.ROLE) in (None, "malha") and not o.hide_get()


def _items() -> list[str]:
    return [o.name for o in bpy.context.scene.objects if _is_item(o)][:100]


def _selected_items() -> list:
    return [o for o in bpy.context.selected_objects if _is_item(o)]


@operation("opcoes", "opções", undoable=False)
def opcoes(_args, _ex):
    yield None
    return {"bases": list(ch.PRESETS), "roupas": [*ch.OUTFITS, *[a for a in ch.mpfb_assets("clothes") if not a.startswith(("shoes", "fedora"))]],
            "cabelos": [*ch.HAIR, *ch.mpfb_assets("hair")], "medidas": list(ch.MEASURES), "corpo": list(ch.MACROS),
            "cores": list(ch.COLORS), "poses": list(POSES), "enquadramentos": list(FRAMES),
            "acessorios": list(ac.ITEMS), "pontos": list(ac.POINTS)}


@operation("captura", "captura", undoable=False)
def captura(_args, _ex):
    ch.ensure_dressed()
    yield None
    return view.capture()


# ---------------------------------------------------------------------------------------------------------------- personagem
@operation("criar_corpo", "criar corpo")
def criar_corpo(args, _ex):
    ch.object_mode()
    ch.collection()
    state = ch.new_state(args)
    name = "".join(c for c in str(args.get("nome") or "Personagem") if c.isalnum() or c in " _-").strip()[:40] or "Personagem"
    yield "preparando"
    rig = yield from ch.create(name, state)
    center, size = _bounds(ch.owned(rig, *ch.BUILT))
    yield from view.move(center, size, "frente")
    return _describe(rig)


@operation("ajustar_medidas", "ajustar medidas")
def ajustar_medidas(args, _ex):
    ch.object_mode()
    ch.collection()
    rig = ch.find_rig(args.get("personagem"))
    state = ch.state_of(rig)
    if not ch.apply_measures(state, args):
        raise OpError(f"Informe ao menos uma medida: {', '.join([*ch.MACROS, *ch.MEASURES])}.")
    yield from ch.reshape(rig, state)
    return _describe(rig)


@operation("roupa", "roupa")
def roupa(args, _ex):
    ch.object_mode()
    ch.collection()
    rig = ch.find_rig(args.get("personagem"))
    model = str(args.get("modelo") or "").strip().lower()
    known = [*ch.OUTFITS, *ch.mpfb_assets("clothes")]
    if model not in (*known, "nenhuma"):
        raise OpError(f"Roupa desconhecida: {model or '(vazio)'}. Use: {', '.join(known)} ou nenhuma.")
    state = ch.state_of(rig)
    old, state["roupa"] = state["roupa"], None if model == "nenhuma" else {"modelo": model}
    ch.save_state(rig, state)
    ready = {m["modelo"] for m in (old, state["roupa"]) if m} - set(ch.OUTFITS)
    # Peça pronta muda as máscaras do molde, e sem roupa o sapato volta: nesses casos refaz a montagem.
    yield from (ch.build(rig) if ready or old or not state["roupa"] else ch.build_outfit(rig))
    return _describe(rig)


@operation("cabelo", "cabelo")
def cabelo(args, _ex):
    ch.object_mode()
    ch.collection()
    rig = ch.find_rig(args.get("personagem"))
    state = ch.state_of(rig)
    current = state["cabelo"] or {}
    style = str(args.get("estilo") or current.get("estilo") or "").strip().lower()
    known = [*ch.HAIR, *ch.mpfb_assets("hair")]
    if style not in (*known, "nenhum"):
        raise OpError(f"Cabelo desconhecido: {style or '(vazio)'}. Use: {', '.join(known)} ou nenhum.")
    color = args.get("cor") or current.get("cor")
    if color:
        ch.parse_color(color)
    state["cabelo"] = None if style == "nenhum" else {"estilo": style, "cor": color}
    ch.save_state(rig, state)
    ch._mold_clothes(rig, state)
    for o in ch.owned(rig, "molde_cabelo", "molde_corpo"):
        o.hide_set(True)
    yield from ch.build_hair(rig)
    return _describe(rig)


@operation("material", "material")
def material(args, _ex):
    ch.object_mode()
    rig = ch.find_rig(args.get("personagem"))
    wanted = str(args.get("alvo") or "").strip()
    targets = [o for o in ch.owned(rig, *ch.BUILT, "forma", "malha") if wanted and wanted.lower() in (o.name.lower(), str(o[ch.ROLE]))]
    if not targets:
        raise OpError(f"Alvo desconhecido: {wanted or '(vazio)'}. Há: {', '.join(o.name for o in ch.owned(rig, *ch.BUILT, 'forma', 'malha'))}.")
    if args.get("cor") is None and args.get("rugosidade") is None:
        raise OpError("Informe cor (#RRGGBB ou nome) ou rugosidade (0 a 1).")
    rgb = ch.parse_color(args["cor"]) if args.get("cor") else None
    amount = min(1.0, max(0.0, ch.number(args.get("intensidade", 0.85), "intensidade")))
    rough = None if args.get("rugosidade") is None else min(1.0, max(0.0, ch.number(args["rugosidade"], "rugosidade")))
    state = ch.state_of(rig)
    for o in targets:
        ch.tint(o, rgb, amount, rough)
        state["materiais"][o.name.split(".")[0]] = {"cor": args.get("cor"), "intensidade": amount, "rugosidade": rough}
        yield f"material de {o.name}"
    ch.save_state(rig, state)
    return {"alterados": [o.name for o in targets]}


# ---------------------------------------------------------------------------------------------------------------- formas e malhas
BONES = {"cabeca": "head", "pescoco": "neck_01", "peito": "spine_03", "cintura": "spine_01", "quadril": "pelvis",
         "mao_esquerda": "hand_l", "mao_direita": "hand_r", "antebraco_esquerdo": "lowerarm_l", "antebraco_direito": "lowerarm_r",
         "braco_esquerdo": "upperarm_l", "braco_direito": "upperarm_r", "coxa_esquerda": "thigh_l", "coxa_direita": "thigh_r",
         "pe_esquerdo": "foot_l", "pe_direito": "foot_r"}


def _vector(value, default, name):
    if value is None:
        return Vector(default)
    if not isinstance(value, list) or len(value) != 3:
        raise OpError(f"{name} precisa ser uma lista de 3 números, em metros: [x, y, z].")
    return Vector([ch.number(v, name) for v in value])


def _attach(obj, rig, bone: str) -> None:
    """Presa a um osso (peso 1): acompanha a pose e vai para o .glb com pele."""
    obj.parent = rig
    obj.vertex_groups.clear()
    obj.vertex_groups.new(name=bone).add(range(len(obj.data.vertices)), 1.0, "REPLACE")
    if not any(m.type == "ARMATURE" for m in obj.modifiers):
        obj.modifiers.new("Armature", "ARMATURE").object = rig


@operation("acessorio", "acessório")
def acessorio(args, _ex):
    """Uma peça pronta, medida e encaixada pelo corpo da cena."""
    ch.object_mode()
    ch.collection()
    kind, where = _word(args.get("tipo")), _word(args.get("onde"))
    if kind not in ac.ITEMS and len(near := [k for k in ac.ITEMS if kind and k.startswith(kind + "_")]) == 1:
        kind = near[0]      # "chapéu" = chapeu_de_bruxa
    if kind not in ac.ITEMS:
        raise OpError(f"Acessório desconhecido: {kind or '(vazio)'}. Há: {', '.join(ac.ITEMS)}. Para outra peça, combine formas com criar_forma e ponto.")
    if where and where not in ac.POINTS:
        raise OpError(f"Ponto desconhecido: {where}. Use: {', '.join(ac.POINTS)}.")
    scale = ch.number(args.get("escala", 1.0), "escala")
    if not 0.5 <= scale <= 3:
        raise OpError("escala vai de 0.5 a 3 (1 = o tamanho que serve no corpo).")
    rig = ch.find_rig(args.get("personagem"))
    color, detail = (ch.parse_color(args[k]) if args.get(k) else None for k in ("cor", "cor_detalhe"))
    obj, bone, where, _ = ac.build(rig, kind, where, color, detail, scale, args.get("cravada") is True, args.get("sangue") is True)
    _attach(obj, rig, bone)
    ch.tag(obj, rig, "forma")
    yield f"{kind} em {where}"
    return {"objeto": obj.name, "onde": where, "encaixado": True}


def _word(value) -> str:
    """Um nome da lista, como a IA o escreveu ("Chapéu de bruxa" = chapeu_de_bruxa)."""
    plain = unicodedata.normalize("NFD", str(value or "").strip().lower())
    return "".join(c for c in plain if not unicodedata.combining(c)).replace(" ", "_").replace("-", "_")


# numa peça presa ao corpo, mais que isto é conta errada de quem pediu (uma aba de chapéu tem 0,45 m)
MAX_PART = 1.2


@operation("criar_forma", "criar forma")
def criar_forma(args, _ex):
    ch.object_mode()
    ch.collection()
    kind = str(args.get("tipo") or "cubo").lower()
    makers = {"cubo": lambda: bpy.ops.mesh.primitive_cube_add(size=1), "esfera": lambda: bpy.ops.mesh.primitive_uv_sphere_add(radius=0.5),
              "cilindro": lambda: bpy.ops.mesh.primitive_cylinder_add(radius=0.5, depth=1), "cone": lambda: bpy.ops.mesh.primitive_cone_add(radius1=0.5, depth=1),
              "anel": lambda: bpy.ops.mesh.primitive_torus_add(major_radius=0.4, minor_radius=0.1)}
    if kind not in makers:
        raise OpError(f"Forma desconhecida: {kind}. Use: {', '.join(makers)}.")
    bone = _word(args.get("osso"))
    if bone and bone not in BONES:
        raise OpError(f"Osso desconhecido: {bone}. Use: {', '.join(BONES)}.")
    position, scale = _vector(args.get("posicao"), (0, 0, 0), "posicao"), _vector(args.get("tamanho"), (0.1, 0.1, 0.1), "tamanho")
    rotation = _vector(args.get("rotacao"), (0, 0, 0), "rotacao")
    point = _word(args.get("ponto"))
    if point and point not in ac.POINTS:
        raise OpError(f"Ponto desconhecido: {point}. Use: {', '.join(ac.POINTS)}.")
    rig = ch.find_rig(args.get("personagem")) if bone or point else None
    body = ac.Measured(rig) if rig is not None else None
    if body is not None and max(abs(v) for v in scale) > MAX_PART:
        raise OpError(f"tamanho está em metros e ficou grande demais para uma peça presa ao corpo (máximo {MAX_PART}). Medidas do personagem: {body.summary()}.")
    makers[kind]()
    obj = bpy.context.view_layer.objects.active
    obj.name = str(args.get("nome") or kind)[:40]
    for p in obj.data.polygons:
        p.use_smooth = kind != "cubo"
    obj.data.transform(Matrix.LocRotScale(None, Matrix.Rotation(math.radians(rotation.z), 3, "Z").to_4x4().to_quaternion()
                                          @ Quaternion((0, 1, 0), math.radians(rotation.y)) @ Quaternion((1, 0, 0), math.radians(rotation.x)), scale))
    if point:
        # Encostada no corpo: a base da forma fica no ponto, e o Z dela aponta para fora.
        at, turn = body.point(point)
        base = Vector((0, 0, -min(v.co.z for v in obj.data.vertices)))
        obj.data.transform(Matrix.Translation(at + position) @ turn.to_4x4() @ Matrix.Translation(base))
        _attach(obj, rig, ac.POINTS[point])
        ch.tag(obj, rig, "forma")
    elif rig is not None:
        # Com osso, a posição é relativa a ele.
        obj.data.transform(Matrix.Translation(rig.data.bones[BONES[bone]].head_local + position))
        _attach(obj, rig, BONES[bone])
        ch.tag(obj, rig, "forma")
    else:
        obj.location = position
    ch.tint(obj, ch.parse_color(args.get("cor") or "cinza"), 1.0, 0.5)
    yield obj.name
    return {"objeto": obj.name, **(_fit(obj, body) if body is not None else {})}


def _fit(obj, body) -> dict:
    """O que a IA não vê pela descrição: o tamanho que ficou e se a peça está solta no ar."""
    points = [v.co.copy() for v in obj.data.vertices]
    size = [round(max(p[i] for p in points) - min(p[i] for p in points), 3) for i in range(3)]
    gap = body.gap(obj.data)
    out = {"tamanho_m": size, "distancia_do_corpo_m": round(gap, 3), "medidas_do_personagem": body.summary()}
    if gap > 0.06:
        out["aviso"] = "a peça está solta no ar, longe do corpo: use ponto em vez de osso, ou aproxime com transformar"
    return out


@operation("transformar", "mover objeto")
def transformar(args, _ex):
    ch.object_mode()
    obj = _ours(args.get("objeto"))
    move, factor = _vector(args.get("mover"), (0, 0, 0), "mover"), ch.number(args.get("escala", 1.0), "escala")
    turn = _vector(args.get("girar"), (0, 0, 0), "girar")
    if not 0.01 <= factor <= 100:
        raise OpError("escala precisa ficar entre 0.01 e 100.")
    original = obj.data.copy()
    center = sum((v.co for v in original.vertices), Vector()) / max(1, len(original.vertices))
    frames = 8
    for f in range(1, frames + 1):
        t = f / frames
        spin = Euler([math.radians(a * t) for a in turn]).to_matrix().to_4x4()
        step = Matrix.Translation(center + move * t) @ spin @ Matrix.Scale(1 + (factor - 1) * t, 4) @ Matrix.Translation(-center)
        for v, o in zip(obj.data.vertices, original.vertices):
            v.co = step @ o.co
        obj.data.update()
        yield None
    bpy.data.meshes.remove(original)
    return {"objeto": obj.name}


@operation("excluir", "excluir objeto")
def excluir(args, _ex):
    ch.object_mode()
    obj = _ours(args.get("objeto"))
    name = obj.name
    ch.remove([obj])
    yield f"{name} excluído"
    return {"excluido": name}


def _ours(name):
    """Só objetos criados aqui (formas e malhas): o que o usuário já tinha na cena não é tocado."""
    obj = bpy.data.objects.get(str(name or ""))
    col = bpy.data.collections.get(ch.COLLECTION)
    if obj is None or obj.type != "MESH":
        raise OpError(f"Objeto não encontrado: {name}.")
    if col is None or obj.name not in col.objects or obj.get(ch.ROLE) not in (None, "forma", "malha"):
        raise OpError(f"{name} não é uma forma criada pelo ModBridge: roupa, cabelo e corpo mudam pelas operações próprias.")
    return obj


def _paint_vertex_colors(obj) -> None:
    """Cor por vértice (é o que o TripoSR devolve) vira material; ao exportar, ela é assada numa textura."""
    colors = obj.data.color_attributes
    if not len(colors) or any(n.type == "TEX_IMAGE" for m in obj.data.materials if m and m.use_nodes for n in m.node_tree.nodes):
        return
    mat = bpy.data.materials.new(obj.name)
    mat.use_nodes = True
    nt = mat.node_tree
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    source = nt.nodes.new("ShaderNodeVertexColor")
    source.layer_name = colors[0].name
    nt.links.new(source.outputs["Color"], bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = mat["mb_roughness"] = 0.6
    obj.data.materials.clear()
    obj.data.materials.append(mat)
    for p in obj.data.polygons:
        p.material_index, p.use_smooth = 0, True
    obj["mb_assar"], obj["mb_nome"] = 1024, bpy.path.clean_name(obj.name)


def _anchor(rig, bone: str) -> tuple[Vector, float]:
    """Onde a malha gerada encosta num osso, no espaço do esqueleto, e a altura dela que fica nesse ponto (0 = a base, 0,5 = o
    centro): na mão, a palma; na cabeça, o alto (chapéu). O resto se acerta com transformar ou no próprio Blender."""
    bones, head = rig.data.bones, rig.data.bones[BONES[bone]].head_local.copy()
    if bone.startswith("mao_"):
        finger = bones.get("middle_01_" + BONES[bone][-1])
        return ((head + finger.head_local) / 2 if finger else head), 0.5
    body = ch.owned(rig, "corpo")
    if bone == "cabeca" and body:
        head.z = max((rig.matrix_world.inverted() @ body[0].matrix_world @ Vector(c)).z for c in body[0].bound_box) - 0.03
        return head, 0.0
    return head, 0.5


def _settle(meshes, new, rig, bone: str, name: str, size: float, turn: float, limit: int):
    """Uma malha gerada vem em qualquer escala, posição e hierarquia: vira UM objeto, com o maior lado pedido, a frente para -Y, a
    origem na base (ou no ponto do osso) e no máximo ``max_triangulos``."""
    bpy.context.view_layer.update()
    for o in meshes:
        world = o.matrix_world.copy()
        o.modifiers.clear()
        o.vertex_groups.clear()
        o.data = o.data.copy()
        o.parent = None
        o.data.transform(world)
        if world.determinant() < 0:
            o.data.flip_normals()
        o.matrix_world = Matrix.Identity(4)
    ch.remove([o for o in new if o not in meshes])
    obj = meshes[0]
    if len(meshes) > 1:
        bpy.context.view_layer.update()
        with bpy.context.temp_override(active_object=obj, object=obj, selected_objects=meshes, selected_editable_objects=meshes):
            bpy.ops.object.join()
    obj.name = name

    triangles = sum(len(p.vertices) - 2 for p in obj.data.polygons)
    if triangles > limit > 0:
        obj.modifiers.new("mb_reduzir", "DECIMATE").ratio = limit / triangles
        deps = bpy.context.evaluated_depsgraph_get()
        light = bpy.data.meshes.new_from_object(obj.evaluated_get(deps), preserve_all_data_layers=True, depsgraph=deps)
        obj.modifiers.clear()
        obj.data = light

    obj.data.transform(Matrix.Rotation(math.radians(turn), 4, "Z"))
    lo = Vector(min(v.co[i] for v in obj.data.vertices) for i in range(3))
    hi = Vector(max(v.co[i] for v in obj.data.vertices) for i in range(3))
    target, height = _anchor(rig, bone) if rig is not None else (Vector(), 0.0)
    pivot = Vector(((lo.x + hi.x) / 2, (lo.y + hi.y) / 2, lo.z + (hi.z - lo.z) * height))
    obj.data.transform(Matrix.Translation(target) @ Matrix.Scale(size / max(1e-6, *(hi - lo)), 4) @ Matrix.Translation(-pivot))
    if rig is None and ch.rigs():
        obj.location.x = 0.6 + size / 2      # ao lado do personagem, não dentro dele
    obj.data.update()
    _paint_vertex_colors(obj)
    return obj


@operation("importar_malha", "importar malha")
def importar_malha(args, _ex):
    """Entrada para malhas de fora: modelos baixados e, com ``gerada``, as do gerador 3D do motor. A origem vai para os créditos."""
    ch.object_mode()
    ch.collection()
    path = Path(str(args.get("caminho") or ""))
    importers = {".glb": lambda p: bpy.ops.import_scene.gltf(filepath=p), ".gltf": lambda p: bpy.ops.import_scene.gltf(filepath=p),
                 ".obj": lambda p: bpy.ops.wm.obj_import(filepath=p), ".fbx": lambda p: bpy.ops.import_scene.fbx(filepath=p),
                 ".stl": lambda p: bpy.ops.wm.stl_import(filepath=p)}
    if path.suffix.lower() not in importers or not path.is_file():
        raise OpError(f"Arquivo não encontrado ou de tipo não aceito ({', '.join(importers)}): {path}")
    bone = _word(args.get("osso"))
    if bone and bone not in BONES:
        raise OpError(f"Osso desconhecido: {bone}. Use: {', '.join(BONES)}.")
    rig = ch.find_rig(args.get("personagem")) if bone else None
    size, turn = ch.number(args.get("maior_lado_m", 0.3), "maior_lado_m"), ch.number(args.get("girar_z", 0), "girar_z")
    limit = int(ch.number(args.get("max_triangulos", 20000), "max_triangulos"))
    if not 0.01 <= size <= 50 or limit < 1:
        raise OpError("maior_lado_m vai de 0.01 a 50, e max_triangulos precisa ser positivo.")
    yield f"lendo {path.name}"
    before = set(bpy.data.objects)
    importers[path.suffix.lower()](str(path))
    new = [o for o in bpy.data.objects if o not in before]
    meshes = [o for o in new if o.type == "MESH"]
    if not meshes:
        ch.remove(new)
        raise OpError(f"{path.name} não tem malhas.")
    if args.get("altura_m"):
        points = [o.matrix_world @ Vector(c) for o in meshes for c in o.bound_box]
        factor = ch.number(args["altura_m"], "altura_m") / max(1e-6, max(p.z for p in points) - min(p.z for p in points))
        for o in [o for o in new if o.parent is None]:
            o.matrix_world = Matrix.Scale(factor, 4) @ o.matrix_world
        bpy.context.view_layer.update()
    if args.get("gerada"):
        meshes = [_settle(meshes, new, rig, bone, str(args.get("nome") or "Objeto gerado")[:40], size, turn, limit)]
        if rig is not None:
            # A malha já está no espaço do esqueleto.
            _attach(meshes[0], rig, BONES[bone])
    elif rig is not None:
        for o in meshes:
            world = o.matrix_world.copy()
            o.data = o.data.copy()
            o.parent = None
            o.data.transform(Matrix.Translation(rig.data.bones[BONES[bone]].head_local) @ world)
            o.matrix_world = Matrix.Identity(4)
            _attach(o, rig, BONES[bone])
        ch.remove([o for o in new if o not in meshes])
    if rig is not None:
        for o in meshes:
            ch.tag(o, rig, "malha")
        state = ch.state_of(rig)
        state["fontes"].append({"arquivo": path.name, "autor": str(args.get("autor") or ""), "licenca": str(args.get("licenca") or ""),
                                "redistribuir": bool(args.get("redistribuir"))})
        ch.save_state(rig, state)
    yield "malha importada"
    center, size = _bounds(meshes)
    yield from view.move(center, size, "tres_quartos")
    return {"objetos": [o.name for o in meshes]}


# ---------------------------------------------------------------------------------------------------------------- pose e câmera
# Giros em graus, em eixos do mundo (X = direita da tela, Y = para trás, Z = para cima); os filhos acompanham.
POSES = {
    "repouso": {},
    "bracos_abaixados": {"upperarm_l": ("Y", 38), "upperarm_r": ("Y", -38)},
    "bracos_abertos": {"upperarm_l": ("Y", -48), "upperarm_r": ("Y", 48)},
    "acenar": {"upperarm_l": ("Y", 38), "upperarm_r": ("Y", 70), "lowerarm_r": ("Y", 70)},
    "maos_na_cintura": {"upperarm_l": ("Y", 12), "upperarm_r": ("Y", -12), "lowerarm_l": ("Y", 95), "lowerarm_r": ("Y", -95)},
    "andar": {"thigh_l": ("X", -24), "calf_l": ("X", 12), "thigh_r": ("X", 20), "calf_r": ("X", 22),
              "upperarm_l": ("Y", 38), "upperarm_r": ("Y", -38)},
    "sentar": {"thigh_l": ("X", -88), "thigh_r": ("X", -88), "calf_l": ("X", 88), "calf_r": ("X", 88),
               "upperarm_l": ("Y", 32), "upperarm_r": ("Y", -32)},
}


@operation("pose", "pose")
def pose(args, _ex):
    ch.object_mode()
    rig = ch.find_rig(args.get("personagem"))
    name = str(args.get("nome") or "repouso").lower()
    if name not in POSES:
        raise OpError(f"Pose desconhecida: {name}. Use: {', '.join(POSES)}.")
    if (moving := _current_action(rig)) is not None and MOTION in moving:
        # a animação de vídeo desfaria a pose no quadro seguinte; ela continua na lista
        moving.use_fake_user = True
        rig.animation_data.action = None
    bones = rig.pose.bones
    start = {}
    for pb in bones:
        pb.rotation_mode = "QUATERNION"
        start[pb.name] = pb.rotation_quaternion.copy()
        pb.rotation_quaternion = Quaternion()
    bpy.context.view_layer.update()
    for bone, (axis, degrees) in POSES[name].items():
        pb = bones.get(bone)
        if pb is None:
            continue
        head = Matrix.Translation(pb.head)
        pb.matrix = head @ Matrix.Rotation(math.radians(degrees), 4, axis) @ head.inverted() @ pb.matrix
        bpy.context.view_layer.update()
    end = {pb.name: pb.rotation_quaternion.copy() for pb in bones}
    frames = 14
    for f in range(1, frames + 1):
        t = f / frames
        t = t * t * (3 - 2 * t)
        for pb in bones:
            pb.rotation_quaternion = start[pb.name].slerp(end[pb.name], t)
        yield f"pose: {name}" if f == 1 else None
    return {"pose": name}


FRAMES = ("corpo", "rosto", "tronco", "pes")


@operation("camera", "câmera", undoable=False)
def camera(args, _ex):
    side = str(args.get("lado") or "frente").lower()
    frame = str(args.get("enquadramento") or "corpo").lower()
    if side not in view.SIDES or frame not in FRAMES:
        raise OpError(f"Use lado: {', '.join(view.SIDES)}; enquadramento: {', '.join(FRAMES)}.")
    rig = ch.find_rig(args.get("personagem"))
    center, size = _bounds(ch.owned(rig, *ch.BUILT, "forma", "malha"))
    b = rig.data.bones
    if frame == "rosto":
        center, size = rig.matrix_world @ b["head"].head_local + Vector((0, 0, 0.09)), 0.42
    elif frame == "tronco":
        center, size = rig.matrix_world @ b["spine_03"].head_local, 0.95
    elif frame == "pes":
        center, size = rig.matrix_world @ b["foot_l"].head_local * 1.0, 0.7
        center.x = 0
    yield f"câmera: {frame}, {side}"
    yield from view.move(center, size, side)
    return {}


# ---------------------------------------------------------------------------------------------------------------- animação
MOTION, MOTION_BEFORE = "mb_movimento", "mb_anterior"      # na ação criada aqui: o esqueleto, e a ação que estava antes
_preview: dict = {}                                         # o intervalo da linha do tempo antes de tocar


def _armatures() -> list:
    return [o for o in bpy.context.scene.objects if o.type == "ARMATURE"]


def _selected_armature():
    active = bpy.context.view_layer.objects.active
    chosen = [o for o in bpy.context.selected_objects if o is not active]
    for o in ([active] if active is not None and active.select_get() else []) + chosen:
        rig = o if o.type == "ARMATURE" else o.find_armature()
        if rig is not None and rig.name in bpy.context.scene.objects:
            return rig
    return None


def _armature(name=None):
    """A armadura pedida; sem nome, a selecionada (ou a dona da malha selecionada), a única da cena ou o último personagem."""
    found, name = _armatures(), str(name or "").strip()
    if name:
        same = [o for o in found if o.name == name] or [o for o in found if o.name.lower() == name.lower()]
        if not same:
            raise OpError(f"Esqueleto não encontrado: {name}. Há: {', '.join(o.name for o in found) or 'nenhum'}.")
        return same[0]
    rig = _selected_armature() or (found[0] if len(found) == 1 else None) or next(reversed(ch.rigs()), None)
    if rig is None:
        raise OpError("Selecione no Blender o esqueleto que recebe o movimento." if found
                      else "Não há esqueleto na cena: crie um personagem ou abra um arquivo com um.")
    return rig


def _current_action(rig):
    return rig.animation_data.action if rig.animation_data else None


def _motion(name):
    """Só as ações criadas por aplicar_movimento: as do usuário não são tocadas."""
    action = bpy.data.actions.get(str(name or ""))
    if action is None:
        raise OpError(f"Animação não encontrada: {name or '(vazio)'}.")
    if MOTION not in action:
        raise OpError(f"{action.name} não foi criada pelo ModBridge: ela só muda pelo próprio Blender.")
    return action


def _motion_rig(action):
    return next((o for o in _armatures() if _current_action(o) == action), None) or _armature(action[MOTION])


def _activate(rig, action) -> None:
    data = rig.animation_data_create()
    if data.use_tweak_mode:
        raise OpError("Saia da edição de faixa no editor NLA (Tab) e tente de novo.")
    before = data.action
    if before is not None and before != action:
        before.use_fake_user = True     # sem isto o Blender a descartaria ao salvar
    data.action = action
    slots = getattr(action, "slots", None)      # Blender 4.4+
    if slots and data.action_slot is None:
        data.action_slot = slots[0]


def _stop_preview() -> None:
    """Para a prévia e devolve o intervalo da linha do tempo como estava."""
    wm = bpy.context.window_manager
    for window in (wm.windows if wm else ()):
        if window.screen.is_animation_playing:
            with bpy.context.temp_override(window=window):
                bpy.ops.screen.animation_cancel(restore_frame=False)
    scene = bpy.data.scenes.get(_preview.get("cena", ""))
    if scene is not None:
        # o fim antes do começo empurraria o outro: põe o que cabe primeiro
        scene.frame_preview_start = min(_preview["inicio"], scene.frame_preview_end)
        scene.frame_preview_end, scene.frame_preview_start = _preview["fim"], _preview["inicio"]
        scene.use_preview_range = _preview["usa"]
    _preview.clear()


@operation("listar_armaduras", "esqueletos da cena", undoable=False)
def listar_armaduras(_args, _ex):
    yield None
    selected, characters = _selected_armature(), ch.rigs()
    return {"armaduras": [{"nome": o.name, "ossos": len(o.data.bones), "personagem": o in characters, "selecionada": o is selected,
                           "animacao": action.name if (action := _current_action(o)) else None} for o in _armatures()]}


@operation("listar_animacoes", "animações de vídeo", undoable=False)
def listar_animacoes(_args, _ex):
    yield None
    playing = [a for o in _armatures() if (a := _current_action(o))]
    return {"animacoes": [{"nome": a.name, "armadura": a[MOTION], "inicio": int(a.frame_range[0]), "fim": int(a.frame_range[1]),
                           "em_uso": a in playing} for a in bpy.data.actions if MOTION in a]}


@operation("aplicar_movimento", "aplicar movimento")
def aplicar_movimento(args, _ex):
    """O .glb animado do motor vira uma ação NOVA na armadura: a pose de descanso e as ações de antes ficam como estão."""
    ch.object_mode()
    path = Path(str(args.get("caminho") or ""))
    if not path.is_absolute() or path.suffix.lower() != ".glb" or not path.is_file():
        raise OpError(f"Arquivo de movimento não encontrado (precisa ser o caminho completo de um .glb): {path}")
    bones = args.get("mapa")
    if bones is not None and not (isinstance(bones, dict) and all(v is None or isinstance(v, str) for v in bones.values())):
        raise OpError("mapa precisa ligar cada osso do personagem a um osso do movimento, ou a nulo para deixá-lo de fora.")
    start, fps = ch.number(args.get("inicio") or 1, "inicio"), args.get("fps")
    if not 0 <= start <= 1_000_000:
        raise OpError("inicio é o primeiro quadro: de 0 a 1000000.")
    fps = None if fps is None else ch.number(fps, "fps")
    rig = _armature(args.get("armadura"))
    name = " ".join(str(args.get("nome") or "").split())[:60] or path.stem
    _stop_preview()
    yield f"aplicando {name} em {rig.name}"
    before = _current_action(rig)
    try:
        done = movimento.aplicar(str(path), rig.name, name, no_lugar=args.get("no_lugar") is True,
                                 escala_auto=args.get("escala_auto") is not False, mapa=bones, inicio=int(start), fps=fps)
    except movimento.ErroMovimento as e:
        raise OpError(str(e)) from e
    action = bpy.data.actions[done["acao"]]
    action[MOTION] = rig.name
    if before is not None:
        # sobre outro movimento nosso, a de antes é a que ele guardava
        origin = before.get(MOTION_BEFORE) if MOTION in before else before.name
        if origin:
            action[MOTION_BEFORE] = origin
    bpy.context.scene.frame_set(done["inicio"])
    yield f"{action.name}: {len(done['ligados'])} ossos, {done['quadros']} quadros"
    return {"animacao": action.name, "armadura": rig.name, "inicio": done["inicio"], "fim": done["fim"], "quadros": done["quadros"],
            "ossos_ligados": len(done["ligados"]), "sem_par": done["sem_par"][:40], "avisos": done["avisos"]}


@operation("tocar_animacao", "tocar animação", undoable=False)
def tocar_animacao(args, _ex):
    ch.object_mode()
    action = _motion(args.get("animacao"))
    rig = _motion_rig(action)
    if view.find() is None:
        raise OpError("Abra uma vista 3D no Blender para ver a prévia.")
    _stop_preview()
    _activate(rig, action)
    scene = bpy.context.scene
    first, last = int(action.frame_range[0]), max(int(action.frame_range[1]), int(action.frame_range[0]) + 1)
    # só o intervalo da prévia muda, e volta ao parar: o começo e o fim da cena são do usuário
    _preview.update(cena=scene.name, usa=scene.use_preview_range, inicio=scene.frame_preview_start, fim=scene.frame_preview_end)
    scene.use_preview_range = True
    scene.frame_preview_end = last
    scene.frame_preview_start = first
    scene.frame_set(first)
    bpy.ops.screen.animation_play()
    yield f"tocando {action.name}"
    return {"animacao": action.name, "armadura": rig.name}


@operation("parar_animacao", "parar a prévia", undoable=False)
def parar_animacao(_args, _ex):
    _stop_preview()
    yield "prévia parada"
    return {}


@operation("apagar_animacao", "apagar animação")
def apagar_animacao(args, _ex):
    ch.object_mode()
    action = _motion(args.get("animacao"))
    name, before = action.name, bpy.data.actions.get(str(action.get(MOTION_BEFORE) or ""))
    _stop_preview()
    users = [o for o in bpy.data.objects if o.type == "ARMATURE" and _current_action(o) == action]
    if any(o.animation_data.use_tweak_mode for o in users):
        raise OpError("Saia da edição de faixa no editor NLA (Tab) e tente de novo.")
    bpy.data.actions.remove(action)
    for rig in users:
        if before is not None:
            _activate(rig, before)
        else:
            for pb in rig.pose.bones:       # sem ação, a pose ficaria presa no último quadro
                pb.matrix_basis.identity()
    bpy.context.scene.frame_set(bpy.context.scene.frame_current)
    yield f"{name} apagada"
    return {"apagada": name}


# ---------------------------------------------------------------------------------------------------------------- arquivos
def _target(args, extension: str) -> Path:
    path = Path(str(args.get("caminho") or ""))
    if not path.is_absolute() or path.suffix.lower() != extension:
        raise OpError(f"Informe o caminho completo de um arquivo {extension}.")
    if not path.parent.is_dir():
        raise OpError(f"A pasta não existe: {path.parent}")
    if path.exists() and args.get("confirmado") is not True:
        raise OpError(f"{path} já existe. Confirme para substituir.", "existe")
    return path


@operation("salvar", "salvar", undoable=False)
def salvar(args, _ex):
    ch.object_mode()
    path = _target(args, ".blend")
    ch.ensure_dressed()
    yield f"salvando {path.name}"
    bpy.ops.wm.save_as_mainfile(filepath=str(path), copy=bool(args.get("copia")))
    return {"arquivo": str(path)}


@operation("exportar_glb", "exportar .glb", undoable=False)
def exportar_glb(args, _ex):
    """Assa as texturas e exporta num segundo Blender sem janela, a partir de uma cópia: esta cena não muda nem trava."""
    ch.object_mode()
    rig = ch.find_rig(args.get("personagem"))
    path = _target(args, ".glb")
    ch.ensure_dressed()
    yield from _second_blender(path, "exportar.py", {"rig": rig.name, "escala": 0.5 if args.get("rascunho") else 1.0}, args.get("guardar"))
    return {"arquivo": str(path), "bytes": path.stat().st_size, "sexo": "male" if ch.state_of(rig)["macros"]["gender"] > 0.5 else "female"}


@operation("exportar_objeto", "exportar objeto", undoable=False)
def exportar_objeto(args, _ex):
    """Objetos soltos (os pedidos ou os selecionados, com os filhos) num .glb só, com as texturas assadas se precisar."""
    ch.object_mode()
    names = args.get("objetos") or [o.name for o in _selected_items()]
    if not isinstance(names, list) or not names:
        raise OpError("Selecione no Blender o objeto a enviar.")
    for name in names:
        o = bpy.context.scene.objects.get(str(name))
        if o is None:
            raise OpError(f"Objeto não encontrado: {name}.")
        if not _is_item(o):
            raise OpError(f"{name} não pode virar um item: escolha uma malha solta e visível.")
    path = _target(args, ".glb")
    request = {"objetos": names, "textura": 512 if args.get("rascunho") else 1024}
    if args.get("inteiro"):     # onde deixar a malha sem redução, se ela for pesada
        request["inteiro"] = str(_target({"caminho": args["inteiro"]}, ".glb"))
    yield from _second_blender(path, "exportar_objeto.py", request, args.get("guardar"))
    return {"arquivo": str(path), "bytes": path.stat().st_size, "objetos": names}


def _second_blender(path: Path, script: str, request: dict, keep=None):
    """``keep``: guarda também a cena (.blend) que gerou o arquivo, para "Editar no Blender" abrir depois."""
    if keep:
        keep = _target({"caminho": keep}, ".blend")
    existed = path.exists()      # já confirmado por quem chamou
    folder = tempfile.TemporaryDirectory(prefix="modbridge-glb-", ignore_cleanup_errors=True)
    process = None
    try:
        copy, out, log = Path(folder.name) / "cena.blend", Path(folder.name) / "saida.glb", Path(folder.name) / "log.txt"
        yield "copiando a cena"
        bpy.ops.wm.save_as_mainfile(filepath=str(copy), copy=True)
        request = {**request, "saida": str(out),
                   "authoring": ch._authoring or str(Path(__file__).resolve().parents[2] / "mb-avatar" / "authoring")}
        env = {k: v for k, v in os.environ.items() if not k.startswith("MB_BLENDER_")}
        with open(log, "w", encoding="utf-8") as output:
            process = subprocess.Popen(
                [bpy.app.binary_path, "-b", str(copy), "--python-exit-code", "3", "--python",
                 str(Path(__file__).with_name(script)), "--", json.dumps(request)],
                stdout=output, stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL, env=env,
                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        seen = 0
        while True:
            done = process.poll() is not None
            lines = log.read_text(encoding="utf-8", errors="replace").splitlines()
            steps = [line[9:] for line in lines if line.startswith("MB_PASSO ")]
            if len(steps) > seen:
                yield steps[seen]
                seen += 1
                continue
            if done:
                break
            yield None
        if process.returncode != 0 or not out.is_file():
            tail = "\n".join([line for line in lines if line.strip() and not line.startswith(("[INFO", "[DEBUG", "Blender ", "MB_PASSO"))][-8:])
            raise OpError(f"A exportação falhou (código {process.returncode}).\n{tail}")
        # Confere de novo: o arquivo pode ter aparecido enquanto as texturas eram assadas.
        if path.exists() and not existed:
            raise OpError(f"{path} já existe. Confirme para substituir.", "existe")
        os.replace(out, path) if out.drive == path.drive else path.write_bytes(out.read_bytes())
        if keep:
            shutil.copyfile(copy, keep)
    finally:
        if process is not None and process.poll() is None:
            process.kill()       # parou no meio
            process.wait()
        folder.cleanup()


@operation("desfazer", "desfazer", undoable=False)
def desfazer(_args, _ex):
    yield None
    if not bpy.ops.ed.undo.poll():
        raise OpError("Não há nada para desfazer no Blender.")
    bpy.ops.ed.undo()
    yield "desfeito"
    return {"personagens": [r.name for r in ch.rigs()]}


# ---------------------------------------------------------------------------------------------------------------- Python livre
@operation("permitir_python", "permissão de Python", undoable=False)
def permitir_python(args, ex):
    yield None
    ex.allow_python = args.get("ligado") is True
    return {"ligado": ex.allow_python}


@operation("python", "Python")
def python(args, ex):
    if not ex.allow_python:
        raise OpError("Executar Python está desligado: ligue a opção no painel Blender do Studio.", "recusado")
    code = str(args.get("codigo") or "")
    yield "executando o código aprovado"
    output = io.StringIO()
    try:
        with contextlib.redirect_stdout(output):
            exec(compile(code, "<ModBridge>", "exec"), {"__name__": "__modbridge__", "bpy": bpy})  # noqa: S102 — aprovado pelo usuário
    except Exception:  # noqa: BLE001
        raise OpError("O código falhou:\n" + traceback.format_exc(limit=4)) from None
    finally:
        ch.ensure_dressed()
    return {"saida": output.getvalue()[-4000:]}
