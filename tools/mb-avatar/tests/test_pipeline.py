"""Pipeline ponta a ponta: humanoide sintético (gerado aqui, em T-pose) e, se
baixados, os dois modelos de teste (models/download.py)."""

import json
import struct
import tempfile
import unittest
from pathlib import Path

from mb_avatar import build, nif, rig, validate
from mb_avatar import vmath as V

from ._game import MODELS, require_game, skeleton

# Juntas em T-pose (metros, +Y em cima, olhando para +Z, esquerda em +X).
JOINTS = {
    "hips": (None, (0.0, 0.95, 0.0)), "spine": ("hips", (0.0, 1.05, 0.0)), "chest": ("spine", (0.0, 1.2, 0.0)),
    "neck": ("chest", (0.0, 1.45, 0.0)), "head": ("neck", (0.0, 1.55, 0.0)),
    "leftShoulder": ("chest", (0.03, 1.4, 0.0)), "leftUpperArm": ("leftShoulder", (0.17, 1.4, 0.0)),
    "leftLowerArm": ("leftUpperArm", (0.45, 1.4, 0.0)), "leftHand": ("leftLowerArm", (0.70, 1.4, 0.0)),
    "leftMiddleProximal": ("leftHand", (0.80, 1.4, 0.0)),
    "leftUpperLeg": ("hips", (0.09, 0.92, 0.0)), "leftLowerLeg": ("leftUpperLeg", (0.09, 0.50, 0.0)),
    "leftFoot": ("leftLowerLeg", (0.09, 0.08, 0.0)), "leftToes": ("leftFoot", (0.09, 0.02, 0.12)),
}
for _k, (_p, _pos) in list(JOINTS.items()):
    if _k.startswith("left"):
        JOINTS["right" + _k[4:]] = (("right" + _p[4:]) if _p.startswith("left") else _p, (-_pos[0], _pos[1], _pos[2]))

SEGMENTS = {  # caixa de teste: (osso, junta de início, junta de fim)
    "leftUpperArm": ("leftUpperArm", "leftLowerArm"), "leftLowerArm": ("leftLowerArm", "leftHand"),
    "rightLowerArm": ("rightLowerArm", "rightHand"), "leftUpperLeg": ("leftUpperLeg", "leftLowerLeg"),
    "rightLowerLeg": ("rightLowerLeg", "rightFoot"), "chest": ("chest", "neck"), "head": ("head", None),
}


