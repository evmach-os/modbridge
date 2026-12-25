"""Validação de um .nif gerado, relido com o leitor próprio.

Confere estrutura (tipos e ligações dos blocos), formato SSE da pele
(vértices no NiSkinPartition, partições com índices globais), ossos (existem
no esqueleto vanilla, são de deformação, nós com a transformação de mundo do
esqueleto, vínculo = inverso do mundo), pesos (≤4, somam 1), partições
(slots conhecidos, cobrem todos os triângulos) e texturas (DDS existentes).
Também regrava o arquivo e exige bytes idênticos.
"""

from __future__ import annotations

from dataclasses import dataclass, field
from pathlib import Path

from . import nif, textures
from . import vmath as V
from .skeleton import DEFORM_BONES, Skeleton

KNOWN_SLOTS = set(range(30, 62))


@dataclass
class Report:
    ok: bool = True
    errors: list[str] = field(default_factory=list)
    facts: dict = field(default_factory=dict)

    def err(self, msg: str) -> None:
        self.ok = False
        self.errors.append(msg)


def _close(a, b, tol) -> bool:
    return all(abs(x - y) <= tol for x, y in zip(a, b))


def validate(nif_path: Path, sk: Skeleton, data_root: Path | None = None) -> Report:
    rep = Report()
    raw = nif_path.read_bytes()
    try:
        n = nif.NifFile.parse(raw, strict=True)
    except Exception as e:  # noqa: BLE001
        rep.err(f"leitura estrita falhou: {e}")
        return rep
    if n.serialize() != raw:
        rep.err("regravação não deu os mesmos bytes")
    if not n.roots or not isinstance(n.blocks[n.roots[0]], nif.NiNode):
        rep.err("raiz não é NiNode")
        return rep
    root = n.blocks[n.roots[0]]
    shapes = [(i, b) for i, b in n.of_type(nif.BSTriShape)]
    rep.facts["blocos"] = len(n.blocks)
    rep.facts["formas"] = len(shapes)
    all_bones: set[str] = set()
    tot_v = tot_t = 0
    for si, sh in shapes:
        tag = f"forma {si} '{sh.name}'"
        if si not in root.children:
            rep.err(f"{tag}: não é filha da raiz")
        if sh.data_size != 0 or sh.num_vertices != 0:
            rep.err(f"{tag}: SSE com pele espera vértices só no NiSkinPartition")
        inst = n.blocks[sh.skin] if 0 <= sh.skin < len(n.blocks) else None
        if not isinstance(inst, nif.BSDismemberSkinInstance):
            rep.err(f"{tag}: sem BSDismemberSkinInstance")
            continue
        data = n.blocks[inst.data]
        part = n.blocks[inst.partition]
        if not isinstance(data, nif.NiSkinData) or not isinstance(part, nif.NiSkinPartition):
            rep.err(f"{tag}: NiSkinData/NiSkinPartition ausentes")
            continue
        if inst.skeleton_root != n.roots[0]:
            rep.err(f"{tag}: skeleton root não é a raiz")
        names = []
        for bref in inst.bones:
            b = n.blocks[bref]
            if not isinstance(b, nif.NiNode):
                rep.err(f"{tag}: osso {bref} não é NiNode")
                continue
            names.append(b.name)
            if not sk.has(b.name):
                rep.err(f"{tag}: osso '{b.name}' não existe no esqueleto vanilla")
                continue
            if b.name not in DEFORM_BONES:
                rep.err(f"{tag}: osso '{b.name}' não é de deformação")
            X = sk.world[b.name]
            if not (_close(b.translation, X.t, 1e-3) and _close(b.rotation, X.R, 1e-4) and abs(b.scale - X.s) < 1e-4):
                rep.err(f"{tag}: nó '{b.name}' difere do esqueleto")
        all_bones.update(names)
        if len(data.bones) != len(names):
            rep.err(f"{tag}: NiSkinData com {len(data.bones)} ossos, instância com {len(names)}")
        for bd, name in zip(data.bones, names):
            if not sk.has(name):
                continue
            B = sk.world[name]
            T = bd.transform
            comp = B * V.Xf(T.rotation, T.translation, T.scale)
            if not (_close(comp.R, V.I3, 1e-3) and _close(comp.t, (0, 0, 0), 1e-2) and abs(comp.s - 1) < 1e-3):
                rep.err(f"{tag}: vínculo de '{name}' não é o inverso do mundo do osso")
        nv = len(part.vertices)
        if nif.desc_flags(part.vertex_desc) & nif.VA_SKINNED == 0:
            rep.err(f"{tag}: vertex desc sem SKINNED")
        if part.data_size != nv * part.vertex_size or part.vertex_size != nif.desc_size(part.vertex_desc):
            rep.err(f"{tag}: tamanho dos dados de vértice inconsistente")
        for k, v in enumerate(part.vertices):
            s = sum(v.weights)
            if abs(s - 1.0) > 2e-3:
                rep.err(f"{tag}: vértice {k} pesos somam {s:.4f}")
                break
            if any(b >= len(names) for b, w in zip(v.bones, v.weights) if w > 0):
                rep.err(f"{tag}: vértice {k} com índice de osso fora da lista")
                break
        slots = [p for _, p in inst.partitions]
        if len(slots) != len(part.partitions):
            rep.err(f"{tag}: nº de partições difere ({len(slots)} x {len(part.partitions)})")
        for s in slots:
            if s not in KNOWN_SLOTS:
                rep.err(f"{tag}: slot {s} desconhecido")
        ntri = 0
        for p in part.partitions:
            vm = set(p.vertex_map or ())
            tris = p.triangles or []
            ntri += len(tris)
            if tris != p.triangles_copy:
                rep.err(f"{tag}: cópia de triângulos difere")
            for t in tris:
                if not (set(t) <= vm) or max(t) >= nv:
                    rep.err(f"{tag}: triângulo {t} fora do mapa de vértices")
                    break
            if len(p.bones) > 80:
                rep.err(f"{tag}: partição com {len(p.bones)} ossos")
            for g, bi, vw in zip(p.vertex_map or (), p.bone_indices or (), p.vertex_weights or ()):
                v = part.vertices[g]
                if tuple(p.bones[x] for x in bi) != tuple(v.bones) or not _close(vw, v.weights, 1e-3):
                    rep.err(f"{tag}: partição diverge dos vértices globais")
                    break
        tot_v += nv
        tot_t += ntri
        shp = n.blocks[sh.shader]
        if not isinstance(shp, nif.BSLightingShaderProperty) or not (shp.flags1 & nif.SLSF1_SKINNED):
            rep.err(f"{tag}: shader ausente ou sem a flag Skinned")
        elif data_root is not None:
            ts = n.blocks[shp.texture_set]
            for t in ts.textures[:2]:
                p = data_root / t.replace("\\", "/")
                if not p.is_file():
                    rep.err(f"{tag}: textura {t} não encontrada")
                else:
                    info = textures.read_dds_info(p.read_bytes())
                    if not info["size_ok"] or info["formato"] is None:
                        rep.err(f"{tag}: DDS {t} inválido {info}")
    rep.facts["vertices"] = tot_v
    rep.facts["triangulos"] = tot_t
    rep.facts["ossos"] = sorted(all_bones, key=sk.order.index)
    rep.facts["n_ossos"] = len(all_bones)
    return rep
