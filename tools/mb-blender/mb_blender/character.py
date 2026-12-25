"""Personagem no Blender aberto, reaproveitando a autoria do mb-avatar (tools/mb-avatar/authoring).

O corpo do MPFB fica guardado como MOLDE (oculto, com os alvos de forma vivos). O que se vê é a MONTAGEM: cópias do molde com as
máscaras aplicadas, mais roupa e cabelo feitos sobre elas. Mudou uma medida → muda o molde e a montagem é refeita com as mesmas
escolhas. As escolhas ficam em JSON no próprio rig (``mb_estado``): salvar o .blend guarda tudo, e o exportador lê de lá.

O corpo nunca aparece sem roupa: a montagem nasce com a MALHA NEUTRA (macacão liso e opaco, do pescoço aos punhos e tornozelos,
com a pele de baixo escondida), que só sai quando entra uma roupa completa e volta quando ela é tirada. O molde nunca é
desenhado. Todo personagem é adulto (``MIN_AGE``).

Todas as funções de etapa são geradores (ver executor.py).
"""

from __future__ import annotations

import json
import sys
from pathlib import Path

import bpy

from .executor import OpError

COLLECTION = "ModBridge"
STATE = "mb_estado"
ROLE = "mb_papel"           # corpo | neutra | olhos | sobrancelhas | cilios | sapato | roupa | cabelo | forma | malha | obra | molde_*
OWNER = "mb_personagem"
BUILT = ("corpo", "neutra", "olhos", "sobrancelhas", "cilios", "sapato", "roupa", "cabelo")

_authoring: str | None = None

SKINS = {"feminino": "young_caucasian_female", "masculino": "young_caucasian_male"}
PRESETS = ("feminino", "masculino", "lucy", "kael")

# Medidas de -1 (menos) a 1 (mais) → alvos do MPFB (diminuir, aumentar).
MEASURES = {
    "cintura": [("measure-waist-circ-decr", "measure-waist-circ-incr")],
    "quadril": [("measure-hips-circ-decr", "measure-hips-circ-incr")],
    "busto": [("measure-bust-circ-decr", "measure-bust-circ-incr")],
    "ombros": [("measure-shoulder-dist-decr", "measure-shoulder-dist-incr")],
    "gluteos": [("buttocks-volume-decr", "buttocks-volume-incr")],
    "abdomen_definido": [("stomach-tone-decr", "stomach-tone-incr")],
    "costas_em_v": [("torso-vshape-decr", "torso-vshape-incr")],
    "coxas": [(f"{s}-upperleg-muscle-decr", f"{s}-upperleg-muscle-incr") for s in "lr"],
    "bracos": [(f"{s}-upperarm-muscle-decr", f"{s}-upperarm-muscle-incr") for s in "lr"],
    "macas_do_rosto": [(f"{s}-cheek-bones-decr", f"{s}-cheek-bones-incr") for s in "lr"],
    "bochechas": [(f"{s}-cheek-volume-decr", f"{s}-cheek-volume-incr") for s in "lr"],
    "queixo": [("chin-width-decr", "chin-width-incr")],
    "nariz": [("nose-scale-horiz-decr", "nose-scale-horiz-incr")],
    "labios": [("mouth-lowerlip-volume-decr", "mouth-lowerlip-volume-incr"), ("mouth-upperlip-volume-decr", "mouth-upperlip-volume-incr")],
}
# Macros do corpo inteiro, de 0 a 1. Na escala do MakeHuman, idade 0.5 = 25 anos e 1 = 90: abaixo de 0.5 a escala desce até a
# infância, então 0.5 é o piso de qualquer personagem (pedido, .blend salvo ou editado à mão).
MACROS = {"altura": "height", "musculos": "muscle", "peso": "weight", "idade": "age", "seios": "cupsize"}
MIN_AGE = 0.5

OUTFITS = {"vestido_de_tango": "lucy", "traje_tecnico": "lucy_traje", "casaco_de_couro": "kael"}
HAIR = {"rabo_de_cavalo": "lucy", "curto_repartido": "kael"}