def make_glb(path: Path) -> None:
    names = list(JOINTS)
    idx = {n: i for i, n in enumerate(names)}
    nodes = []
    for n in names:
        p, pos = JOINTS[n]
        ppos = JOINTS[p][1] if p else (0.0, 0.0, 0.0)
        nodes.append({"name": n, "translation": [pos[k] - ppos[k] for k in range(3)], "children": []})
    for n in names:
        p = JOINTS[n][0]
        if p:
            nodes[idx[p]]["children"].append(idx[n])
    blob = bytearray()
    accessors, views, prims, mats = [], [], [], []

    def add(data: bytes, comp: int, typ: str, count: int, **kw) -> int:
        while len(blob) % 4:
            blob.append(0)
        views.append({"buffer": 0, "byteOffset": len(blob), "byteLength": len(data)})
        blob.extend(data)
        accessors.append({"bufferView": len(views) - 1, "componentType": comp, "type": typ, "count": count, **kw})
        return len(accessors) - 1

    for seg, (a, b) in SEGMENTS.items():
        pa = JOINTS[a][1]
        pb = JOINTS[b][1] if b else (pa[0], pa[1] + 0.2, pa[2])
        c = tuple((pa[k] + pb[k]) / 2 for k in range(3))
        h = tuple(max(abs(pb[k] - pa[k]) / 2 * 0.6, 0.03) for k in range(3))
        P = [(c[0] + sx * h[0], c[1] + sy * h[1], c[2] + sz * h[2]) for sx in (-1, 1) for sy in (-1, 1) for sz in (-1, 1)]
        tris = [0, 1, 3, 0, 3, 2, 4, 6, 7, 4, 7, 5, 0, 4, 5, 0, 5, 1, 2, 3, 7, 2, 7, 6, 0, 2, 6, 0, 6, 4, 1, 5, 7, 1, 7, 3]
        pos = add(b"".join(struct.pack("<3f", *p) for p in P), 5126, "VEC3", 8,
                  min=[min(p[k] for p in P) for k in range(3)], max=[max(p[k] for p in P) for k in range(3)])
        nrm = add(b"".join(struct.pack("<3f", *V.normalize(V.sub(p, c))) for p in P), 5126, "VEC3", 8)
        uv = add(b"".join(struct.pack("<2f", 0.5, 0.5) for _ in P), 5126, "VEC2", 8)
        jn = add(b"".join(struct.pack("<4B", idx[seg], 0, 0, 0) for _ in P), 5121, "VEC4", 8)
        wt = add(b"".join(struct.pack("<4f", 1, 0, 0, 0) for _ in P), 5126, "VEC4", 8)
        ind = add(struct.pack(f"<{len(tris)}H", *tris), 5123, "SCALAR", len(tris))
        mats.append({"name": seg, "pbrMetallicRoughness": {"baseColorFactor": [0.8, 0.6, 0.5, 1]}})
        prims.append({"attributes": {"POSITION": pos, "NORMAL": nrm, "TEXCOORD_0": uv, "JOINTS_0": jn, "WEIGHTS_0": wt},
                      "indices": ind, "material": len(mats) - 1})
    ibm = add(b"".join(struct.pack("<16f", 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0,
                                   -JOINTS[n][1][0], -JOINTS[n][1][1], -JOINTS[n][1][2], 1) for n in names),
              5126, "MAT4", len(names))
    mesh_node = len(nodes)
    nodes.append({"name": "body", "mesh": 0, "skin": 0})
    doc = {
        "asset": {"version": "2.0"}, "scene": 0, "scenes": [{"nodes": [idx["hips"], mesh_node]}],
        "nodes": nodes, "meshes": [{"name": "body", "primitives": prims}], "materials": mats,
        "skins": [{"joints": list(range(len(names))), "inverseBindMatrices": ibm}],
        "accessors": accessors, "bufferViews": views, "buffers": [{"byteLength": len(blob)}],
        "extensionsUsed": ["VRMC_vrm"],
        "extensions": {"VRMC_vrm": {"specVersion": "1.0", "meta": {"name": "sintetico"},
                                    "humanoid": {"humanBones": {n: {"node": idx[n]} for n in names}}}},
    }
    js = json.dumps(doc).encode()
    js += b" " * (-len(js) % 4)
    blob += b"\0" * (-len(blob) % 4)
    out = struct.pack("<4sII", b"glTF", 2, 12 + 8 + len(js) + 8 + len(blob))
    out += struct.pack("<I4s", len(js), b"JSON") + js + struct.pack("<I4s", len(blob), b"BIN\0") + bytes(blob)
    path.write_bytes(out)


def dist_point_segment(p, a, b) -> float:
    ab = V.sub(b, a)
    t = max(0.0, min(1.0, V.dot(V.sub(p, a), ab) / max(V.dot(ab, ab), 1e-9)))
    return V.length(V.sub(p, V.add(a, V.scale(ab, t))))


