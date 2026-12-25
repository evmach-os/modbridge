"""Objeto solto (.glb) → item do Skyrim SE: .nif com colisão Havok, texturas .dds e manifesto.

O item é um MISC (pega-se, cai, rola, empurra-se), então o .nif precisa de um corpo rígido:

    BSFadeNode ── BSXFlags (0xC2: tem Havok, se move)
               ├─ bhkCollisionObject ─ bhkRigidBody ─ bhkConvexVerticesShape
               └─ BSTriShape(s)

O layout dos blocos ``bhk*`` é o do nif.xml (20.2.0.7, BSVER 100), conferido contra os 164 objetos pequenos de
``meshes\\clutter`` com forma convexa da instalação (tests/test_objeto.py): os campos que lá são sempre iguais vêm
iguais; os que lá são sobra de memória (ponteiros, preenchimento) saem zerados.
"""

from __future__ import annotations

import json
import math
import re
from dataclasses import dataclass, field
from pathlib import Path

from . import compress, gltf, nif, textures
from . import vmath as V
from .build import SHADER_FLAGS1, SHADER_FLAGS2, _tangents
from .nifio import Writer

UNITS_PER_M = 70.0            # como o plugin (kUnitsPerMeter)
HAVOK_SCALE = 1 / 69.99125    # unidades do jogo → Havok
ROOT_FLAGS = 0x8000E
VERTEX_FLAGS = nif.VA_VERTEX | nif.VA_UV | nif.VA_NORMAL | nif.VA_TANGENT
MAX_SIDE_M = 6.0
# SkyrimHavokMaterial: som de queda e marca de impacto
MATERIALS = {"madeira": 500811281, "metal": 1288358971, "pedra": 3741512247, "tecido": 3839073443, "vidro": 3739830338}
GLOSS = {"madeira": (30.0, 0.25), "metal": (80.0, 1.2), "pedra": (20.0, 0.15), "tecido": (15.0, 0.1), "vidro": (100.0, 1.5)}


class ObjetoError(ValueError):
    pass


# ---------------------------------------------------------------------------------------------------------- forma convexa
def hull(points: list[V.Vec]) -> tuple[list[V.Vec], list[tuple[float, float, float, float]]]:
    """Envoltória convexa aproximada por fora: o cruzamento de 26 semiespaços (faces, arestas e cantos de um cubo) que
    contêm todos os pontos. Devolve os vértices e os planos (normal para fora, ``n·p + d <= 0`` por dentro)."""
    dirs = [V.normalize((float(x), float(y), float(z))) for x in (-1, 0, 1) for y in (-1, 0, 1) for z in (-1, 0, 1) if x or y or z]
    size = max(max(p[i] for p in points) - min(p[i] for p in points) for i in range(3)) or 1.0
    eps = size * 1e-5
    planes = [(d, max(V.dot(d, p) for p in points)) for d in dirs]
    # um objeto plano (uma folha) ganha espessura mínima: um corpo sem volume atravessa o chão
    thin = size * 0.01
    for i in range(3):
        axis = tuple(1.0 if k == i else 0.0 for k in range(3))
        hi = next(k for k, (d, _) in enumerate(planes) if V.dot(d, axis) > 0.999)
        lo = next(k for k, (d, _) in enumerate(planes) if V.dot(d, axis) < -0.999)
        if planes[hi][1] + planes[lo][1] < thin:
            grow = (thin - planes[hi][1] - planes[lo][1]) / 2
            planes = [(d, w + grow) for d, w in planes]
    verts: list[V.Vec] = []
    used: set[int] = set()
    n = len(planes)
    for i in range(n):
        for j in range(i + 1, n):
            c = V.cross(planes[i][0], planes[j][0])
            for k in range(j + 1, n):
                det = V.dot(c, planes[k][0])
                if abs(det) < 1e-6:
                    continue
                p = V.scale(V.add(V.add(V.scale(V.cross(planes[j][0], planes[k][0]), planes[i][1]),
                                        V.scale(V.cross(planes[k][0], planes[i][0]), planes[j][1])),
                                  V.scale(c, planes[k][1])), 1 / det)
                if all(V.dot(d, p) <= w + eps for d, w in planes):
                    used.update((i, j, k))
                    if all(V.length(V.sub(p, q)) > size * 2e-3 for q in verts):
                        verts.append(p)
    return verts, [(*planes[i][0], -planes[i][1]) for i in sorted(used)]