COLORS = {
    "preto": "#141416", "branco": "#EDEDED", "cinza": "#7F8288", "prata": "#C4C8D0", "loiro": "#C9A86A", "castanho": "#5A3B26",
    "ruivo": "#A4472A", "vermelho": "#A81E24", "vinho": "#5E1426", "rosa": "#D77A9B", "roxo": "#5D3A8C", "azul": "#2B4C9B",
    "azul_marinho": "#16213F", "verde": "#2F6B3C", "verde_musgo": "#46502C", "amarelo": "#D9B52F", "laranja": "#CE6A22",
    "marrom": "#4A2F1C", "bege": "#C9B28E", "dourado": "#B8892B",
}


def set_authoring(path: str | None) -> None:
    global _authoring
    _authoring = path


def modules():
    """Módulos da autoria (importados no primeiro uso; exigem o MPFB2)."""
    folder = _authoring or str(Path(__file__).resolve().parents[2] / "mb-avatar" / "authoring")
    if not (Path(folder) / "make_avatar.py").is_file():
        raise OpError(f"A pasta de autoria do mb-avatar não foi encontrada ({folder}).")
    if folder not in sys.path:
        sys.path.insert(0, folder)
    try:
        import garments
        import hair
        import make_avatar
        import recipes
        import specs
    except ModuleNotFoundError as e:
        raise OpError("Falta a extensão MPFB2 neste Blender: Editar › Preferências › Obter extensões › \"MPFB\" "
                      f"(e o pacote de assets CC0 do MakeHuman). Detalhe: {e}", "mpfb") from e
    return make_avatar, garments, hair, recipes, specs


# ---------------------------------------------------------------------------------------------------------------- utilidades
def parse_color(text) -> tuple[float, float, float]:
    """``#RRGGBB`` ou um nome de COLORS → sRGB 0..1."""
    value = COLORS.get(str(text or "").strip().lower().replace(" ", "_"), str(text or "").strip()).lstrip("#")
    try:
        if len(value) != 6:
            raise ValueError
        return tuple(int(value[i:i + 2], 16) / 255 for i in (0, 2, 4))
    except ValueError:
        raise OpError(f"Cor desconhecida: {text}. Use #RRGGBB ou: {', '.join(COLORS)}.") from None


def linear(rgb) -> tuple[float, float, float]:
    return tuple(c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4 for c in rgb)


def collection() -> bpy.types.Collection:
    """Coleção do ModBridge, ativa: o que as ferramentas criam não se mistura com o que já estava na cena."""
    col = bpy.data.collections.get(COLLECTION)
    if col is None:
        col = bpy.data.collections.new(COLLECTION)
    scene = bpy.context.scene
    if col.name not in scene.collection.children:
        scene.collection.children.link(col)
    layer = bpy.context.view_layer.layer_collection.children.get(col.name)
    if layer is not None:
        layer.exclude = False
        bpy.context.view_layer.active_layer_collection = layer
    return col


def object_mode() -> None:
    active = bpy.context.view_layer.objects.active
    if active is not None and active.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")


def rigs() -> list:
    return [o for o in bpy.context.scene.objects if o.type == "ARMATURE" and STATE in o]


def find_rig(name: str | None = None):
    found = rigs()
    if name:
        found = [r for r in found if r.name.lower() == str(name).lower()]
    if not found:
        raise OpError("Não há personagem do ModBridge na cena: crie um com criar_corpo." if not name
                      else f"Personagem não encontrado: {name}. Há: {', '.join(r.name for r in rigs()) or 'nenhum'}.")
    return found[-1]


def state_of(rig) -> dict:
    return adult(json.loads(rig[STATE]))


def adult(state: dict) -> dict:
    """Garante a idade mínima, venha o estado de onde vier (pedido, predefinição ou .blend)."""
    try:
        age = float(state["macros"].get("age", MIN_AGE))
    except (TypeError, ValueError):
        age = MIN_AGE
    state["macros"]["age"] = min(1.0, max(MIN_AGE, age)) if age == age else MIN_AGE
    return state


def save_state(rig, state: dict) -> None:
    rig[STATE] = json.dumps(adult(state), ensure_ascii=False)


def owned(rig, *roles) -> list:
    return [o for o in bpy.data.objects if o.get(OWNER) == rig.name and (not roles or o.get(ROLE) in roles)]


