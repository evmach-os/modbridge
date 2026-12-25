"""Leitor glTF 2.0 / GLB / VRM (0.x e 1.0) em Python puro.

Entrega o avatar já na pose de repouso, em coordenadas de mundo do glTF
(metros, +Y para cima): posições, normais, UVs, pesos por *nó* (não por
índice de junta), materiais, imagens e o mapa humanoide (nome VRM → nó).
"""

from __future__ import annotations

import base64
import json
import struct
from dataclasses import dataclass, field
from pathlib import Path

from . import vmath as V

_COMP = {5120: ("b", 1), 5121: ("B", 1), 5122: ("h", 2), 5123: ("H", 2), 5125: ("I", 4), 5126: ("f", 4)}
_NCOMP = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4, "MAT2": 4, "MAT3": 9, "MAT4": 16}
_NORM = {5120: 127.0, 5121: 255.0, 5122: 32767.0, 5123: 65535.0}


class GltfError(ValueError):
    pass


@dataclass
class Material:
    name: str = ""
    base_color: tuple = (1.0, 1.0, 1.0, 1.0)
    base_texture: int | None = None      # índice de imagem
    normal_texture: int | None = None
    alpha_mode: str = "OPAQUE"
    alpha_cutoff: float = 0.5
    double_sided: bool = False


@dataclass
class Primitive:
    mesh_name: str
    node: int
    positions: list[V.Vec]
    normals: list[V.Vec]
    uvs: list[tuple[float, float]]
    weights: list[list[tuple[int, float]]]   # por vértice: (nó, peso)
    triangles: list[tuple[int, int, int]]
    material: int | None


@dataclass
class Image:
    name: str
    mime: str
    data: bytes


@dataclass
class Avatar:
    source: Path
    nodes_name: list[str]
    node_parent: list[int | None]
    node_world: list[V.Affine]
    primitives: list[Primitive]
    materials: list[Material]
    images: list[Image]
    humanoid: dict[str, int]                # nome humanoide VRM → nó
    vrm_version: str | None = None          # "0" / "1" / None
    meta: dict = field(default_factory=dict)
    # VRMC_node_constraint: nó → (tipo "aim"/"roll"/"rotation", nó fonte)
    constraints: dict[int, tuple[str, int]] = field(default_factory=dict)


def _load_json_and_bin(path: Path) -> tuple[dict, bytes | None]:
    raw = path.read_bytes()
    if raw[:4] == b"glTF":
        _, version, total = struct.unpack_from("<4sII", raw, 0)
        if version != 2:
            raise GltfError("só glTF 2.0")
        pos, js, binc = 12, None, None
        while pos < total:
            clen, ctype = struct.unpack_from("<II", raw, pos)
            chunk = raw[pos + 8:pos + 8 + clen]
            if ctype == 0x4E4F534A:
                js = json.loads(chunk.decode("utf-8"))
            elif ctype == 0x004E4942:
                binc = chunk
            pos += 8 + clen
        if js is None:
            raise GltfError("GLB sem JSON")
        return js, binc
    return json.loads(raw.decode("utf-8")), None


class _Doc:
    def __init__(self, path: Path):
        self.path = path
        self.j, self.glb_bin = _load_json_and_bin(path)
        self._buffers: dict[int, bytes] = {}

    def buffer(self, i: int) -> bytes:
        if i not in self._buffers:
            b = self.j["buffers"][i]
            uri = b.get("uri")
            if uri is None:
                if self.glb_bin is None:
                    raise GltfError("buffer sem uri e sem chunk BIN")
                data = self.glb_bin
            elif uri.startswith("data:"):
                data = base64.b64decode(uri.split(",", 1)[1])
            else:
                data = (self.path.parent / uri).read_bytes()
            self._buffers[i] = data
        return self._buffers[i]

    def view(self, i: int) -> tuple[bytes, int, int, int | None]:
        bv = self.j["bufferViews"][i]
        return self.buffer(bv["buffer"]), bv.get("byteOffset", 0), bv["byteLength"], bv.get("byteStride")

    def accessor(self, i: int) -> list:
        a = self.j["accessors"][i]
        if "sparse" in a:
            raise GltfError("accessor esparso não suportado")
        fmt, size = _COMP[a["componentType"]]
        nc = _NCOMP[a["type"]]
        count = a["count"]
        if "bufferView" not in a:
            return [tuple([0.0] * nc) if nc > 1 else 0.0 for _ in range(count)]
        buf, off, _ln, stride = self.view(a["bufferView"])
        off += a.get("byteOffset", 0)
        elem = size * nc
        stride = stride or elem
        st = struct.Struct("<" + fmt * nc)
        norm = a.get("normalized", False) and a["componentType"] in _NORM
        div = _NORM.get(a["componentType"], 1.0)
        out = []
        if stride == elem:
            for t in struct.iter_unpack("<" + fmt * nc, buf[off:off + elem * count]):
                out.append(t)
        else:
            for k in range(count):
                out.append(st.unpack_from(buf, off + k * stride))
        if norm:
            out = [tuple(max(x / div, -1.0) for x in t) for t in out]
        if nc == 1:
            return [t[0] for t in out]
        return out


