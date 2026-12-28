"""Gera um avatar original (Lucy, Kael) no Blender sem interface, com o MPFB2.

    blender -b --python authoring/make_avatar.py -- --spec lucy --out models/cache/generated/lucy.glb
    blender -b --python authoring/make_avatar.py -- --spec lucy --outfit lucy_traje --out .../lucy_traje.glb

Etapas: corpo e rosto pelo MPFB2 (macros + alvos de forma; rig "game_engine")
com pele, olhos, sobrancelhas, cílios e sapato do pacote CC0 do MakeHuman →
roupas como malhas próprias (garments.py: cópias justas do corpo, tecido
simulado, sólidos com chanfro) → cabelo em cartões/tubos (hair.py) →
maquiagem leve e materiais procedurais assados em textura (shaders.py,
recipes.py: cor, normal e oclusão) → GLB com rig para o mb-avatar.

As especificações dos personagens (specs.py) são originais: nada de nomes,
logos, peças-assinatura ou silhueta de personagens existentes.
"""

from __future__ import annotations

import json
import math
import struct
import sys
from pathlib import Path

import bmesh
import bpy
from mathutils import Vector

from bl_ext.blender_org.mpfb.services.humanservice import HumanService
from bl_ext.blender_org.mpfb.services.locationservice import LocationService
from bl_ext.blender_org.mpfb.services.targetservice import TargetService

sys.path.insert(0, str(Path(__file__).resolve().parent))
sys.path.append(str(Path(__file__).resolve().parents[1] / "authoring"))  # face.py e shaders.py são os mesmos
import face  # noqa: E402
import garments  # noqa: E402
import hair  # noqa: E402
import recipes  # noqa: E402
import shaders  # noqa: E402
import specs  # noqa: E402

DATA = Path(LocationService.get_user_data())


def asset(kind: str, name: str, ext: str = ".mhclo") -> str:
    p = DATA / kind / name / (name + ext)
    if not p.is_file():
        raise FileNotFoundError(f"asset MPFB ausente: {p} (instale o makehuman_system_assets_cc0)")
    return str(p)


def clear_scene() -> None:
    for o in list(bpy.data.objects):
        bpy.data.objects.remove(o, do_unlink=True)


def find_image(mat) -> bpy.types.Image | None:
    if not mat or not mat.use_nodes:
        return None
    imgs = [n for n in mat.node_tree.nodes if n.type == "TEX_IMAGE" and n.image]
    for key in ("diffuse", "albedo", "base", "color"):
        for n in imgs:
            if key in (n.name + n.label + n.image.name).lower():
                return n.image
    return imgs[0].image if imgs else None


def simple_material(name: str, image=None, color=(0.8, 0.8, 0.8, 1.0), alpha: bool = False,
                    roughness: float = 0.6, normal_image=None, double_sided: bool = False) -> bpy.types.Material:
    """Material Principled simples, que o exportador glTF entende direto."""
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    nt = m.node_tree
    for n in list(nt.nodes):
        nt.nodes.remove(n)
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
    nt.links.new(bsdf.outputs["BSDF"], out.inputs["Surface"])
    bsdf.inputs["Roughness"].default_value = roughness
    bsdf.inputs["Base Color"].default_value = color
    m.use_backface_culling = not (alpha or double_sided)     # glTF doubleSided
    if image is not None:
        tex = nt.nodes.new("ShaderNodeTexImage")
        tex.image = image
        nt.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
        if alpha:
            nt.links.new(tex.outputs["Alpha"], bsdf.inputs["Alpha"])
            m.surface_render_method = "BLENDED"
    if normal_image is not None:
        nt_ = nt.nodes.new("ShaderNodeTexImage")
        nt_.image = normal_image
        normal_image.colorspace_settings.name = "Non-Color"
        nm = nt.nodes.new("ShaderNodeNormalMap")
        nt.links.new(nt_.outputs["Color"], nm.inputs["Color"])
        nt.links.new(nm.outputs["Normal"], bsdf.inputs["Normal"])
    return m


