"""Pipeline: glTF/VRM → esqueleto vanilla → pesos do corpo vanilla → .nif.

Saída (raiz = pasta ``Data`` do jogo, em ``modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/dist/avatar/``):

    meshes\\modbridge\\avatar\\<nome>\\<nome>.nif
    textures\\modbridge\\avatar\\<nome>\\*.dds
    mb-avatar\\<nome>.json        manifesto (arquivos, relatório do ajuste, licença)
    mb-avatar\\<nome>.esp.toml    trecho para modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/esp/ModBridge.esp.toml
"""

from __future__ import annotations

import json
import re
from dataclasses import asdict, dataclass, field
from pathlib import Path

from . import bsa, cloth, fit, gltf, mouth, nif, rig, skyrim, subdivide, textures, transfer
from . import vmath as V
from .skeleton import DEFORM_BONES, Skeleton

VERTEX_FLAGS = nif.VA_VERTEX | nif.VA_UV | nif.VA_NORMAL | nif.VA_TANGENT | nif.VA_SKINNED
SHADER_FLAGS1 = (nif.SLSF1_ZBUFFER_TEST | nif.SLSF1_CAST_SHADOWS | nif.SLSF1_RECEIVE_SHADOWS
                 | nif.SLSF1_SKINNED | nif.SLSF1_SPECULAR)
SHADER_FLAGS2 = nif.SLSF2_ZBUFFER_WRITE | nif.SLSF2_ENVMAP_LIGHT_FADE
NODE_FLAGS = 0x8000E   # igual aos corpos vanilla
MAX_BONES_PER_SHAPE = 80
# Pele: as peles vanilla (SkinTint) usam brilho 30 e especular 3 modulado por um mapa _S quase
# preto (~0,02): na prática ~0,06. Com 0,5 uniforme a pele estourava no sol direto.
SKIN_GLOSS = 30.0
SKIN_SPECULAR = 0.12


# Roupa/cabelo sem ``--material``: brilho 20, especular 0,5 (vezes o alfa 40/255 do mapa normal: ~0,08).
# Referência vanilla (especular x média do alfa do _n.dds, lidos da instalação): túnica de monge 1,0 x 6/255
# = 0,02 (brilho 20); roupa fina 1,0 x 10/255 = 0,04 (80); ferreiro 0,7 x 13/255 = 0,04 (40); Nightingale
# 1,0 x 27/255 = 0,11 (80); cabelo vanilla 0,9 x 21/255 = 0,07 (brilho 10), com difusa média ~100/255.
CLOTH_GLOSS = 20.0
CLOTH_SPECULAR = 0.5
SPEC_ALPHA = 40       # alfa do mapa normal (máscara especular do Skyrim) fora do friso


@dataclass
class MaterialLook:
    """``--material PADRAO=brilho,especular[,friso][,difusa]``: shader de um material (trecho do nome)."""
    pattern: str
    gloss: float
    specular: float
    trim_mask: bool = False     # máscara especular do friso: alfa do mapa normal sobe onde a difusa é clara
    diffuse: float = 1.0        # multiplica a cor difusa (ex.: 0,75 escurece o cabelo claro)

    @staticmethod
    def parse(item: str) -> "MaterialLook":
        pat, _, rest = item.partition("=")
        f = [x.strip() for x in rest.split(",")]
        if len(f) < 2 or not pat:
            raise ValueError(f"--material {item!r}: use PADRAO=brilho,especular[,friso][,difusa]")
        trim = "friso" in f[2:]
        nums = [x for x in f[2:] if x and x != "friso"]
        return MaterialLook(pat, float(f[0]), float(f[1]), trim, float(nums[0]) if nums else 1.0)


def material_look(looks: list[MaterialLook], name: str) -> MaterialLook | None:
    return next((m for m in looks if m.pattern in (name or "")), None)


def is_skin(material: str) -> bool:
    return material.lower().split("_")[0] in ("skin", "body", "face")


HEAD_SLOTS = frozenset({30, 31})
BODY_SLOTS = frozenset({32, 33, 37})


