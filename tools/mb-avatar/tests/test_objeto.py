"""Objeto solto → item: forma convexa, blocos Havok iguais aos do jogo e o .nif inteiro."""

import json
import struct
import tempfile
import unittest
from pathlib import Path

from mb_avatar import bsa, nif, objeto, skyrim
from mb_avatar import vmath as V

from ._game import require_game


def cube_glb(path: Path, size=(0.4, 0.2, 0.3)) -> None:
    """Um bloco com as 6 faces, em metros, no formato glTF (Y para cima)."""
    pos, nrm, idx = [], [], []
    for axis in range(3):
        for sign in (-1, 1):
            n = [0.0] * 3
            n[axis] = float(sign)
            u, v = (axis + 1) % 3, (axis + 2) % 3
            k = len(pos)
            for a, b in ((-1, -1), (1, -1), (1, 1), (-1, 1)):
                p = [0.0] * 3
                p[axis], p[u], p[v] = sign * size[axis] / 2, a * size[u] / 2, b * size[v] / 2
                pos.append(p)
                nrm.append(n)
            idx += [k, k + 1, k + 2, k, k + 2, k + 3] if sign > 0 else [k, k + 2, k + 1, k, k + 3, k + 2]
    blob = b"".join(struct.pack("<3f", *p) for p in pos) + b"".join(struct.pack("<3f", *p) for p in nrm)
    ioff = len(blob)
    blob += struct.pack(f"<{len(idx)}H", *idx)
    doc = {"asset": {"version": "2.0"}, "scene": 0, "scenes": [{"nodes": [0]}], "nodes": [{"mesh": 0, "name": "caixa"}],
           "meshes": [{"primitives": [{"attributes": {"POSITION": 0, "NORMAL": 1}, "indices": 2, "material": 0}]}],
           "materials": [{"pbrMetallicRoughness": {"baseColorFactor": [0.8, 0.2, 0.1, 1]}}],
           "accessors": [{"bufferView": 0, "componentType": 5126, "count": 24, "type": "VEC3"},
                         {"bufferView": 1, "componentType": 5126, "count": 24, "type": "VEC3"},
                         {"bufferView": 2, "componentType": 5123, "count": len(idx), "type": "SCALAR"}],
           "bufferViews": [{"buffer": 0, "byteOffset": 0, "byteLength": 288}, {"buffer": 0, "byteOffset": 288, "byteLength": 288},
                           {"buffer": 0, "byteOffset": ioff, "byteLength": len(blob) - ioff}],
           "buffers": [{"byteLength": len(blob)}]}
    j = json.dumps(doc).encode()
    j += b" " * (-len(j) % 4)
    blob += b"\0" * (-len(blob) % 4)
    path.write_bytes(struct.pack("<4sII", b"glTF", 2, 28 + len(j) + len(blob)) + struct.pack("<I4s", len(j), b"JSON") + j
                     + struct.pack("<I4s", len(blob), b"BIN\0") + blob)