def flatten_materials(obj, prefix: str, alpha: bool = False, image=None) -> None:
    """Troca o material do MPFB por um Principled com a textura difusa dele."""
    mats = {}
    for i, slot in enumerate(obj.material_slots):
        img = image or find_image(slot.material)
        key = img.name if img else i
        if key not in mats:
            mats[key] = simple_material(prefix if not mats else f"{prefix}_{len(mats)}", img, alpha=alpha)
        slot.material = mats[key]


# ---------------------------------------------------------------------------
# Corpo
# ---------------------------------------------------------------------------
def make_human(spec: dict, outfit: str | None = None):
    h = HumanService.create_human(macro_detail_dict=spec["macros"], feet_on_ground=True)
    tv = dict(spec.get("targets", {}))
    tv.update(spec.get("outfit_targets", {}).get(outfit, {}))
    targets = [{"target": k, "value": v} for k, v in tv.items()]
    if targets:
        TargetService.bulk_load_targets(h, targets)
    bpy.context.view_layer.objects.active = h
    if h.data.shape_keys:
        TargetService.bake_targets(h)
    rig = HumanService.add_builtin_rig(h, "game_engine", import_weights=True)
    HumanService.set_character_skin(asset("skins", spec["skin"], ".mhmat"), h, skin_type="MAKESKIN")
    parts = {}
    for kind, atype, name in (("eyes", "Eyes", spec["eyes"]), ("eyebrows", "Eyebrows", spec["eyebrows"]),
                              ("eyelashes", "Eyelashes", "eyelashes01"), ("clothes", "Clothes", spec.get("shoes"))):
        if not name:     # sem sapato do MakeHuman (ex.: a bota feminina é feita sobre o pé do corpo)
            continue
        parts[kind] = HumanService.add_mhclo_asset(asset(kind, name), h, asset_type=atype, subdiv_levels=0,
                                                   material_type="MAKESKIN")
    return h, rig, parts


def sculpt(h, rig, opts: dict | None) -> None:
    """Retoques que os alvos do MPFB não dão: ``shoulder_drop`` baixa a linha
    pescoço→ombro (trapézio menor, ombro caído) e ``deltoid_in`` recolhe a face
    externa do ombro (o ajuste ao esqueleto do Skyrim fixa a junta do braço;
    a largura que sobra é a do deltoide). Em metros do Blender."""
    if not opts:
        return
    from mathutils import Vector
    if "linha_ombro" in opts:
        linha_ombro(h, rig, **opts["linha_ombro"])
    drop, din = opts.get("shoulder_drop", 0.0), opts.get("deltoid_in", 0.0)
    bh = lambda n: rig.matrix_world @ rig.data.bones[n].head_local
    S = bh("upperarm_l")
    xs, zs = abs(S.x), S.z
    zn = bh("neck_01").z
    xn = 0.055
    mw, inv = h.matrix_world, h.matrix_world.inverted()

    def sm(t):
        t = min(1.0, max(0.0, t))
        return t * t * (3 - 2 * t)
    for v in h.data.vertices:
        p = mw @ v.co
        ax = abs(p.x)
        if ax < xn * 0.8 or p.z < zs - 0.12 or p.z > zn + 0.04:
            continue
        wz = sm((p.z - (zs - 0.08)) / 0.08) * (1 - sm((p.z - zn) / 0.04))
        wx = sm((ax - xn) / (xs - xn))
        dz = -drop * wx * wz
        dx = -din * sm((ax - (xs - 0.01)) / 0.05) * sm((p.z - (zs - 0.1)) / 0.1)
        q = Vector((p.x + (dx if p.x > 0 else -dx), p.y, p.z + dz))
        v.co = inv @ q
    h.data.update()