@dataclass
class Options:
    name: str
    sex: str = "female"
    exclude_meshes: set[str] = field(default_factory=set)
    exclude_bones: set[str] = field(default_factory=set)
    recolor: dict[str, tuple[int, int, int]] = field(default_factory=dict)   # material → cor (RGB 0–255)
    max_texture: int = 1024
    use_vanilla_weights: bool = True
    flip_normal_green: bool = True
    humanoid_map: dict[str, str] | None = None
    near: float = 1.5
    far: float = 5.0
    target_tris: int = 50000      # total do avatar depois da subdivisão (0 = não subdividir)
    min_edge: float = 0.6         # não divide arestas menores (unidades do jogo; ~0,85 cm)
    own_weights: list[str] = field(default_factory=list)   # materiais (trecho do nome) só com os pesos do avatar
    form_id: int | None = None    # primeiro FormID do ESP (ARMO); os 2 seguintes são os ARMA (padrão 0x820)
    # saia/abas nos ossos de saia vanilla: material (trecho do nome) → (colunas "FBLR", tipo "saia"/"abas")
    skirt: dict[str, tuple[str, str]] = field(default_factory=dict)
    torso_uniform: bool = False   # ver fit.fit: tronco com uma escala vertical só
    shoulders: float = 1.0        # ver fit.fit: largura dos ombros
    slim: float = 1.0             # ver fit.fit: espessura do corpo
    head_scale: float = 1.0       # ver fit.fit: tamanho da cabeça (com o cabelo)
    skin_gloss: float = 30.0      # material "skin": ver SKIN_GLOSS/SKIN_SPECULAR
    skin_specular: float = 0.12
    mouth: str = ""               # material (trecho do nome) da pele do rosto: boca que mexe com a voz (mouth.py)
    materials: list = field(default_factory=list)   # [MaterialLook]: o primeiro que casa com o nome vale


@dataclass
class ShapeInfo:
    name: str
    vertices: int
    triangles: int
    bones: list[str]
    slots: dict[int, int]
    diffuse: str
    normal: str
    alpha: str


@dataclass
class Result:
    nif_path: Path                 # principal (tudo junto)
    nif_paths: list[Path]          # principal + variantes _cabeca/_corpo
    files: list[Path]
    shapes: list[ShapeInfo]
    fit: fit.FitReport
    weights: transfer.TransferStats
    manifest_path: Path
    toml_path: Path
    subdivision: dict = field(default_factory=dict)


def safe_name(s: str) -> str:
    s = re.sub(r"[^A-Za-z0-9_]+", "_", s).strip("_").lower()
    return s or "x"


def _tangents(P, N, UV, tris):
    """Tangente/bitangente por vértice. Convenção Bethesda (conferida nos
    vanilla): o campo "tangent" guarda dP/dv e o "bitangent" guarda dP/du."""
    du = [(0.0, 0.0, 0.0)] * len(P)
    dv = [(0.0, 0.0, 0.0)] * len(P)
    for a, b, c in tris:
        e1, e2 = V.sub(P[b], P[a]), V.sub(P[c], P[a])
        u1, v1 = UV[b][0] - UV[a][0], UV[b][1] - UV[a][1]
        u2, v2 = UV[c][0] - UV[a][0], UV[c][1] - UV[a][1]
        r = u1 * v2 - u2 * v1
        if abs(r) < 1e-12:
            continue
        r = 1.0 / r
        T = V.scale(V.sub(V.scale(e1, v2), V.scale(e2, v1)), r)
        B = V.scale(V.sub(V.scale(e2, u1), V.scale(e1, u2)), r)
        for i in (a, b, c):
            du[i] = V.add(du[i], T)
            dv[i] = V.add(dv[i], B)
    tan, bit = [], []
    for n, u, v in zip(N, du, dv):
        u = V.normalize(V.sub(u, V.scale(n, V.dot(n, u))))
        if V.length(u) < 0.5:
            u = V.normalize(V.cross(n, (0.0, 0.0, 1.0))) if abs(n[2]) < 0.9 else (1.0, 0.0, 0.0)
        v = V.normalize(V.sub(v, V.scale(n, V.dot(n, v))))
        if V.length(v) < 0.5:
            v = V.normalize(V.cross(n, u))
        tan.append(v)   # campo "tangent" = dP/dv
        bit.append(u)   # campo "bitangent" = dP/du
    return tan, bit


def _half(x: float) -> float:
    import struct
    return struct.unpack("<e", struct.pack("<e", x))[0]