def _local_affine(n: dict) -> V.Affine:
    if "matrix" in n:
        return V.mat4_to_affine(n["matrix"])
    t = tuple(n.get("translation", (0.0, 0.0, 0.0)))
    R = V.quat_to_mat(n.get("rotation", (0.0, 0.0, 0.0, 1.0)))
    s = n.get("scale", (1.0, 1.0, 1.0))
    M = (R[0] * s[0], R[1] * s[1], R[2] * s[2],
         R[3] * s[0], R[4] * s[1], R[5] * s[2],
         R[6] * s[0], R[7] * s[1], R[8] * s[2])
    return V.Affine(M, t)


# Nomes Mixamo/Unity comuns → nome humanoide VRM (para glTF sem VRM).
_AUTO_NAMES = {
    "hips": "hips", "spine": "spine", "spine1": "chest", "spine2": "upperChest", "chest": "chest",
    "upperchest": "upperChest", "neck": "neck", "head": "head",
    "leftshoulder": "leftShoulder", "leftarm": "leftUpperArm", "leftupperarm": "leftUpperArm",
    "leftforearm": "leftLowerArm", "leftlowerarm": "leftLowerArm", "lefthand": "leftHand",
    "leftupleg": "leftUpperLeg", "leftupperleg": "leftUpperLeg", "leftleg": "leftLowerLeg",
    "leftlowerleg": "leftLowerLeg", "leftfoot": "leftFoot", "lefttoebase": "leftToes", "lefttoes": "leftToes",
}


# Rig estilo Unreal (o "game_engine" do MPFB/MakeHuman usa estes nomes).
_UNREAL_CENTER = {"pelvis": "hips", "spine01": "spine", "spine02": "chest", "spine03": "upperChest",
                  "neck01": "neck", "head": "head"}
_UNREAL_SIDE = {"clavicle": "Shoulder", "upperarm": "UpperArm", "lowerarm": "LowerArm", "hand": "Hand",
                "thigh": "UpperLeg", "calf": "LowerLeg", "foot": "Foot", "ball": "Toes",
                "thumb01": "ThumbMetacarpal", "thumb02": "ThumbProximal", "thumb03": "ThumbDistal"}
for _f, _F in (("index", "Index"), ("middle", "Middle"), ("ring", "Ring"), ("pinky", "Little")):
    for _k, _seg in ((1, "Proximal"), (2, "Intermediate"), (3, "Distal")):
        _UNREAL_SIDE[f"{_f}0{_k}"] = _F + _seg


def _auto_humanoid(names: list[str]) -> dict[str, int]:
    """Reconhece nomes Mixamo/Unity ("mixamorig:LeftArm") e Unreal ("upperarm_l")."""
    out: dict[str, int] = {}
    for i, n in enumerate(names):
        raw = n.split(":")[-1].lower()
        key = raw.replace("_", "").replace(" ", "").replace(".", "")
        cand = _AUTO_NAMES.get(key) or _UNREAL_CENTER.get(key)
        if cand is None and key.startswith("right"):
            c2 = _AUTO_NAMES.get("left" + key[5:])
            cand = ("right" + c2[4:]) if c2 else None
        if cand is None:
            for suf, side in (("_l", "left"), ("_r", "right"), (".l", "left"), (".r", "right")):
                if raw.endswith(suf):
                    base = raw[: -len(suf)].replace("_", "").replace(".", "")
                    if base in _UNREAL_SIDE:
                        cand = side + _UNREAL_SIDE[base]
                    break
        if cand and cand not in out:
            out[cand] = i
    return out


