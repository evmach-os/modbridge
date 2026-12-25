"""NIF: leitura estrita e regravação byte a byte dos arquivos vanilla; convenções
do formato SE que o escritor reproduz."""

import unittest

from mb_avatar import nif, skyrim
from mb_avatar import vmath as V
from mb_avatar.skeleton import node_xf

from ._game import read_vanilla, require_game, skeleton

VANILLA = [skyrim.SKELETON_MALE, skyrim.SKELETON_FEMALE] + skyrim.BODY_PARTS["male"] + skyrim.BODY_PARTS["female"]


class NifTest(unittest.TestCase):
    def test_vertex_desc(self):
        # Valores lidos dos corpos vanilla.
        self.assertEqual(nif.make_vertex_desc(0x5B), 0x5B0007065040A)
        self.assertEqual(nif.make_vertex_desc(0x63), 0x6300065000409)

    def test_regravacao_identica(self):
        require_game(self)
        for p in VANILLA:
            raw = read_vanilla(p)
            n = nif.NifFile.parse(raw, strict=True)
            self.assertEqual(n.serialize(), raw, p)

    def test_pele_sse(self):
        """Vértices só no NiSkinPartition; triângulos das partições com índices globais."""
        require_game(self)
        n = nif.NifFile.parse(read_vanilla(skyrim.BODY_PARTS["female"][0]))
        for _i, sh in n.of_type(nif.BSTriShape):
            self.assertEqual((sh.data_size, sh.num_vertices), (0, 0))
            part = n.blocks[n.blocks[sh.skin].partition]
            for p in part.partitions:
                self.assertTrue({i for t in p.triangles for i in t} <= set(p.vertex_map))

    def test_convencao_de_matriz(self):
        """Vínculo vanilla = inverso(mundo do osso) ∘ mundo da forma (corpo masculino)."""
        require_game(self)
        sk = skeleton("male")
        for path in skyrim.BODY_PARTS["male"]:
            n = nif.NifFile.parse(read_vanilla(path))
            for _i, sh in n.of_type(nif.BSTriShape):
                inst = n.blocks[sh.skin]
                data = n.blocks[inst.data]
                for bref, bd in zip(inst.bones, data.bones):
                    exp = sk.world[n.blocks[bref].name].inverse() * node_xf(sh)
                    for a, b in zip(exp.R, bd.transform.rotation):
                        self.assertAlmostEqual(a, b, places=3)
                    for a, b in zip(exp.t, bd.transform.translation):
                        self.assertAlmostEqual(a, b, places=2)

    def test_tangente_trocada(self):
        """No Skyrim o campo "tangent" guarda dP/dv e o "bitangent" guarda dP/du."""
        require_game(self)
        n = nif.NifFile.parse(read_vanilla(skyrim.BODY_PARTS["female"][0]))
        sh = next(b for _i, b in n.of_type(nif.BSTriShape) if b.name == "FemaleUnderwear")
        part = n.blocks[n.blocks[sh.skin].partition]
        from mb_avatar.build import _tangents
        vs = part.vertices
        tris = [t for p in part.partitions for t in p.triangles]
        tan, bit = _tangents([v.pos for v in vs], [nif.unpack_normal(v.normal) for v in vs],
                             [v.uv for v in vs], tris)
        st = sum(V.dot(nif.unpack_normal(v.tangent), t) for v, t in zip(vs, tan)) / len(vs)
        sb = sum(V.dot((v.bitangent_x, v.bitangent_y / 127.5 - 1, v.bitangent_z / 127.5 - 1), b)
                 for v, b in zip(vs, bit)) / len(vs)
        self.assertGreater(st, 0.85)
        self.assertGreater(sb, 0.85)


if __name__ == "__main__":
    unittest.main()