def _quantize_weights(ws: list[tuple[int, float]]) -> list[tuple[int, float]]:
    """4 pesos em meia precisão somando 1 (o resto vai para o maior)."""
    ws = sorted(ws, key=lambda x: -x[1])[:4]
    q = [(b, _half(w)) for b, w in ws]
    if q:
        diff = 1.0 - sum(w for _, w in q)
        q[0] = (q[0][0], _half(q[0][1] + diff))
    return [(b, w) for b, w in q if w > 0]


def load_game(sex: str) -> tuple[Skeleton, transfer.VanillaBody, list[str]]:
    d = skyrim.data_dir()
    with bsa.ArchiveSet(d, skyrim.MESH_ARCHIVES, use_loose=False) as arc:
        skp = skyrim.SKELETON_FEMALE if sex == "female" else skyrim.SKELETON_MALE
        sk = Skeleton.from_nif(nif.NifFile.parse(arc.read(skp)))
        body = transfer.VanillaBody.from_nifs([nif.NifFile.parse(arc.read(p)) for p in skyrim.BODY_PARTS[sex]])
    return sk, body, [skp] + skyrim.BODY_PARTS[sex]


def build(src: Path, out_root: Path, opt: Options) -> Result:
    name = safe_name(opt.name)
    sk, body, vanilla_used = load_game(opt.sex)
    av = gltf.load(src, opt.humanoid_map)
    fitted, rep = fit.fit(av, sk, opt.exclude_meshes, opt.exclude_bones, opt.torso_uniform,
                          opt.head_scale, opt.slim, opt.shoulders)
    available = {b for b in DEFORM_BONES if sk.has(b)}
    stats = transfer.TransferStats()

    mesh_rel = Path("meshes") / "modbridge" / "avatar" / name
    tex_rel = Path("textures") / "modbridge" / "avatar" / name
    files: list[Path] = []

    # Agrupa primitivas por material.
    groups: dict[int | None, list[fit.FittedPrimitive]] = {}
    for fp in fitted:
        groups.setdefault(av.primitives[fp.index].material, []).append(fp)

    shape_infos: list[ShapeInfo] = []
    shape_specs = []
    skirt_kinds: list[tuple[str, str]] = []
    skirt_pts: list = []
    cap_pts: list = []
    written_tex: dict[tuple, str] = {}
    mouth_shapes: list[tuple[str, list[str]]] = []
    hidden_shapes: set[str] = set()

    def tex(key: tuple, fname: str, data_fn) -> str:
        if key not in written_tex:
            p = out_root / tex_rel / fname
            textures.write(p, data_fn())
            files.append(p)
            written_tex[key] = "textures\\" + "\\".join((tex_rel / fname).parts[1:])
        return written_tex[key]

    # Junta as primitivas de cada material numa malha e subdivide tudo junto
    # (orçamento global de triângulos; ver subdivide.py).
    meshes: list[tuple[int | None, gltf.Material, subdivide.Mesh]] = []
    for mi, fps in groups.items():
        mat = av.materials[mi] if mi is not None else gltf.Material(name="default")
        sm = subdivide.Mesh([], [], [], [], [], [])
        mat_hair = "hair" in mat.name.lower()
        for fp in fps:
            base = len(sm.P)
            pr = av.primitives[fp.index]
            sm.P += fp.positions
            sm.N += fp.normals
            sm.UV += pr.uvs
            sm.W += fp.humanoid_weights
            sm.T += [(a + base, b + base, c + base) for a, b, c in fp.triangles]
            # cabelo por triângulo (malha ou material com "hair" no nome)
            sm.tri_tag += [mat_hair or "hair" in pr.mesh_name.lower()] * len(fp.triangles)
        if sm.T:
            meshes.append((mi, mat, sm))
    subdiv_info = subdivide.refine([m for _, _, m in meshes], opt.target_tris, opt.min_edge) \
        if opt.target_tris > 0 else {}

    # A parte justa da saia/abas copia os pesos FINAIS da superfície do corpo mais próxima do próprio avatar:
    # a pele e as peças justas que são cópia dela (corpete, calça, botas; sob elas a pele é removida). Ficam de
    # fora o que não segue o corpo assim (cabelo, luvas — a mão pende ao lado da saia —, acessórios, olhos).
    def body_like(name: str) -> bool:
        n = name.lower()
        return is_skin(name) or not any(k in n for k in ("hair", "luva", "glove", "acessor", "ornament", "eye",
                                                           "brow", "lash", "cabelo"))
    # Boca: linha dos lábios na malha já subdividida; dentes e desenhos entram como formas a mais (pesos prontos).
    mouth_rig = None
    fixed: dict[int, tuple[str, bool]] = {}      # id(malha) → (osso único, nasce escondida)
    if opt.mouth:
        face = next(((m, s) for _, m, s in meshes if opt.mouth in m.name), None)
        if face is None:
            raise ValueError(f"--boca: nenhum material com '{opt.mouth}' no nome")
        mouth.register(sk)
        fm, fs = face
        mouth_rig = mouth.analyze(fs.P, fs.T)
        inside = mouth.split_inside(av, mouth_rig, fs)
        if inside:
            meshes.append((None, *inside))
        for em, sm, bone, hidden in mouth.extras(av, fm, mouth_rig, fs.P, fs.N, fs.UV):
            fixed[id(sm)] = (bone, hidden)
            meshes.append((None, em, sm))
    is_skirt_mat = lambda name: any(k and k in name for k in opt.skirt)
    meshes.sort(key=lambda m: (is_skirt_mat(m[1].name), not is_skin(m[1].name)))
    skin_ref = transfer.VanillaBody()

    def skin_weights_at(p):
        near = skin_ref.nearest(p, 6, 8.0) or skin_ref.nearest(p, 6, 25.0)
        if not near:
            return []
        acc: dict[str, float] = {}
        for d, i in near:
            w = 1.0 / (d + 0.5)
            for b, x in skin_ref.weights[i]:
                acc[b] = acc.get(b, 0.0) + w * x
        t = sum(acc.values()) or 1.0
        return [(b, x / t) for b, x in acc.items()]

    for mi, mat, sm in meshes:
        P, N, UV, HW, T, hair_tri = sm.P, sm.N, sm.UV, sm.W, sm.T, sm.tri_tag
        if len(P) > 65535:
            raise ValueError(f"material {mat.name}: {len(P)} vértices (máx. 65535 por forma)")
        own = any(k and k in mat.name for k in opt.own_weights)
        if id(sm) in fixed:
            W = [[(fixed[id(sm)][0], 1.0)] for _ in P]
        else:
            W = transfer.transfer(HW, P, body, available, opt.near, opt.far, stats, opt.use_vanilla_weights and not own)
        is_inside = mouth_rig is not None and mat.name == "boca_dentro"
        has_mouth = mouth_rig is not None and (id(sm) in fixed or is_inside or sm is fs)
        if is_inside or (mouth_rig is not None and sm is fs):
            W = mouth.weights(mouth_rig, P, W, mouth_rig.inside if is_inside else None)
        sk_key = next((k for k in opt.skirt if k and k in mat.name), None)
        if sk_key is not None:
            cols, kind = opt.skirt[sk_key]
            if skin_ref.points:
                Wb = [skin_weights_at(p) for p in P]
            else:
                Wb = transfer.transfer(HW, P, body, available, opt.near, 8.0, None, opt.use_vanilla_weights)
            W = cloth.skirt_weights(P, Wb, sk, cols, tris=T, **cloth.WEIGHTS.get(kind, {}))
            skirt_kinds.append((cols, kind))
            skirt_pts += list(P)
        else:
            for p, ws in zip(P, W):
                d = max(ws, key=lambda x: x[1])[0] if ws else ""
                if d in cloth.CAPSULE_BONES and "hair" not in mat.name.lower():
                    cap_pts.append((p, d))
        if opt.skirt and body_like(mat.name) and sk_key is None and id(sm) not in fixed:
            skin_ref.points += list(P)
            skin_ref.weights += [list(ws) for ws in W]
            skin_ref._build()
        tan, bit = _tangents(P, N, UV, T)

        # A forma do rosto (e os dentes de baixo) traz sempre os cinco ossos da boca, depois do da cabeça.
        moves = has_mouth and any(mouth.SEP in b for ws in W for b, _ in ws)
        used = sorted({b for ws in W for b, _ in ws} | ({mouth.HEAD, *mouth.PSEUDO} if moves else set()), key=sk.order.index)
        if len(used) > MAX_BONES_PER_SHAPE:
            raise ValueError(f"material {mat.name}: {len(used)} ossos (máx. {MAX_BONES_PER_SHAPE})")
        bidx = {b: i for i, b in enumerate(used)}
        qw = [_quantize_weights([(bidx[b], w) for b, w in ws]) for ws in W]

        verts = []
        for k in range(len(P)):
            ws = qw[k] + [(0, 0.0)] * (4 - len(qw[k]))
            verts.append(nif.Vertex(
                pos=P[k], bitangent_x=bit[k][0], uv=UV[k],
                normal=nif.pack_normal(N[k]), bitangent_y=nif.pack_normal(bit[k])[1],
                tangent=nif.pack_normal(tan[k]), bitangent_z=nif.pack_normal(bit[k])[2],
                weights=tuple(w for _, w in ws), bones=tuple(b for b, _ in ws)))

        # Partições por slot de corpo (o jogo esconde a partição cujo slot está
        # coberto por outra armadura vestida).
        def tri_slot(t, hair: bool) -> int:
            if hair:
                return rig.SLOT_HAIR
            votes: dict[int, float] = {}
            for i in t:
                for b, w in W[i]:
                    s = rig.slot_for_bone(b)
                    votes[s] = votes.get(s, 0.0) + w
            return max(votes, key=votes.get)

        by_slot: dict[int, list] = {}
        for t, hair in zip(T, hair_tri):
            by_slot.setdefault(tri_slot(t, hair), []).append(t)
        slots = sorted(by_slot)

        # Texturas
        tint = mat.base_color
        look = material_look(opt.materials, mat.name)
        if look is not None and look.diffuse != 1.0:
            tint = (*(min(1.0, c * look.diffuse) for c in tint[:3]), tint[3])
        rc = opt.recolor.get(mat.name)
        own = mat.base_texture is None or tuple(tint) != (1.0, 1.0, 1.0, 1.0) or rc is not None
        dname = f"{safe_name(mat.name)}_d.dds" if own else f"{safe_name(av.images[mat.base_texture].name)}.dds"
        dpath = tex(("d", mat.base_texture, tuple(tint), rc, mat.name if own else None), dname,
                    lambda: textures.convert(av.images[mat.base_texture].data if mat.base_texture is not None else None,
                                             opt.max_texture, tint, recolor=rc))
        if look is not None and look.trim_mask and mat.base_texture is not None:
            # máscara do friso: o alfa do mapa normal (especular) segue a difusa clara (friso, pesponto)
            nname = f"{safe_name(mat.name)}_n.dds"
            npath = tex(("n", mat.normal_texture, "friso", mat.name), nname,
                        lambda: textures.convert(av.images[mat.normal_texture].data if mat.normal_texture is not None else None,
                                                 opt.max_texture, normal=True, flip_green=opt.flip_normal_green,
                                                 spec_alpha=SPEC_ALPHA, spec_mask=av.images[mat.base_texture].data))
        else:
            npath = tex(("n", mat.normal_texture), f"{safe_name(av.images[mat.normal_texture].name)}_n.dds" if mat.normal_texture is not None else "flat_n.dds",
                        lambda: textures.convert(av.images[mat.normal_texture].data if mat.normal_texture is not None else None,
                                                 opt.max_texture, normal=True, flip_green=opt.flip_normal_green,
                                                 spec_alpha=SPEC_ALPHA))
        if fixed.get(id(sm), ("", False))[1]:
            hidden_shapes.add(mat.name)
        if moves:
            mouth_shapes.append((mat.name, used))
        shape_specs.append((mat, verts, by_slot, slots, used, qw, dpath, npath))
        shape_infos.append(ShapeInfo(mat.name or f"material{mi}", len(verts), len(T), [mouth.bone_name(b) for b in used],
                                     {s: len(by_slot[s]) for s in slots}, dpath, npath, mat.alpha_mode))

    # Três variantes: tudo junto (principal) e dividido em cabeça+cabelo / corpo
    # (alternativa para o teste em jogo, ver SPIKE.md).
    variants = {name: None, f"{name}_cabeca": HEAD_SLOTS, f"{name}_corpo": BODY_SLOTS}
    nif_paths: dict[str, Path] = {}
    for vname, flt in variants.items():
        blob = assemble_nif(vname, shape_specs, sk, opt.sex, flt, (opt.skin_gloss, opt.skin_specular),
                            opt.materials, hidden_shapes)
        if blob is None:
            continue
        p = out_root / mesh_rel / f"{vname}.nif"
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_bytes(blob)
        nif_paths[vname] = p
    nif_path = nif_paths[name]
    files[:0] = list(nif_paths.values())

    # Manifesto e trecho do ESP
    meta_dir = out_root / "mb-avatar"
    meta_dir.mkdir(parents=True, exist_ok=True)
    rel = {v: "\\".join((mesh_rel / f"{v}.nif").parts[1:]) for v in nif_paths}   # relativo a meshes\
    slots_all = sorted({s for si in shape_infos for s in si.slots})
    manifest = {
        "nome": name,
        "fonte": str(src.name),
        "sexo_do_esqueleto": opt.sex,
        "vanilla_lidos": vanilla_used,
        "modelo_meta": {k: av.meta.get(k) for k in ("name", "authors", "copyrightInformation", "licenseUrl",
                                                     "allowRedistribution", "modification", "creditNotation",
                                                     "commercialUsage", "avatarPermission")},
        "arquivos": [str(p.relative_to(out_root)).replace("/", "\\") for p in files],
        "nif_relativo_a_meshes": rel,
        "slots": slots_all,
        "formas": [asdict(s) for s in shape_infos],
        "ajuste": asdict(rep),
        "pesos": asdict(stats),
        "subdivisao": subdiv_info,
    }
    if skirt_kinds:
        cols = "".join(c for c in "FBLR" if any(c in k[0] for k in skirt_kinds))
        kind = skirt_kinds[0][1]
        radius = cloth.column_radius(skirt_pts, sk, cols, cloth.PRESETS.get(kind, cloth.PRESETS["saia"])[4])
        doc = cloth.physics_doc(name, opt.sex, cols, kind, cloth.capsules(cap_pts, sk), radius)
        ph = out_root / mesh_rel / f"{name}.physics.json"
        ph.write_text(json.dumps(doc, ensure_ascii=False, indent=2), encoding="utf-8")
        files.append(ph)
        manifest["fisica"] = "\\".join((mesh_rel / f"{name}.physics.json").parts[1:])
    if mouth_rig is not None:
        mp = out_root / mesh_rel / f"{name}.mouth.json"
        mp.write_text(json.dumps(mouth.document(name, mouth_rig, sk, mouth_shapes), ensure_ascii=False, indent=1), encoding="utf-8")
        files.append(mp)
        manifest["boca"] = "\\".join((mesh_rel / f"{name}.mouth.json").parts[1:])
        manifest["arquivos"].append(str(mp.relative_to(out_root)).replace("/", "\\"))
    manifest_path = meta_dir / f"{name}.json"
    manifest_path.write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding="utf-8")
    toml_path = meta_dir / f"{name}.esp.toml"
    toml_path.write_text(esp_snippet(name, rel, slots_all, opt.sex, form_id=opt.form_id), encoding="utf-8")
    files += [manifest_path, toml_path]
    return Result(nif_path, list(nif_paths.values()), files, shape_infos, rep, stats, manifest_path, toml_path, subdiv_info)