class ObjetoTest(unittest.TestCase):
    def test_forma_convexa(self):
        cube = [(x, y, z) for x in (0.0, 1.0) for y in (0.0, 2.0) for z in (0.0, 3.0)]
        verts, planes = objeto.hull(cube)
        self.assertEqual(sorted(tuple(round(a, 4) for a in v) for v in verts), sorted(cube))
        for v in cube:
            self.assertTrue(all(p[0] * v[0] + p[1] * v[1] + p[2] * v[2] + p[3] <= 1e-4 for p in planes))
        # uma folha ganha espessura
        verts, _ = objeto.hull([(0, 0, 0), (1, 0, 0), (1, 1, 0), (0, 1, 0)])
        self.assertGreater(max(v[2] for v in verts) - min(v[2] for v in verts), 0.005)

    def test_item_completo(self):
        with tempfile.TemporaryDirectory() as tmp:
            glb = Path(tmp) / "caixa.glb"
            cube_glb(glb)
            r = objeto.build(glb, Path(tmp) / "saida", "Caixa Velha", weight=5, material="metal", fmt="nenhuma")
            self.assertEqual(r.nif_path.name, "caixa_velha.nif")
            self.assertEqual(r.size_m, (0.4, 0.3, 0.2))          # largura, profundidade, altura
            n = nif.NifFile.parse(r.nif_path.read_bytes())
            root = n.blocks[0]
            self.assertEqual(nif.type_name(root), "BSFadeNode")
            col = n.blocks[root.collision]
            target, flags, body = struct.unpack("<iHi", col.raw)
            self.assertEqual((target, flags, nif.type_name(n.blocks[body])), (0, 0x81, "bhkRigidBody"))
            self.assertAlmostEqual(struct.unpack_from("<f", n.blocks[body].raw, 180)[0], 5.0)
            shape = n.blocks[struct.unpack_from("<i", n.blocks[body].raw, 0)[0]]
            self.assertEqual(struct.unpack_from("<I", shape.raw, 0)[0], objeto.MATERIALS["metal"])
            self.assertEqual(struct.unpack_from("<I", shape.raw, 32)[0], 8)
            _i, sh = n.of_type(nif.BSTriShape)[0]
            self.assertAlmostEqual(min(v.pos[2] for v in sh.vertices), 0.0, places=2)     # apoiado na base
            for a, b, c in sh.triangles:                          # faces viradas para fora depois da troca de eixos
                pa, pb, pc = (sh.vertices[i].pos for i in (a, b, c))
                face = V.cross(V.sub(pb, pa), V.sub(pc, pa))
                self.assertGreater(V.dot(face, nif.unpack_normal(sh.vertices[a].normal)), 0)
            self.assertTrue(all(p.is_file() for p in r.files))

    def test_tamanho_fora_do_limite(self):
        with tempfile.TemporaryDirectory() as tmp:
            glb = Path(tmp) / "g.glb"
            cube_glb(glb, (9, 1, 1))
            with self.assertRaisesRegex(objeto.ObjetoError, "6 m"):
                objeto.build(glb, Path(tmp), "g", fmt="nenhuma")

    def test_corpo_igual_ao_do_jogo(self):
        """Cada campo que é constante nos objetos pequenos do jogo sai com o mesmo valor aqui."""
        data = require_game(self)
        bodies, shapes, links = [], [], []
        with bsa.ArchiveSet(data, skyrim.MESH_ARCHIVES, use_loose=False) as a:
            for r in a.readers:
                for path in r.glob("meshes\\clutter\\ingredients\\", ".nif"):
                    n = nif.NifFile.parse(a.read(path), strict=False)
                    kinds = [nif.type_name(b) for b in n.blocks]
                    if kinds.count("bhkRigidBody") == 1 and "bhkConvexVerticesShape" in kinds:
                        b = n.blocks[kinds.index("bhkRigidBody")].raw
                        if len(b) == 250 and b[4] == 4:
                            bodies.append(b)
                            shapes.append(n.blocks[kinds.index("bhkConvexVerticesShape")].raw)
                            links.append(n.blocks[kinds.index("bhkCollisionObject")].raw)
        self.assertGreater(len(bodies), 10)
        ours = objeto.rigid_body_block(bodies[0][0], 5.0, (0, 0, 0), (1, 1, 1), 0.05).raw
        self.assertEqual(len(ours), 250)
        checked = 0
        for o in range(4, 248, 4):
            if {b[o:o + 4] for b in bodies} == {bodies[0][o:o + 4]}:
                self.assertEqual(ours[o:o + 4].hex(), bodies[0][o:o + 4].hex(), f"campo {o}")
                checked += 1
        self.assertGreater(checked, 35)
        cube = objeto.hull([(x, y, z) for x in (0, 1) for y in (0, 1) for z in (0, 1)])
        conv = objeto.convex_block(*cube, objeto.MATERIALS["pedra"], 0.005).raw
        self.assertEqual(conv[8:32], shapes[0][8:32])
        for s in shapes:                                          # tamanho = 40 + 16 × (vértices + planos)
            nv = struct.unpack_from("<I", s, 32)[0]
            nn = struct.unpack_from("<I", s, 36 + 16 * nv)[0]
            self.assertEqual(len(s), 40 + 16 * (nv + nn))
        self.assertEqual(len(conv), 40 + 16 * (len(cube[0]) + len(cube[1])))
        self.assertEqual(len(links[0]), len(objeto.collision_object_block(0, 1).raw))


if __name__ == "__main__":
    unittest.main()