def tag(obj, rig, role: str) -> None:
    obj[ROLE], obj[OWNER] = role, rig.name


def remove(objects) -> None:
    for o in list(objects):
        bpy.data.objects.remove(o, do_unlink=True)


# ---------------------------------------------------------------------------------------------------------------- molde
def new_state(args: dict) -> dict:
    _M, _g, _h, _r, specs = modules()
    base = str(args.get("base") or "feminino").lower()
    if base not in PRESETS:
        raise OpError(f"Base desconhecida: {base}. Use: {', '.join(PRESETS)}.")
    spec = specs.SPECS[base if base in specs.SPECS else ("kael" if base == "masculino" else "lucy")]
    preset = base in specs.SPECS
    macros = dict(spec["macros"], race=dict(spec["macros"]["race"]))
    if not preset:
        macros.update(gender=1.0 if base == "masculino" else 0.0, muscle=0.55, weight=0.5, height=0.6, proportions=0.8, cupsize=0.5)
    state = {"versao": 1, "base": base, "macros": macros, "alvos": dict(spec["targets"]) if preset else {}, "medidas": {},
             "pele": spec["skin"] if preset else SKINS[base], "olhos": spec["eyes"], "cor_dos_olhos": spec["eye_color"],
             "sobrancelhas": spec["eyebrows"], "sapato": spec["shoes"], "maquiagem": spec.get("makeup"),
             "rosto": spec.get("rosto") if preset else None, "iris": spec.get("iris") if preset else None,
             "cabelo": None, "roupa": None, "materiais": {}, "fontes": []}
    apply_measures(state, args)
    return adult(state)


def apply_measures(state: dict, args: dict) -> list[str]:
    changed = []
    for key, macro in MACROS.items():
        if args.get(key) is not None:
            value = min(1.0, max(0.0, number(args[key], key)))
            state["macros"][macro] = max(MIN_AGE, value) if macro == "age" else value
            changed.append(key)
    for key in MEASURES:
        if args.get(key) is not None:
            state["medidas"][key] = min(1.0, max(-1.0, number(args[key], key)))
            changed.append(key)
    return changed


def number(value, name: str) -> float:
    try:
        return float(value)
    except (TypeError, ValueError):
        raise OpError(f"{name} precisa ser um número.") from None


def target_values(state: dict) -> dict[str, float]:
    values = dict(state["alvos"])
    for key, value in state["medidas"].items():
        for low, high in MEASURES[key]:
            values.pop(low, None)
            values.pop(high, None)
            if value:
                values[low if value < 0 else high] = abs(value)
    return values


def _load_targets(h, values: dict[str, float]) -> None:
    from bl_ext.blender_org.mpfb.services.targetservice import TargetService
    keys = h.data.shape_keys.key_blocks if h.data.shape_keys else {}
    for name, value in values.items():
        if name in keys:
            keys[name].value = value
        else:
            path = TargetService.target_full_path(name)
            if path:
                TargetService.load_target(h, path, weight=value, name=name)
    every = {t for pairs in MEASURES.values() for pair in pairs for t in pair}
    for name in every:
        if name in keys and name not in values:
            keys[name].value = 0.0


def veil(*objects) -> None:
    """O molde é só cálculo: vira caixa no viewport e não entra em render (o MPFB precisa dele "visível" para trabalhar)."""
    for o in objects:
        if o.type == "MESH":
            o.display_type = "BOUNDS"
            o.hide_render = True