def assemble_nif(vname: str, shape_specs, sk: Skeleton, sex: str, slot_filter=None,
                 skin_shader: tuple[float, float] = (30.0, 0.12), looks: list | None = None,
                 hidden: set[str] = frozenset()) -> bytes | None:
    """Monta o .nif. ``slot_filter``: só as partições desses slots (None = todas)."""
    specs = []
    for mat, verts, by_slot, slots, used, qw, dpath, npath in shape_specs:
        keep = [s for s in slots if slot_filter is None or s in slot_filter]
        if keep:
            specs.append((mat, verts, by_slot, keep, used, qw, dpath, npath))
    if not specs:
        return None
    n = nif.NifFile(author="ModBridge mb-avatar", export_script=f"mb-avatar {sex}")
    root = nif.NiNode(name=f"{vname}.nif", flags=NODE_FLAGS)
    n.add(root)
    # Nós dos ossos (filhos diretos da raiz, com a transformação de mundo do
    # esqueleto vanilla, como nos corpos vanilla).
    all_bones = sorted({b for spec in specs for b in spec[4]}, key=sk.order.index)
    bone_block: dict[str, int] = {}
    for b in all_bones:
        X = sk.world[b]
        bone_block[b] = n.add(nif.NiNode(name=mouth.bone_name(b), flags=NODE_FLAGS, translation=X.t, rotation=X.R, scale=X.s))
        root.children.append(bone_block[b])

    desc = nif.make_vertex_desc(VERTEX_FLAGS)
    for mat, verts, by_slot, slots, used, qw, dpath, npath in specs:
        shape = nif.BSTriShape(name=mat.name or "avatar", flags=NODE_FLAGS | (1 if mat.name in hidden else 0), vertex_desc=desc)
        si = n.add(shape)
        root.children.append(si)
        inst = nif.BSDismemberSkinInstance(skeleton_root=0, bones=[bone_block[b] for b in used])
        inst.partitions = [(0x101 if k == 0 else 0x001, s) for k, s in enumerate(slots)]
        shape.skin = n.add(inst)
        # NiSkinData: vínculo = mundo exato do esqueleto (forma na origem).
        data = nif.NiSkinData(transform=nif.Transform())
        for bi, b in enumerate(used):
            inv = sk.world[b].inverse()
            ids = [(k, ws[j][1]) for k, ws in enumerate(qw) for j in range(len(ws)) if ws[j][0] == bi]
            pts = [inv.apply(verts[k].pos) for k, _ in ids]
            if pts:
                c = V.scale(tuple(sum(p[i] for p in pts) for i in range(3)), 1.0 / len(pts))
                r = max(V.length(V.sub(p, c)) for p in pts)
            else:
                c, r = (0.0, 0.0, 0.0), 0.0
            data.bones.append(nif.BoneData(nif.Transform(inv.R, inv.t, inv.s), c, r, ids))
        inst.data = n.add(data)
        part = nif.NiSkinPartition(data_size=len(verts) * nif.desc_size(desc), vertex_size=nif.desc_size(desc),
                                   vertex_desc=desc, vertices=verts)
        for s in slots:
            tris = by_slot[s]
            vm = sorted({i for t in tris for i in t})
            part.partitions.append(nif.SkinPartition(
                num_vertices=len(vm), num_triangles=len(tris), bones=list(range(len(used))),
                weights_per_vertex=4, vertex_map=vm,
                vertex_weights=[tuple(verts[i].weights) for i in vm],
                triangles=list(tris), bone_indices=[tuple(verts[i].bones) for i in vm],
                lod_level=0, global_vb=0, vertex_desc=desc, triangles_copy=list(tris)))
        inst.partition = n.add(part)
        flags2 = SHADER_FLAGS2 | (nif.SLSF2_DOUBLE_SIDED if mat.double_sided else 0)
        look = material_look(looks or [], mat.name)
        if look is not None:
            gloss, spec = look.gloss, look.specular
        else:
            gloss, spec = skin_shader if is_skin(mat.name) else (CLOTH_GLOSS, CLOTH_SPECULAR)
        sh = nif.BSLightingShaderProperty(shader_type=nif.SHADER_DEFAULT, flags1=SHADER_FLAGS1, flags2=flags2,
                                          glossiness=gloss, specular_strength=spec)
        shape.shader = n.add(sh)
        sh.texture_set = n.add(nif.BSShaderTextureSet(textures=[dpath, npath, "", "", "", "", "", "", ""]))
        if mat.alpha_mode == "MASK":
            shape.alpha = n.add(nif.NiAlphaProperty(flags=0x12EC, threshold=int(mat.alpha_cutoff * 255)))
        elif mat.alpha_mode == "BLEND":
            shape.alpha = n.add(nif.NiAlphaProperty(flags=0x12ED, threshold=8))
    return n.serialize()