def load(path: str | Path, humanoid_map: dict[str, str] | None = None, humanoid: bool = True) -> Avatar:
    """Carrega um glTF/GLB/VRM. ``humanoid_map`` (nome humanoide → nome do nó)
    é obrigatório para glTF sem VRM cujos ossos não tenham nomes conhecidos. ``humanoid=False``: um objeto
    qualquer, sem esqueleto a reconhecer."""
    needs_bones = humanoid
    path = Path(path)
    doc = _Doc(path)
    j = doc.j
    nodes = j.get("nodes", [])
    names = [n.get("name", f"node{i}") for i, n in enumerate(nodes)]
    parent: list[int | None] = [None] * len(nodes)
    for i, n in enumerate(nodes):
        for c in n.get("children", []):
            parent[c] = i
    world: list[V.Affine | None] = [None] * len(nodes)

    def w(i: int) -> V.Affine:
        if world[i] is None:
            loc = _local_affine(nodes[i])
            p = parent[i]
            world[i] = loc if p is None else V.affine_mul(w(p), loc)
        return world[i]  # type: ignore[return-value]

    for i in range(len(nodes)):
        w(i)

    # Humanoide
    ext = j.get("extensions", {})
    humanoid: dict[str, int] = {}
    vrm_version = None
    meta: dict = {}
    if "VRMC_vrm" in ext:
        vrm_version = "1"
        hb = ext["VRMC_vrm"]["humanoid"]["humanBones"]
        humanoid = {k: v["node"] for k, v in hb.items()}
        meta = ext["VRMC_vrm"].get("meta", {})
    elif "VRM" in ext:
        vrm_version = "0"
        for b in ext["VRM"]["humanoid"]["humanBones"]:
            humanoid[b["bone"]] = b["node"]
        meta = ext["VRM"].get("meta", {})
        # VRM 0.x usa "leftThumbIntermediate" onde o 1.0 usa "leftThumbProximal" etc.
        for side in ("left", "right"):
            ren = {f"{side}ThumbProximal": f"{side}ThumbMetacarpal",
                   f"{side}ThumbIntermediate": f"{side}ThumbProximal"}
            if f"{side}ThumbIntermediate" in humanoid:
                humanoid = {ren.get(k, k): v for k, v in humanoid.items()}
    if not meta:
        # glTF comum: créditos em asset.copyright e, se houver, em asset.extras (o
        # authoring/make_avatar.py grava ali autor, licença e fontes)
        asset = j.get("asset", {})
        extras = asset.get("extras") if isinstance(asset.get("extras"), dict) else {}
        meta = {k: v for k, v in extras.items() if isinstance(k, str)}
        if asset.get("copyright"):
            meta.setdefault("copyrightInformation", asset["copyright"])
    if humanoid_map:
        idx = {n: i for i, n in enumerate(names)}
        for hname, nname in humanoid_map.items():
            if nname not in idx:
                raise GltfError(f"mapa humanoide: nó '{nname}' não existe")
            humanoid[hname] = idx[nname]
    if needs_bones and not humanoid:
        humanoid = _auto_humanoid(names)
    for req in ("hips", "spine", "head", "leftUpperArm", "rightUpperArm", "leftUpperLeg", "rightUpperLeg"):
        if needs_bones and req not in humanoid:
            raise GltfError(f"osso humanoide obrigatório ausente: {req} (passe um mapa com --map)")

    # Materiais e imagens
    textures = j.get("textures", [])

    def tex_image(info: dict | None) -> int | None:
        if not info:
            return None
        t = textures[info["index"]]
        src = t.get("source")
        for e in t.get("extensions", {}).values():
            src = e.get("source", src)
        return src

    mats = []
    for m in j.get("materials", []):
        pbr = m.get("pbrMetallicRoughness", {})
        mats.append(Material(
            name=m.get("name", ""),
            base_color=tuple(pbr.get("baseColorFactor", (1, 1, 1, 1))),
            base_texture=tex_image(pbr.get("baseColorTexture")),
            normal_texture=tex_image(m.get("normalTexture")),
            alpha_mode=m.get("alphaMode", "OPAQUE"),
            alpha_cutoff=m.get("alphaCutoff", 0.5),
            double_sided=m.get("doubleSided", False)))
    images = []
    for k, im in enumerate(j.get("images", [])):
        if "bufferView" in im:
            buf, off, ln, _ = doc.view(im["bufferView"])
            data = bytes(buf[off:off + ln])
        elif im.get("uri", "").startswith("data:"):
            data = base64.b64decode(im["uri"].split(",", 1)[1])
        else:
            data = (path.parent / im["uri"]).read_bytes()
        images.append(Image(im.get("name", f"image{k}"), im.get("mimeType", ""), data))

    # Malhas (só as que estão em nós da cena)
    skins = j.get("skins", [])
    prims: list[Primitive] = []
    for ni, n in enumerate(nodes):
        if "mesh" not in n:
            continue
        mesh = j["meshes"][n["mesh"]]
        skin = skins[n["skin"]] if "skin" in n else None
        skin_mats: list[V.Affine] = []
        if skin is not None:
            ibms = doc.accessor(skin["inverseBindMatrices"]) if "inverseBindMatrices" in skin else None
            for k, jn in enumerate(skin["joints"]):
                ibm = V.mat4_to_affine(list(ibms[k])) if ibms else V.Affine()
                skin_mats.append(V.affine_mul(world[jn], ibm))  # type: ignore[arg-type]
        for p in mesh["primitives"]:
            if p.get("mode", 4) != 4:
                continue
            attr = p["attributes"]
            pos = doc.accessor(attr["POSITION"])
            nrm = doc.accessor(attr["NORMAL"]) if "NORMAL" in attr else [(0.0, 0.0, 1.0)] * len(pos)
            uv = doc.accessor(attr["TEXCOORD_0"]) if "TEXCOORD_0" in attr else [(0.0, 0.0)] * len(pos)
            if "indices" in p:
                idx = doc.accessor(p["indices"])
            else:
                idx = list(range(len(pos)))
            tris = [(idx[k], idx[k + 1], idx[k + 2]) for k in range(0, len(idx) - 2, 3)]
            vw: list[list[tuple[int, float]]] = []
            wpos: list[V.Vec] = []
            wnrm: list[V.Vec] = []
            if skin is not None and "JOINTS_0" in attr:
                js = doc.accessor(attr["JOINTS_0"])
                ws = doc.accessor(attr["WEIGHTS_0"])
                for k in range(len(pos)):
                    infl = [(skin["joints"][int(jj)], float(ww), int(jj)) for jj, ww in zip(js[k], ws[k]) if ww > 0]
                    tot = sum(x[1] for x in infl) or 1.0
                    P = (0.0, 0.0, 0.0)
                    N = (0.0, 0.0, 0.0)
                    for _node, ww, jj in infl:
                        m = skin_mats[jj]
                        P = V.add(P, V.scale(m.apply(pos[k]), ww / tot))
                        N = V.add(N, V.scale(m.apply_dir(nrm[k]), ww / tot))
                    wpos.append(P)
                    wnrm.append(V.normalize(N))
                    vw.append([(node, ww / tot) for node, ww, _ in infl])
            else:
                m = world[ni]
                for k in range(len(pos)):
                    wpos.append(m.apply(pos[k]))  # type: ignore[union-attr]
                    wnrm.append(V.normalize(m.apply_dir(nrm[k])))  # type: ignore[union-attr]
                    vw.append([(ni, 1.0)])
            prims.append(Primitive(mesh.get("name", f"mesh{n['mesh']}"), ni, wpos, wnrm,
                                   [tuple(u) for u in uv], vw, tris, p.get("material")))
    constraints: dict[int, tuple[str, int]] = {}
    for i, n in enumerate(nodes):
        c = n.get("extensions", {}).get("VRMC_node_constraint", {}).get("constraint", {})
        for kind in ("aim", "roll", "rotation"):
            if kind in c:
                constraints[i] = (kind, c[kind]["source"])
    return Avatar(path, names, parent, world, prims, mats, images, humanoid,  # type: ignore[arg-type]
                  vrm_version, meta, constraints)