def create(name: str, state: dict):
    """Molde completo. Devolve o rig."""
    adult(state)
    M, *_ = modules()
    from bl_ext.blender_org.mpfb.services.humanservice import HumanService
    taken = {o.name for o in bpy.data.objects}
    final, n = name, 2
    while final in taken:
        final, n = f"{name}_{n}", n + 1
    before = set(bpy.data.objects)
    h = HumanService.create_human(macro_detail_dict=state["macros"], feet_on_ground=True)
    veil(h)
    yield "malha do corpo"
    _load_targets(h, target_values(state))
    yield "proporções"
    rig = HumanService.add_builtin_rig(h, "game_engine", import_weights=True)
    rig.name = final
    save_state(rig, state)
    tag(h, rig, "molde_corpo")
    yield "esqueleto"
    HumanService.set_character_skin(M.asset("skins", state["pele"], ".mhmat"), h, skin_type="MAKESKIN")
    yield "pele"
    for role, kind, atype, asset in (("olhos", "eyes", "Eyes", state["olhos"]), ("sobrancelhas", "eyebrows", "Eyebrows", state["sobrancelhas"]),
                                     ("cilios", "eyelashes", "Eyelashes", "eyelashes01"), ("sapato", "clothes", "Clothes", state["sapato"])):
        if not asset:
            continue        # a Lucy não usa sapato do pacote: a bota é feita sobre o pé do corpo
        o = HumanService.add_mhclo_asset(M.asset(kind, asset), h, asset_type=atype, subdiv_levels=0, material_type="MAKESKIN")
        tag(o, rig, "molde_" + role)
        veil(o)
        yield role
    for o in set(bpy.data.objects) - before:
        if ROLE not in o and o is not rig:
            tag(o, rig, "molde_extra")
            veil(o)
    HumanService.refit(h)
    yield from build(rig)
    return rig


def reshape(rig, state: dict):
    """Aplica medidas novas no molde (que não é desenhado) e refaz a montagem; a anterior fica à vista até lá."""
    modules()
    from bl_ext.blender_org.mpfb.entities.objectproperties import HumanObjectProperties
    from bl_ext.blender_org.mpfb.services.humanservice import HumanService
    from bl_ext.blender_org.mpfb.services.targetservice import TargetService
    adult(state)
    h = mold(rig, "corpo")
    for o in owned(rig):
        if str(o.get(ROLE)).startswith("molde_"):
            veil(o)
            o.hide_set(False)
    for key, value in state["macros"].items():
        if key != "race":
            HumanObjectProperties.set_value(key, value, entity_reference=h)
    TargetService.reapply_macro_details(h, remove_zero_weight_targets=False)
    _load_targets(h, target_values(state))
    yield "medidas"
    HumanService.refit(h)
    save_state(rig, state)
    yield "ajuste do esqueleto"
    yield from build(rig)


def mold(rig, role: str):
    found = owned(rig, "molde_" + role)
    if not found:
        raise OpError(f"O molde do personagem ({role}) não está mais na cena: crie o corpo de novo.")
    return found[0]


# ---------------------------------------------------------------------------------------------------------------- montagem
def _copy(rig, role: str):
    src = mold(rig, role)
    src.hide_set(False)
    o = src.copy()
    o.data = src.data.copy()
    o.display_type, o.hide_render = "TEXTURED", False
    collection().objects.link(o)
    # Sem as marcas do MPFB: ele acha o corpo-base pelas propriedades, e só o molde deve contar.
    for key in [k for k in o.keys() if k.upper().startswith("MPFB")]:
        del o[key]
    tag(o, rig, role)
    o.name = f"{rig.name}_{role}"
    return o


def build(rig):
    """Refaz a montagem inteira a partir do molde e das escolhas guardadas."""
    M, garments, *_ = modules()
    state = state_of(rig)
    remove(owned(rig, *BUILT))
    _mold_clothes(rig, state)
    parts = {"corpo": _copy(rig, "corpo"), "olhos": _copy(rig, "olhos"), "sobrancelhas": _copy(rig, "sobrancelhas"),
             "cilios": _copy(rig, "cilios")}
    if owned(rig, "molde_sapato"):
        parts["sapato"] = _copy(rig, "sapato")
    for o in owned(rig):
        if str(o.get(ROLE)).startswith("molde_"):
            veil(o)
            o.hide_set(True)
    rig.hide_set(True)
    M.apply_masks(parts["corpo"])
    if state.get("rosto"):  # rosto por referência (Lucy): proporções e pele; as sobrancelhas vêm na pele
        M.face.fit(parts["corpo"], {"eyes": parts["olhos"], "eyelashes": parts["cilios"]}, state["rosto"])
        remove([parts.pop("sobrancelhas")])
        M.face_skin(parts["corpo"], state["rosto"])
    build_neutral(rig)      # antes do primeiro yield: a tela nunca redesenha o corpo sem ela
    M.drop_cornea(parts["olhos"])
    eye = M.DATA / "eyes" / "materials" / f"{state['cor_dos_olhos']}_eye.png"
    eye_img = bpy.data.images.load(str(eye), check_existing=True) if eye.is_file() else None
    if eye_img is not None and state.get("iris"):
        eye_img = M.face.iris(eye_img, state["iris"])
    M.flatten_materials(parts["olhos"], "eyes", image=eye_img)
    if "sobrancelhas" in parts:
        M.flatten_materials(parts["sobrancelhas"], "eyebrows_alpha", alpha=True)
    M.flatten_materials(parts["cilios"], "eyelashes_alpha", alpha=True)
    yield "corpo montado"
    yield from build_hair(rig)
    yield from build_outfit(rig)
    apply_materials(rig)