def convex_block(verts, planes, material: int, radius: float) -> nif.RawBlock:
    w = Writer()
    w.u32(material)
    w.f32(radius)
    for _ in range(2):                       # bhkWorldObjCInfoProperty × 2 (vértices e normais): vazias, como no vanilla
        w.u32(0), w.u32(0), w.u32(0x80000000)
    w.u32(len(verts))
    for v in verts:
        w.pack("4f", *v, 0.0)
    w.u32(len(planes))
    for p in planes:
        w.pack("4f", *p)
    return nif.RawBlock("bhkConvexVerticesShape", w.getvalue())


def rigid_body_block(shape: int, mass: float, center, inertia, penetration: float) -> nif.RawBlock:
    """bhkRigidBody de objeto solto (camada 4, clutter)."""
    w = Writer()
    w.i32(shape)
    w.u32(4)                                 # filtro: camada clutter
    w.u32(0)
    w.u32(1)                                 # broad phase: entidade
    w.u32(0), w.u32(0), w.u32(0x80000000)
    w.u32(0xFFFF0001)                        # resposta simples; atraso do contato = 0xFFFF
    w.u32(0x80000000)
    w.u32(4), w.u32(0), w.u32(0)
    w.u32(0xFFFF0001)
    w.pack("4f", 0, 0, 0, 0)                 # translação (só o bhkRigidBodyT usa)
    w.pack("4f", 0, 0, 0, 1)                 # rotação
    w.pack("4f", 0, 0, 0, 0)                 # velocidade linear
    w.pack("4f", 0, 0, 0, 0)                 # velocidade angular
    for i in range(3):
        w.pack("4f", *(inertia[i] if k == i else 0.0 for k in range(4)))
    w.pack("4f", *center, 0.0)
    w.f32(mass)
    w.u32(0x3DCC0000)                        # amortecimento linear 0,0996
    w.u32(0x3D4C0000)                        # amortecimento angular 0,0498
    w.f32(1.0), w.f32(1.0)                   # tempo e gravidade
    w.f32(0.5), w.f32(0.0)                   # atrito; atrito de rolagem
    w.f32(0.4)                               # restituição
    w.f32(104.4), w.f32(31.57)               # velocidades máximas
    w.f32(penetration)
    w.u32(0x04020103)                        # movimento, desativação, desativação do solver, qualidade
    w.u32(0x00030000)
    w.u32(0), w.u32(0), w.u32(0)
    w.u32(0)                                 # restrições
    w.u16(0)
    return nif.RawBlock("bhkRigidBody", w.getvalue())


def collision_object_block(target: int, body: int) -> nif.RawBlock:
    w = Writer()
    w.i32(target)
    w.u16(0x81)
    w.i32(body)
    return nif.RawBlock("bhkCollisionObject", w.getvalue())


# ----------------------------------------------------------------------------------------------------------------- objeto
@dataclass
class Result:
    nif_path: Path
    manifest_path: Path
    vertices: int
    triangles: int
    size_m: tuple[float, float, float]
    files: list[Path] = field(default_factory=list)


def safe_name(name: str) -> str:
    s = re.sub(r"[^a-z0-9_]+", "_", name.lower()).strip("_")
    if not s:
        raise ObjetoError("nome vazio")
    return s