def linha_ombro(h, rig, graus: float, desce: float, canto: float = 0.0) -> None:
    """Linha reta do pescoço à ponta do ombro, com trapézio baixo (o corpo do MPFB faz uma cúpula: cheia no meio e caída na
    ponta). ``graus``: inclinação; ``desce``: quanto a base do trapézio baixa; ``canto``: quanto a ponta passa da junta."""
    import numpy as np
    n = len(h.data.vertices)
    co = np.empty(n * 3)
    h.data.vertices.foreach_get("co", co)
    M = np.array(h.matrix_world)
    P = co.reshape(-1, 3) @ M[:3, :3].T + M[:3, 3]
    bh = lambda b: rig.matrix_world @ rig.data.bones[b].head_local
    xs, zs, zn = abs(bh("upperarm_l").x), bh("upperarm_l").z, bh("neck_01").z
    xn, xc = 0.058, xs + canto
    ax = np.abs(P[:, 0])
    perto = (P[:, 2] > zs - 0.20) & (P[:, 2] < zn + 0.06)
    # crista do ombro: o ponto mais alto em cada distância do meio
    grade = np.arange(xn, xs + 0.12, 0.006)
    crista = np.array([P[perto & (np.abs(ax - g) < 0.007), 2].max() for g in grade])
    crista = np.convolve(np.pad(crista, 2, mode="edge"), np.ones(5) / 5, mode="valid")
    reta = crista[0] - desce - math.tan(math.radians(graus)) * (np.minimum(grade, xc) - xn)
    sm = lambda t: (lambda u: u * u * (3 - 2 * u))(np.clip(t, 0.0, 1.0))
    dz = (reta - crista) * (1 - sm((grade - xc) / 0.045))       # depois da ponta, volta ao braço
    topo = np.interp(ax, grade, crista)
    d = np.interp(ax, grade, dz) * sm((ax - xn * 0.6) / (xn * 0.4)) * sm((P[:, 2] - (topo - 0.10)) / 0.085)
    P[:, 2] += np.where(perto, d, 0.0)
    h.data.vertices.foreach_set("co", ((P - M[:3, 3]) @ np.linalg.inv(M[:3, :3]).T).ravel())
    h.data.update()
    print("linha do ombro (mm):", " ".join(f"{1000 * g:.0f}:{1000 * v:+.0f}" for g, v in zip(grade[::3], dz[::3])))


def apply_masks(h) -> None:
    bpy.context.view_layer.objects.active = h
    if h.data.shape_keys:
        TargetService.bake_targets(h)
    for mod in list(h.modifiers):
        if mod.type == "MASK":
            bpy.ops.object.modifier_apply(modifier=mod.name)


def drop_cornea(eyes) -> None:
    """A casca de córnea do olho do MakeHuman é mapeada num disco transparente; sem alfa vira um "olho branco"."""
    me = eyes.data
    uv = me.uv_layers.active.data
    bm = bmesh.new()
    bm.from_mesh(me)
    bm.faces.ensure_lookup_table()
    kill = []
    for poly, f in zip(me.polygons, bm.faces):
        u = sum(uv[li].uv[0] for li in poly.loop_indices) / poly.loop_total
        v = sum(uv[li].uv[1] for li in poly.loop_indices) / poly.loop_total
        if u > 0.82 and v < 0.18:
            kill.append(f)
    bmesh.ops.delete(bm, geom=kill, context="FACES")
    bm.to_mesh(me)
    bm.free()


def face_skin(h, rosto: dict) -> None:
    """Material da pele com o rosto da referência projetado (precisa de ``face.fit`` antes). Serve na tela e para assar."""
    img = bpy.data.images.get(h.get("mb_pele", "")) or find_image(h.material_slots[0].material)
    ref = face.reference(rosto)
    gain, liso = face.tone(h, img, ref, rosto)

    def pele(c: shaders.Ctx):
        n = c.node("ShaderNodeTexImage", extension="EXTEND")
        n.image = ref
        c.link(c.vec(c.attr("ref_u"), c.attr("ref_v"), c.const(0.0)), n.inputs["Vector"])
        col = c.image(img).mix(c.rgb(liso), 0.3).mix(c.rgb(gain), 1.0, "MULTIPLY").mix(shaders.C(c, n.outputs["Color"]), c.attr("ref_w"))
        if h.data.attributes.get("mk_olho"):
            col = col.mix(c.rgb((0.035, 0.02, 0.03)), c.attr("mk_olho") * 0.8).mix(c.rgb((0.36, 0.06, 0.09)), c.attr("mk_boca") * 0.55, "MIX")
        return col.scale(rosto.get("ganho", 1.0)), None, 0.5, 0.0, 0.0
    h["mb_pele"] = img.name
    m = shaders.build_material("skin", pele)
    h.data.materials.clear()
    h.data.materials.append(m)
    for p in h.data.polygons:
        p.material_index = 0