# Regiões (ossos) que a malha neutra não cobre: cabeça, pescoço, mãos e pés.
_BARE = ("head", "neck", "hand", "thumb", "index", "middle", "ring", "pinky", "foot", "ball")


def build_neutral(rig):
    """Macacão liso e opaco sobre o corpo, com a pele de baixo escondida. Fica até entrar uma roupa completa."""
    import bmesh
    M, garments, *_ = modules()
    remove(owned(rig, "neutra"))
    body_obj = owned(rig, "corpo")[0]
    names = {g.index: g.name for g in body_obj.vertex_groups}
    deform = {b.name for b in rig.data.bones if b.use_deform}
    bare = []
    for v in body_obj.data.vertices:
        weights = [(g.weight, names[g.group]) for g in v.groups if names.get(g.group) in deform]
        bare.append(bool(weights) and max(weights)[1].startswith(_BARE))
    o = body_obj.copy()
    o.data = body_obj.data.copy()
    collection().objects.link(o)
    for m in [m for m in o.modifiers if m.type != "ARMATURE"]:
        o.modifiers.remove(m)
    tag(o, rig, "neutra")
    o.name = f"{rig.name}_neutra"
    bm = bmesh.new()
    bm.from_mesh(o.data)
    source = bm.verts.layers.int.new("mb_origem")
    for v in bm.verts:
        v[source] = v.index
    drop = [f for f in bm.faces if all(bare[v.index] for v in f.verts)]
    rim = {v[source] for f in drop for v in f.verts}
    bmesh.ops.delete(bm, geom=drop, context="FACES")
    # Alisa por dentro da borda: tecido esticado, sem o relevo da pele.
    inner = [v for v in bm.verts if not v.is_boundary]
    for _ in range(14):
        bmesh.ops.smooth_vert(bm, verts=inner, factor=0.5, use_axis_x=True, use_axis_y=True, use_axis_z=True)
    bm.normal_update()
    moved = [(v, v.normal * (0.006 if not v.is_boundary else 0.002)) for v in bm.verts]
    for v, d in moved:
        v.co += d
    # A pele some sob a malha, menos nos dois anéis dos punhos, tornozelos e gola (ficam sem fresta). As bordas que as máscaras
    # de uma peça pronta abrem no corpo não têm essa folga.
    edge = {v for v in bm.verts if v[source] in rim}
    edge |= {e.other_vert(v) for v in edge for e in v.link_edges}
    covered = [False] * len(body_obj.data.vertices)
    for v in bm.verts:
        if v not in edge:
            covered[v[source]] = True
    bm.verts.layers.int.remove(source)
    bm.to_mesh(o.data)
    bm.free()
    o.data.materials.clear()
    o.data.materials.append(M.simple_material("neutra", color=(*linear((0.42, 0.45, 0.50)), 1.0), roughness=0.85, double_sided=True))
    for p in o.data.polygons:
        p.material_index, p.use_smooth = 0, True
    _set_covered(body_obj, covered)
    return o


def outfit_is_full(rig) -> bool:
    """Roupa que cobre o corpo inteiro (as de autoria). Peças prontas podem ser só uma parte: a malha neutra fica por baixo."""
    choice = state_of(rig)["roupa"]
    return bool(choice) and choice["modelo"] in OUTFITS and bool(owned(rig, "roupa")) \
        and any(m.name == "mb_coberto" for m in owned(rig, "corpo")[0].modifiers)