class PipelineTest(unittest.TestCase):
    def _build(self, src: Path, name: str, sex: str = "female", **kw):
        out = Path(tempfile.mkdtemp(prefix="mb-avatar-"))
        res = build.build(src, out, build.Options(name=name, sex=sex, max_texture=256, **kw))
        for p in res.nif_paths:   # principal e variantes _cabeca/_corpo
            r = validate.validate(p, skeleton(sex), out)
            self.assertTrue(r.ok, (p.name, r.errors[:10]))
        rep = validate.validate(res.nif_path, skeleton(sex), out)
        # O trecho do ESP é TOML válido e aponta para o .nif principal.
        import tomllib
        esp = tomllib.loads(res.toml_path.read_text(encoding="utf-8"))
        rel = str(res.nif_path.relative_to(out / "meshes")).replace("/", "\\")
        aa = esp["armor_addon"][0]
        # o .nif segue um esqueleto só: masculino → só male_model; feminino → os dois (a companheira é feminina)
        self.assertEqual(aa["male_model"], rel)
        if sex == "male":
            self.assertNotIn("female_model", aa)
        else:
            self.assertEqual(aa["female_model"], rel)
        self.assertEqual(esp["armor"][0]["avatar_sex"], sex)
        return res, rep, out

    def test_sintetico_cai_nos_ossos_do_skyrim(self):
        require_game(self)
        tmp = Path(tempfile.mkdtemp(prefix="mb-avatar-src-"))
        make_glb(tmp / "sintetico.glb")
        for sex in ("female", "male"):
            res, rep, _ = self._build(tmp / "sintetico.glb", "sintetico", sex)
            sk = skeleton(sex)
            n = nif.NifFile.parse(res.nif_path.read_bytes())
            for _i, sh in n.of_type(nif.BSTriShape):
                a, b = SEGMENTS[sh.name]
                qa = sk.pos(rig.HUMANOID_TO_SKYRIM[a])
                qb = sk.pos(rig.HUMANOID_TO_SKYRIM[b]) if b else V.add(qa, (0.0, 0.0, 15.0))
                part = n.blocks[n.blocks[sh.skin].partition]
                c = V.scale(tuple(sum(v.pos[k] for v in part.vertices) for k in range(3)), 1 / len(part.vertices))
                if a in rig.TORSO:
                    # Tronco: ajuste só na vertical (as juntas do Skyrim ficam perto das costas).
                    self.assertLess(abs(c[0]), 0.5, f"{sex}: {sh.name} fora do centro")
                    self.assertTrue(qa[2] - 1 <= c[2] <= qb[2] + 1, f"{sex}: {sh.name} fora da altura")
                else:
                    self.assertLess(dist_point_segment(c, qa, qb), 3.0, f"{sex}: caixa {sh.name} fora do osso")
            self.assertEqual(rep.facts["formas"], len(SEGMENTS))

    def _model(self, name: str) -> Path:
        p = MODELS / name
        if not p.is_file():
            self.skipTest(f"{name} não baixado (python models/download.py)")
        return p

    def _tamanhos(self, src: Path, **kw) -> dict:
        """Tamanho (x, y, z), centro e menor aresta (espessura) de cada caixa do humanoide de teste, já no jogo."""
        res, _rep, _ = self._build(src, "sintetico", **kw)
        n = nif.NifFile.parse(res.nif_path.read_bytes())
        out = {}
        for _i, sh in n.of_type(nif.BSTriShape):
            P = [v.pos for v in n.blocks[n.blocks[sh.skin].partition].vertices]
            lo, hi = [min(p[k] for p in P) for k in range(3)], [max(p[k] for p in P) for k in range(3)]
            out[sh.name] = ([h - l for l, h in zip(lo, hi)], [(h + l) / 2 for l, h in zip(lo, hi)],
                            min(d for i, p in enumerate(P) for q in P[:i] if (d := V.length(V.sub(p, q))) > 0.01))
        return out

    def test_cabeca_e_espessura(self):
        require_game(self)
        src = Path(tempfile.mkdtemp(prefix="mb-avatar-src-")) / "sintetico.glb"
        make_glb(src)
        base, cabeca, fino, ombro = (self._tamanhos(src, **kw) for kw in
                                     ({}, {"head_scale": 1.12}, {"slim": 0.84}, {"shoulders": 0.82}))
        for k in range(3):
            self.assertAlmostEqual(cabeca["head"][0][k] / base["head"][0][k], 1.12, delta=0.01)
            self.assertAlmostEqual(cabeca["chest"][0][k], base["chest"][0][k], delta=0.01)    # só a cabeça muda
            self.assertAlmostEqual(fino["head"][0][k], base["head"][0][k], delta=0.01)        # e ela não afina
        coxa, coxa0 = fino["leftUpperLeg"], base["leftUpperLeg"]
        self.assertAlmostEqual(coxa[2] / coxa0[2], 0.84, delta=0.02)                    # mais fina…
        self.assertAlmostEqual(coxa[0][2], coxa0[0][2], delta=0.05 * coxa0[0][2])      # …e do mesmo comprimento
        self.assertAlmostEqual(coxa[1][2], coxa0[1][2], delta=0.5)
        # ombros para dentro: o braço de cima chega perto do meio, o antebraço e o tronco não saem do lugar
        self.assertLess(abs(ombro["leftUpperArm"][1][0]), abs(base["leftUpperArm"][1][0]) - 0.5)
        for parte in ("leftLowerArm", "chest", "leftUpperLeg"):
            for k in range(3):
                self.assertAlmostEqual(ombro[parte][1][k], base[parte][1][k], delta=0.01)

    def test_twist_sample(self):
        require_game(self)
        res, rep, _ = self._build(self._model("VRM1_Constraint_Twist_Sample.vrm"), "twist")
        self.assertEqual(res.fit.forward, "+Z")
        slots = {s for si in res.shapes for s in si.slots}
        self.assertEqual(slots, {30, 31, 32, 33, 37})
        # Mangas da camiseta (ossos auxiliares com restrição "aim") seguem o braço.
        tops = next(s for s in res.shapes if s.name.startswith("Tops"))
        self.assertTrue(any("UpperArm" in b or "Forearm" in b for b in tops.bones))

    def test_seed_san(self):
        require_game(self)
        res, rep, _ = self._build(self._model("Seed-san.vrm"), "seed_san", exclude_meshes={"robo_arm"})
        self.assertGreater(rep.facts["vertices"], 20000)
        self.assertLessEqual(rep.facts["n_ossos"], 80)


if __name__ == "__main__":
    unittest.main()