def makeup(body: garments.Body, eyes_obj, mk: dict | None, size: int = 2048, rosto: dict | None = None):
    """Pele final: textura do MakeHuman + maquiagem leve (lábios, sombra, blush)
    pintada por máscaras de vértice e assada numa imagem só."""
    h = body.h
    skin_img = find_image(h.material_slots[0].material)
    if rosto:
        face_skin(h, rosto)
        shaders.bake_color_only(h, "skin", rosto.get("textura", size), simple_material)
        return
    if not mk:
        flatten_materials(h, "skin", image=skin_img)
        return
    head = hair.Head(body, eyes_obj)
    lips_g = h.vertex_groups.get("lips")
    lips = [0.0] * len(h.data.vertices)
    if lips_g is not None:
        for v in h.data.vertices:
            for g in v.groups:
                if g.group == lips_g.index:
                    lips[v.index] = g.weight
    eyes, blush = [], []
    for v in h.data.vertices:
        p = v.co
        de = min((p - head.eL).length, (p - head.eR).length)
        up = 1.0 if p.z > min(head.eL.z, head.eR.z) - 0.004 else 0.35
        eyes.append(max(0.0, 1 - max(0.0, de - 0.014) / 0.016) * up if p.y < head.eL.y + 0.01 else 0.0)
        cheek = min((p - Vector((s * 0.05, head.eL.y + 0.012, head.eye_z - 0.04))).length for s in (1, -1))
        blush.append(max(0.0, 1 - cheek / 0.03) ** 1.5)
    garments.set_attr(h, "mk_lips", lips)
    garments.set_attr(h, "mk_eyes", eyes)
    garments.set_attr(h, "mk_blush", blush)

    def r(c: shaders.Ctx):
        col = c.image(skin_img)
        col = col.mix(c.rgb(mk["blush"]), c.attr("mk_blush") * mk["blush_amount"])
        col = col.mix(c.rgb(mk["eyes"]), c.attr("mk_eyes") * mk["eyes_amount"])
        col = col.mix(c.rgb(mk["lips"]), c.attr("mk_lips") * mk["lips_amount"])
        if mk.get("gain", 1.0) != 1.0:     # a textura do MakeHuman é mais clara que as peles vanilla
            col = col.scale(mk["gain"])
        return col, None, 0.5, 0.0, 0.0
    m = shaders.build_material("skin_makeup_src", r)
    h.data.materials.clear()
    h.data.materials.append(m)
    for p in h.data.polygons:
        p.material_index = 0
    shaders.bake_color_only(h, "skin", size, simple_material)


def ornament(body: garments.Body, T: Vector, axis: Vector, mat) -> bpy.types.Object:
    """Prendedor do rabo de cavalo: anel prata + lua crescente com esmalte escuro, no lado esquerdo."""
    axis = axis.normalized()
    side = Vector((1, 0, 0))
    side = (side - axis * side.dot(axis)).normalized()
    up = axis.cross(side).normalized()
    ring = hair.tube([T - axis * 0.004, T + axis * 0.014], lambda t: 0.024, 24, "ornamento_anel", None, body.rig,
                     lambda t, p: [("head", 1.0)])
    # crescente: contorno de dois arcos, extrudado
    c0 = T + side * 0.03 + axis * 0.004
    outer = [c0 + (up * math.cos(a) + side * math.sin(a) * 0.55) * 0.026
             for a in [math.radians(-150 + 300 * k / 18) for k in range(19)]]
    inner = [c0 + side * 0.008 + (up * math.cos(a) + side * math.sin(a) * 0.4) * 0.018
             for a in [math.radians(150 - 300 * k / 18) for k in range(19)]]
    verts = outer + inner
    n = len(outer)
    faces = [(k, k + 1, 2 * n - 2 - k, 2 * n - 1 - k) for k in range(n - 1)]
    uvs = [(0.5 + (v - c0).dot(side) * 10, 0.5 + (v - c0).dot(up) * 10) for v in verts]
    cres = garments.new_rigged("ornamento_lua", verts, faces, uvs, [[("head", 1.0)]] * len(verts), body.rig)
    garments.edge_distance(cres)
    garments.solidify(cres, 0.005, rim_only=False, offset=0.0)
    garments.recalc(cres)
    garments.bevel(cres, 0.0012, 1)
    garments.edge_distance(ring)
    garments.set_attr(ring, "edge", 0.0)
    o = garments.join([ring, cres], "ornamento")
    return o