def ensure_dressed() -> None:
    """Rede de segurança antes de qualquer imagem: molde sem desenho e, sem roupa completa, a malha neutra no lugar."""
    for rig in rigs():
        veil(*[o for o in owned(rig) if str(o.get(ROLE)).startswith("molde_")])
        if not owned(rig, "corpo") or outfit_is_full(rig):
            continue
        neutral = owned(rig, "neutra")
        if not neutral or not neutral[0].data.polygons:
            build_neutral(rig)
        else:
            neutral[0].hide_set(False)
            neutral[0].display_type, neutral[0].hide_render = "TEXTURED", False


def _body(rig):
    _M, garments, *_ = modules()
    return garments.Body(owned(rig, "corpo")[0], rig)


def _hair_colors(rgb) -> dict:
    mix = lambda t, w: tuple(c + (w - c) * t for c in rgb)
    return {"root": tuple(c * 0.62 for c in rgb), "base": tuple(rgb), "tip": mix(0.3, 1.0), "streak": mix(0.5, 1.0)}


def mpfb_assets(kind: str) -> list[str]:
    M, *_ = modules()
    folder = M.DATA / kind
    return sorted(p.name for p in folder.iterdir() if (p / (p.name + ".mhclo")).is_file()) if folder.is_dir() else []


def build_hair(rig):
    M, _garments, hair, recipes, specs = modules()
    state = state_of(rig)
    remove(owned(rig, "cabelo"))
    choice = state["cabelo"]
    if not choice:
        return
    style, rgb = choice["estilo"], parse_color(choice["cor"]) if choice.get("cor") else None
    if style in HAIR:
        body = _body(rig)
        parts = {"eyes": owned(rig, "olhos")[0]}
        colors = _hair_colors(rgb) if rgb else specs.SPECS[HAIR[style]]["hair_colors"]
        yield "fios do cabelo"
        if HAIR[style] == "lucy":
            made, tie, axis = hair.lucy_hair(body, parts, colors, M.simple_material)
            mats = recipes.materials_for("lucy", body)
            piece = M.ornament(body, tie, axis, mats["ornament"])
            finish_piece(rig, piece, "ornamento", mats["ornament"], 512, "cabelo")
        else:
            made = hair.kael_hair(body, parts, colors, M.simple_material)
        for o in made:
            tag(o, rig, "cabelo")
    else:
        for o in owned(rig, "molde_cabelo"):
            copy = o.copy()
            copy.data = o.data.copy()
            collection().objects.link(copy)
            for key in [k for k in copy.keys() if k.upper().startswith("MPFB")]:
                del copy[key]
            copy.hide_set(False)
            copy.display_type, copy.hide_render = "TEXTURED", False
            tag(copy, rig, "cabelo")
            copy.name = "hair_" + style
            M.flatten_materials(copy, "hair_cards_alpha", alpha=True)
            if rgb:
                recolor_images(copy, rgb)
    yield "cabelo"


def _mold_clothes(rig, state: dict) -> None:
    """Peças prontas do pacote CC0 (roupa e cabelo) vestem o molde: só ele tem a malha inteira que o MPFB espera."""
    M, *_ = modules()
    from bl_ext.blender_org.mpfb.services.humanservice import HumanService
    h = mold(rig, "corpo")
    wanted = {}
    if state["roupa"] and state["roupa"]["modelo"] not in OUTFITS:
        wanted["molde_roupa"] = ("clothes", "Clothes", state["roupa"]["modelo"])
    if state["cabelo"] and state["cabelo"]["estilo"] not in HAIR:
        wanted["molde_cabelo"] = ("hair", "Hair", state["cabelo"]["estilo"])
    for role in ("molde_roupa", "molde_cabelo"):
        current = owned(rig, role)
        if current and (role not in wanted or current[0].get("mb_asset") != wanted[role][2]):
            for o in current:
                for m in [m for m in h.modifiers if m.type == "MASK" and m.name == o.get("mb_mascara")]:
                    h.modifiers.remove(m)
            remove(current)
            current = []
        if role in wanted and not current:
            kind, atype, asset = wanted[role]
            h.hide_set(False)
            masks = {m.name for m in h.modifiers}
            o = HumanService.add_mhclo_asset(M.asset(kind, asset), h, asset_type=atype, subdiv_levels=0, material_type="MAKESKIN")
            tag(o, rig, role)
            veil(o)
            o["mb_asset"] = asset
            o["mb_mascara"] = next((m.name for m in h.modifiers if m.name not in masks and m.type == "MASK"), "")