def build(model: Path, out_root: Path, name: str, weight: float = 1.0, material: str = "madeira", max_texture: int = 1024,
          fmt: str = "bc7") -> Result:
    if material not in MATERIALS:
        raise ObjetoError(f"material desconhecido: {material} ({', '.join(MATERIALS)})")
    name = safe_name(name)
    doc = gltf.load(model, humanoid=False)
    if not any(p.triangles for p in doc.primitives):
        raise ObjetoError("o arquivo não tem malhas")

    # glTF (Y para cima, frente +Z) → Skyrim (Z para cima, frente +Y), com a origem no meio da base
    turn = lambda p: (-p[0] * UNITS_PER_M, p[2] * UNITS_PER_M, p[1] * UNITS_PER_M)
    allp = [turn(p) for q in doc.primitives for p in q.positions]
    lo, hi = tuple(min(p[i] for p in allp) for i in range(3)), tuple(max(p[i] for p in allp) for i in range(3))
    dims = V.sub(hi, lo)
    if max(dims) > MAX_SIDE_M * UNITS_PER_M:
        raise ObjetoError(f"o objeto tem {max(dims) / UNITS_PER_M:.1f} m: um item vai até {MAX_SIDE_M:.0f} m (diminua no Blender)")
    if max(dims) < 0.01 * UNITS_PER_M:
        raise ObjetoError("o objeto tem menos de 1 cm: aumente no Blender")
    base = ((lo[0] + hi[0]) / 2, (lo[1] + hi[1]) / 2, lo[2])

    groups: dict[int, tuple[list, list, list, list]] = {}
    for q in doc.primitives:
        P, N, UV, T = groups.setdefault(q.material if q.material is not None else -1, ([], [], [], []))
        off = len(P)
        P += [V.sub(turn(p), base) for p in q.positions]
        N += [V.normalize((-n[0], n[2], n[1])) for n in q.normals]
        UV += q.uvs
        T += [(a + off, b + off, c + off) for a, b, c in q.triangles]

    mesh_rel, tex_rel = Path("meshes/modbridge/objeto") / name, Path("textures/modbridge/objeto") / name
    (out_root / mesh_rel).mkdir(parents=True, exist_ok=True)
    n = nif.NifFile(author="ModBridge mb-avatar", export_script="mb-avatar objeto")
    root = nif.BSFadeNode(name=name, flags=ROOT_FLAGS)
    n.add(root)
    bsx = Writer()
    bsx.i32(n.strings.index("BSX"))
    bsx.u32(0xC2)
    root.extra_data = [n.add(nif.RawBlock("BSXFlags", bsx.getvalue()))]

    # colisão
    points = [V.scale(p, HAVOK_SCALE) for g in groups.values() for p in g[0]]
    verts, planes = hull(points)
    box = tuple(max(max(p[i] for p in verts) - min(p[i] for p in verts), 1e-3) for i in range(3))
    center = tuple((max(p[i] for p in verts) + min(p[i] for p in verts)) / 2 for i in range(3))
    mass = min(max(weight, 2.0), 100.0)      # leve demais treme e atravessa o chão; o vanilla fica entre 5 e 20
    inertia = tuple(mass * 1.3 * (box[(i + 1) % 3] ** 2 + box[(i + 2) % 3] ** 2) / 12 for i in range(3))
    shape = n.add(convex_block(verts, planes, MATERIALS[material], 0.005))
    body = n.add(rigid_body_block(shape, mass, center, inertia, min(max(min(box) * 0.4, 0.01), 0.15)))
    root.collision = n.add(collision_object_block(0, body))

    files: list[Path] = []
    gloss, spec = GLOSS[material]
    desc = nif.make_vertex_desc(VERTEX_FLAGS)
    total_v = total_t = 0
    for k, (mi, (P, N, UV, T)) in enumerate(sorted(groups.items())):
        if len(P) > 65535 or len(T) > 65535:
            raise ObjetoError(f"material {k}: {len(P)} vértices e {len(T)} triângulos (máximo 65535 de cada): reduza a malha")
        mat = doc.materials[mi] if mi >= 0 else gltf.Material(name="objeto")
        tan, bit = _tangents(P, N, UV, T)
        c = V.scale(V.add(tuple(min(p[i] for p in P) for i in range(3)), tuple(max(p[i] for p in P) for i in range(3))), 0.5)
        sh = nif.BSTriShape(name=f"{name}:{k}", flags=0x0E, vertex_desc=desc, bound_center=c,
                            bound_radius=max(V.length(V.sub(p, c)) for p in P))
        sh.vertices = [nif.Vertex(pos=P[i], bitangent_x=bit[i][0], uv=UV[i], normal=nif.pack_normal(N[i]),
                                  bitangent_y=nif.pack_normal(bit[i])[1], tangent=nif.pack_normal(tan[i]),
                                  bitangent_z=nif.pack_normal(bit[i])[2]) for i in range(len(P))]
        sh.triangles = list(T)
        sh.num_vertices, sh.num_triangles = len(P), len(T)
        sh.data_size = len(P) * nif.desc_size(desc) + len(T) * 6
        root.children.append(n.add(sh))
        total_v, total_t = total_v + len(P), total_t + len(T)

        d_rel, n_rel = tex_rel / f"{name}_{k}_d.dds", tex_rel / f"{name}_{k}_n.dds"
        img = lambda i: doc.images[i].data if i is not None else None
        textures.write(out_root / d_rel, textures.convert(img(mat.base_texture), max_texture, mat.base_color))
        textures.write(out_root / n_rel, textures.convert(img(mat.normal_texture), max_texture, normal=True,
                                                          spec_alpha=120 if material in ("metal", "vidro") else 40))
        files += [out_root / d_rel, out_root / n_rel]
        prop = nif.BSLightingShaderProperty(shader_type=nif.SHADER_DEFAULT, flags1=SHADER_FLAGS1 & ~nif.SLSF1_SKINNED,
                                            flags2=SHADER_FLAGS2 | (nif.SLSF2_DOUBLE_SIDED if mat.double_sided else 0),
                                            glossiness=gloss, specular_strength=spec)
        sh.shader = n.add(prop)
        rel = lambda p: str(p).replace("/", "\\")
        prop.texture_set = n.add(nif.BSShaderTextureSet(textures=[rel(d_rel), rel(n_rel), "", "", "", "", "", "", ""]))
        if mat.alpha_mode in ("MASK", "BLEND"):
            sh.alpha = n.add(nif.NiAlphaProperty(flags=0x12EC if mat.alpha_mode == "MASK" else 0x12ED,
                                                 threshold=int(mat.alpha_cutoff * 255) if mat.alpha_mode == "MASK" else 8))
    data = n.serialize()
    nif.NifFile.parse(data)                  # relê: um tamanho errado aparece aqui, não no jogo
    path = out_root / mesh_rel / f"{name}.nif"
    path.write_bytes(data)
    if fmt != "nenhuma":
        compress.compress_folder(out_root / tex_rel, fmt)
    size_m = tuple(round(d / UNITS_PER_M, 3) for d in dims)
    half = (dims[0] / 2, dims[1] / 2)
    manifest = {
        "nome": name, "modelo": rf"modbridge\objeto\{name}\{name}.nif", "tamanho_m": size_m, "vertices": total_v, "triangulos": total_t,
        "limites": [-math.ceil(half[0]), -math.ceil(half[1]), 0, math.ceil(half[0]), math.ceil(half[1]), math.ceil(dims[2])],
        "colisao": {"vertices": len(verts), "planos": len(planes), "massa": mass, "material": material},
    }
    mp = out_root / "mb-avatar" / f"objeto-{name}.json"
    mp.parent.mkdir(parents=True, exist_ok=True)
    mp.write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding="utf-8")
    return Result(path, mp, total_v, total_t, size_m, [path, mp, *files])