def finalize(pieces, body) -> list:
    """UV, material procedural e bake (com o avatar inteiro fazendo sombra)."""
    if body.collider is not None:
        bpy.data.objects.remove(body.collider, do_unlink=True)
        body.collider = None
    out = []
    for obj, name, mat, size in pieces:
        garments.skin_attr(obj)
        garments.smart_uv(obj)
        obj.data.materials.clear()
        obj.data.materials.append(mat)
        for p in obj.data.polygons:
            p.material_index = 0
            p.use_smooth = True
    for obj, name, mat, size in pieces:
        dbl = bool(obj.get("mb_double_sided"))
        ao = 0.3 if dbl or obj.get("mb_solta") else 0.6       # camadas soltas (saia, abas) se cruzam um pouco: AO forte vira mancha
        m = shaders.bake_object(obj, name, size, ao_strength=ao,
                                simple_material=lambda *a, **k: simple_material(*a, double_sided=dbl, **k))
        out.append(obj)
        print("MB_BAKED", name, size, len(obj.data.polygons))
    return out


def export_glb(path: Path, objs) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    bpy.ops.object.select_all(action="DESELECT")
    for o in objs:
        o.select_set(True)
    bpy.ops.export_scene.gltf(filepath=str(path), export_format="GLB", use_selection=True,
                              export_apply=True, export_skins=True, export_morph=False,
                              export_animations=False, export_yup=True, export_materials="EXPORT",
                              export_image_format="AUTO", export_attributes=False)


CREDITS = {
    "authors": ["ModBridge (gerado por tools/mb-avatar/authoring)"],
    "copyrightInformation": "Gerado com MPFB2; corpo, pele, olhos, sobrancelhas, cílios e malha do sapato do pacote "
                            "makehuman_system_assets (CC0 1.0); roupas, cabelo, maquiagem e texturas de tecido/couro "
                            "gerados por script.",
    "licenseUrl": "https://creativecommons.org/publicdomain/zero/1.0/",
    "allowRedistribution": True,
    "modification": "allowModificationRedistribution",
    "creditNotation": "unnecessary",
    "commercialUsage": "corporation",
}