def finish_piece(rig, obj, name: str, material, size: int, role: str) -> None:
    """Peça da autoria: material procedural à vista; as texturas só são assadas ao exportar."""
    _M, garments, *_ = modules()
    garments.skin_attr(obj)
    obj.data.materials.clear()
    obj.data.materials.append(material)
    for p in obj.data.polygons:
        p.material_index = 0
        p.use_smooth = True
    obj["mb_assar"], obj["mb_nome"] = size, name
    tag(obj, rig, role)
    obj.name = name


def _sew(rig, steps, before: set):
    """Roda as etapas da roupa. As peças nascem como cópias do corpo (com as marcas dele) e sem material: enquanto são feitas
    ficam marcadas como obra e com um tecido opaco; interrompida no meio, a obra sai e a malha neutra continua no lugar."""
    done = False
    M, *_ = modules()
    cloth = bpy.data.materials.get("mb_tecido") or M.simple_material("mb_tecido", color=(0.12, 0.13, 0.15, 1.0), double_sided=True)
    try:
        while True:
            try:
                text = next(steps)
            except StopIteration as e:
                done = True
                return e.value
            for o in set(bpy.data.objects) - before:
                if o.type == "MESH":
                    tag(o, rig, "obra")
                    if not o.data.materials and o.display_type != "BOUNDS":
                        o.data.materials.append(cloth)
            yield text
    finally:
        if not done:
            remove(set(bpy.data.objects) - before)
            save_state(rig, {**state_of(rig), "roupa": None})


def build_outfit(rig):
    M, garments, _hair, recipes, _specs = modules()
    state = state_of(rig)
    remove(owned(rig, "roupa"))
    body_obj = owned(rig, "corpo")[0]
    build_neutral(rig)
    choice = state["roupa"]
    if not choice:
        return
    model = choice["modelo"]
    if model in OUTFITS:
        outfit = OUTFITS[model]
        # O sapato do pacote vira o pé da bota: a peça consome uma cópia.
        # Sem sapato (base feminina), a própria roupa faz a bota sobre o pé.
        parts = {"eyes": owned(rig, "olhos")[0]}
        if owned(rig, "molde_sapato"):
            shoes = owned(rig, "sapato")
            parts["clothes"] = shoes[0] if shoes else _copy(rig, "sapato")
            mold(rig, "sapato").hide_set(True)
        body = _body(rig)
        before = set(bpy.data.objects)
        body.make_collider()        # cópia do corpo para a simulação do tecido: não é desenhada
        veil(body.collider)
        mats = recipes.materials_for(outfit, body)
        yield "tecidos"
        result = yield from _sew(rig, garments.OUTFITS[outfit](body, parts, mats), before)
        pieces = {o for o, *_ in result["pieces"]}
        for obj, name, material, size in result["pieces"]:
            finish_piece(rig, obj, name, material, size, "roupa")
        if body.collider is not None:
            bpy.data.objects.remove(body.collider, do_unlink=True)
        remove(set(bpy.data.objects) - before - pieces)
        remove(o for o in owned(rig, "sapato") if o not in pieces)
        _set_covered(body_obj, result["covered"])
        remove(owned(rig, "neutra"))
    else:
        for o in owned(rig, "molde_roupa"):
            copy = o.copy()
            copy.data = o.data.copy()
            collection().objects.link(copy)
            for key in [k for k in copy.keys() if k.upper().startswith("MPFB")]:
                del copy[key]
            copy.hide_set(False)
            copy.display_type, copy.hide_render = "TEXTURED", False
            tag(copy, rig, "roupa")
            copy.name = model
            M.flatten_materials(copy, model)
    yield "roupa"