# Raças que o ARMA da pele aceita (as jogáveis e as vampiras; a companheira é
# NordRace pelo template). EditorIDs vanilla, travados pelo `mb-esp resolve`.
SKIN_RACES = ["NordRace", "ImperialRace", "BretonRace", "RedguardRace", "DarkElfRace", "HighElfRace",
              "WoodElfRace", "OrcRace", "NordRaceVampire", "ImperialRaceVampire", "BretonRaceVampire",
              "RedguardRaceVampire", "DarkElfRaceVampire", "HighElfRaceVampire", "WoodElfRaceVampire",
              "OrcRaceVampire"]


def esp_snippet(name: str, rel: dict[str, str], slots: list[int], sex: str, form_index: int = 0,
                form_id: int | None = None) -> str:
    """Trecho TOML para modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/esp/ModBridge.esp.toml (formato proposto no
    estilo do arquivo atual; os nomes finais dos campos são da frente do mb-esp)."""
    ed = "MB_Avatar" + "".join(p.capitalize() for p in name.split("_"))
    armo_id = form_id if form_id is not None else 0x820 + 3 * form_index
    races = ", ".join(f'"{r}"' for r in SKIN_RACES)
    main = rel[name]
    head = rel.get(f"{name}_cabeca")
    body = rel.get(f"{name}_corpo")
    if sex == "male":   # avatar masculino: modelo no campo masculino (ajustado ao skeleton.nif masculino)
        models = f"male_model = '{main}'\n# female_model: vazio (o .nif segue o esqueleto masculino)\n"
    else:
        models = f"male_model = '{main}'\nfemale_model = '{main}'\n"
    out = f"""# ---------------------------------------------------------------------------------------------------------------
# 0x{armo_id:03X}–0x{armo_id + 2:03X} — avatar baked "{name}" (gerado pelo mb-avatar, esqueleto {sex})
#
# Pele do NPC (campo WNAM): ARMO não jogável com um ARMA de corpo inteiro. Troca em jogo, sem recarregar a célula:
# ActorBase.SetSkin(ARMO) + Actor.QueueNiNodeUpdate() (SKSE). Slots 30 (cabeça) e 31 (cabelo) cobertos escondem a
# cabeça FaceGen e o cabelo do template (partições 130/131), e a cabeça do avatar vem no próprio .nif.
# Modelos relativos a Data\\Meshes\\. Sem "weight slider": o caminho é usado como está.
# ---------------------------------------------------------------------------------------------------------------
[[armor]]
id = 0x{armo_id:03X}
edid = "{ed}"
name = "Avatar {name.replace('_', ' ').title()}"
flags = ["non_playable"]
biped_slots = {sorted(set(slots) | {30, 31, 32})}
armor_type = "clothing"
race = "DefaultRace"
value = 0
weight = 0.0
addons = ["{ed}AA"]
avatar_sex = "{sex}"   # esqueleto para o qual o .nif foi ajustado (male = skeleton.nif, female = skeleton_female.nif)

[[armor_addon]]
id = 0x{armo_id + 1:03X}
edid = "{ed}AA"
race = "DefaultRace"
additional_races = [{races}]
biped_slots = {sorted(set(slots) | {30, 31, 32})}
priority = {{ male = 0, female = 0 }}
weight_slider = {{ male = false, female = false }}
{models}"""
    if head and body:
        out += f"""
# Alternativa (se o ARMA único com vários slots não esconder a cabeça vanilla ou sumir com um elmo vestido): dois ARMAs
# no mesmo ARMO, um para cabeça+cabelo e um para o corpo. Para usar, troque addons = ["{ed}AA"] por
# addons = ["{ed}Cabeca", "{ed}Corpo"] e descomente.
# [[armor_addon]]
# id = 0x{armo_id + 2:03X}
# edid = "{ed}Cabeca"
# race = "DefaultRace"
# additional_races = [{races}]
# biped_slots = [30, 31]
# male_model = '{head}'
{"# female_model: vazio (esqueleto masculino)" if sex == "male" else f"# female_model = '{head}'"}
# (o ARMA do corpo reaproveita o id 0x{armo_id + 1:03X} com biped_slots = {sorted(set(slots) & {32, 33, 37})} e o modelo '{body}')
"""
    out += f"""
# Na companheira (0x800), para nascer com este avatar (opcional; a troca em jogo é por SetSkin):
#   skin = "{ed}"
# Atenção: com template_flags = ["traits"] a pele (WNAM) vem do template; ver tools/mb-avatar/SPIKE.md.
"""
    return out