def stamp_credits(path: Path, name: str, spec: dict, extra: dict | None = None) -> None:
    """Grava os créditos em asset.extras do GLB (o mb-avatar copia para o manifesto). ``extra`` troca campos
    (ex.: um personagem com malhas de outra origem)."""
    credits = {**CREDITS, **(extra or {})}
    if spec.get("rosto"):
        credits["copyrightInformation"] += " Rosto a partir de uma imagem de referência gerada por IA (Z-Image-Turbo, Apache 2.0); não retrata uma pessoa real."
    data = bytearray(path.read_bytes())
    jlen = struct.unpack_from("<I", data, 12)[0]
    j = json.loads(bytes(data[20:20 + jlen]))
    assets = [f"skins/{spec['skin']}", f"eyes/{spec['eyes']}", f"eyes/materials/{spec['eye_color']}",
              *([] if spec.get("rosto") else [f"eyebrows/{spec['eyebrows']}"]), "eyelashes/eyelashes01"]
    if spec.get("shoes"):
        assets.append(f"clothes/{spec['shoes']}")
    j.setdefault("asset", {})["extras"] = {"name": name, **credits, "mpfb_assets": assets}
    j["asset"]["copyright"] = credits["copyrightInformation"]
    raw = json.dumps(j, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    raw += b" " * (-len(raw) % 4)
    rest = data[20 + jlen:]
    out = bytearray(b"glTF") + struct.pack("<II", 2, 12 + 8 + len(raw) + len(rest))
    out += struct.pack("<I4s", len(raw), b"JSON") + raw + rest
    path.write_bytes(bytes(out))


def main(argv: list[str]) -> None:
    import argparse
    ap = argparse.ArgumentParser()
    ap.add_argument("--spec", required=True)
    ap.add_argument("--outfit", help="roupa (padrão: a da especificação)")
    ap.add_argument("--out", required=True)
    ap.add_argument("--blend", help="salva também o .blend (para inspecionar)")
    ap.add_argument("--nu", action="store_true", help="só o corpo, sem roupa nem cabelo (para medir proporções)")
    a = ap.parse_args(argv)
    spec = specs.SPECS[a.spec]
    outfit = a.outfit or spec["outfit"]
    clear_scene()
    h, rig, parts = make_human(spec, outfit)
    apply_masks(h)
    sculpt(h, rig, spec.get("sculpt"))
    face.fit(h, parts, spec.get("rosto"))
    if spec.get("cabeca"):
        import cidade
        hobjs = hair.kael_hair(garments.Body(h, rig), parts, spec["hair_colors"], simple_material)
        cidade.cabeca(h, rig, parts, spec["cabeca"], hobjs)
    drop_cornea(parts["eyes"])
    eye_png = DATA / "eyes" / "materials" / f"{spec['eye_color']}_eye.png"
    eye_img = bpy.data.images.load(str(eye_png)) if eye_png.is_file() else None
    if eye_img is not None and "iris" in spec:
        eye_img = face.iris(eye_img, spec["iris"])
    flatten_materials(parts["eyes"], "eyes", image=eye_img)
    if spec.get("rosto"):                                   # as sobrancelhas vêm pintadas na pele da referência
        bpy.data.objects.remove(parts.pop("eyebrows"))
    else:
        flatten_materials(parts["eyebrows"], "eyebrows_alpha", alpha=True)
    flatten_materials(parts["eyelashes"], "eyelashes_alpha", alpha=True)

    body = garments.Body(h, rig)
    if a.nu:
        makeup(body, parts["eyes"], spec.get("makeup"), rosto=spec.get("rosto"))
        export_glb(Path(a.out), [rig, h, *(parts[k] for k in ("eyes", "eyebrows", "eyelashes") if k in parts)])
        print("MB_AVATAR_OK", a.out)
        return
    mats = recipes.materials_for(outfit, body)
    res = garments.run(garments.OUTFITS[outfit](body, parts, mats))
    objs = [rig, h, *(parts[k] for k in ("eyes", "eyebrows", "eyelashes") if k in parts)]
    pieces = list(res["pieces"])
    objs += list(res.get("luzes", []))
    if a.spec in ("lucy", "iris"):
        hobjs, T, axis = hair.lucy_hair(body, parts, spec["hair_colors"], simple_material)
        pieces.append((ornament(body, T, axis, mats["ornament"]), "ornamento", mats["ornament"], 512))
    elif not spec.get("cabeca"):
        hobjs = hair.kael_hair(body, parts, spec["hair_colors"], simple_material)
    objs += hobjs
    garments.delete_body_faces(body, res["covered"])     # depois de tudo que copia faces do corpo
    makeup(body, parts["eyes"], spec.get("makeup"), rosto=spec.get("rosto"))
    objs += finalize(pieces, body)
    if a.blend:
        bpy.ops.wm.save_as_mainfile(filepath=a.blend)
    export_glb(Path(a.out), objs)
    stamp_credits(Path(a.out), outfit.replace("_", " ").title(), spec)
    print("MB_AVATAR_OK", a.out)


if __name__ == "__main__":
    main(sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else [])