def _set_covered(body_obj, covered) -> None:
    """Esconde a pele sob a roupa com um modificador (a malha fica inteira; o exportador é que apaga)."""
    for m in [m for m in body_obj.modifiers if m.name == "mb_coberto"]:
        body_obj.modifiers.remove(m)
    group = body_obj.vertex_groups.get("mb_coberto")
    if group is not None:
        body_obj.vertex_groups.remove(group)
    me = body_obj.data
    if "mb_coberto" in me.attributes:
        me.attributes.remove(me.attributes["mb_coberto"])
    if covered is None:
        return
    attr = me.attributes.new("mb_coberto", "FLOAT", "POINT")
    attr.data.foreach_set("value", [1.0 if c else 0.0 for c in covered])
    visible = [False] * len(me.vertices)
    for p in me.polygons:
        if not all(covered[v] for v in p.vertices):
            for v in p.vertices:
                visible[v] = True
    group = body_obj.vertex_groups.new(name="mb_coberto")
    group.add([i for i, v in enumerate(visible) if not v], 1.0, "REPLACE")
    mod = body_obj.modifiers.new("mb_coberto", "MASK")
    mod.vertex_group, mod.invert_vertex_group = "mb_coberto", True


# ---------------------------------------------------------------------------------------------------------------- materiais
def recolor_images(obj, rgb) -> None:
    """Troca a cor das texturas do objeto mantendo o detalhe (luminância × cor), em cópias das imagens."""
    import numpy as np
    for slot in obj.material_slots:
        mat = slot.material = slot.material.copy()
        for n in mat.node_tree.nodes:
            if n.type != "TEX_IMAGE" or not n.image or n.image.colorspace_settings.name == "Non-Color":
                continue
            img = n.image.copy()
            a = np.empty(img.size[0] * img.size[1] * 4, np.float32)
            img.pixels.foreach_get(a)
            a = a.reshape(-1, 4)
            lum = a[:, :3] @ np.array([0.299, 0.587, 0.114], np.float32)
            seen = lum[a[:, 3] > 0.5]
            mid = max(0.05, float(np.median(seen if seen.size else lum)))
            a[:, :3] = np.clip(lum[:, None] / mid * np.array(rgb, np.float32), 0, 1)
            img.pixels.foreach_set(a.ravel())
            img.pack()
            n.image = img


def tint(obj, rgb, amount: float, roughness: float | None) -> None:
    if not obj.material_slots:
        obj.data.materials.append(bpy.data.materials.new(obj.name))
    if "mb_assar" not in obj and any(n.type == "TEX_IMAGE" for s in obj.material_slots if s.material.use_nodes for n in s.material.node_tree.nodes):
        if rgb is not None:
            recolor_images(obj, rgb)
        targets = []
    else:
        targets = obj.material_slots
    for slot in targets:
        mat = slot.material = slot.material.copy()
        mat.use_nodes = True
        nt = mat.node_tree
        bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
        base = bsdf.inputs["Base Color"]
        if rgb is not None and base.is_linked:
            mix = nt.nodes.get("mb_cor")
            if mix is None:
                mix = nt.nodes.new("ShaderNodeMix")
                mix.name, mix.data_type = "mb_cor", "RGBA"
                source = base.links[0].from_socket
                nt.links.new(source, mix.inputs[6])
                nt.links.new(mix.outputs[2], base)
            mix.inputs[0].default_value = amount
            mix.inputs[7].default_value = (*linear(rgb), 1.0)
        elif rgb is not None:
            base.default_value = (*linear(rgb), 1.0)
    if roughness is not None:
        for slot in obj.material_slots:
            for n in slot.material.node_tree.nodes:
                if n.type == "BSDF_PRINCIPLED":
                    n.inputs["Roughness"].default_value = roughness
            slot.material["mb_roughness"] = roughness


def apply_materials(rig) -> None:
    for name, m in state_of(rig)["materiais"].items():
        obj = next((o for o in owned(rig) if o.name.split(".")[0] == name), None)
        if obj is not None:
            tint(obj, parse_color(m["cor"]) if m.get("cor") else None, m.get("intensidade", 0.85), m.get("rugosidade"))
