"""Partes pequenas sem o jogo: FormID do trecho do ESP, recolorir, BoneMap."""

import tomllib
import unittest

from mb_avatar import build, fit


class TestEspSnippet(unittest.TestCase):
    def test_form_id_e_edid(self):
        rel = {"lucy": r"modbridge\avatar\lucy\lucy.nif",
               "lucy_cabeca": r"modbridge\avatar\lucy\lucy_cabeca.nif",
               "lucy_corpo": r"modbridge\avatar\lucy\lucy_corpo.nif"}
        t = tomllib.loads(build.esp_snippet("lucy", rel, [30, 31, 32, 33, 37], "female", form_id=0x826))
        self.assertEqual(t["armor"][0]["id"], 0x826)
        self.assertEqual(t["armor"][0]["edid"], "MB_AvatarLucy")
        self.assertEqual(t["armor"][0]["addons"], ["MB_AvatarLucyAA"])
        self.assertEqual(t["armor_addon"][0]["id"], 0x827)
        self.assertEqual(t["armor_addon"][0]["edid"], "MB_AvatarLucyAA")
        self.assertEqual(t["armor_addon"][0]["female_model"], rel["lucy"])   # literal: barras intactas

    def test_padrao_por_indice(self):
        t = tomllib.loads(build.esp_snippet("kael", {"kael": "k.nif"}, [32], "male", form_index=3))
        self.assertEqual(t["armor"][0]["id"], 0x829)


class TestRecolor(unittest.TestCase):
    def test_fundo_transparente_nao_estoura(self):
        from PIL import Image
        from mb_avatar import textures
        img = Image.new("RGBA", (10, 10), (0, 0, 0, 0))
        for x in range(10):
            for y in range(3):
                img.putpixel((x, y), (100, 100, 100, 255))
        out = textures.recolor_image(img, (180, 160, 120))
        self.assertEqual(out.getpixel((0, 0)), (180, 160, 120, 255))
        self.assertEqual(out.getpixel((0, 9))[3], 0)


class TestBoneMap(unittest.TestCase):
    def test_estica_so_no_segmento(self):
        from mb_avatar import vmath as V
        I = V.I3
        bm = fit.BoneMap(a=(0, 0, 0), q=(0, 0, 0), R=I, u=(0, 0, 1), s=2.0, L=1.0)
        self.assertEqual(tuple(round(c, 6) for c in bm.apply((0, 0, 0.5))), (0, 0, 1.0))
        # além da ponta do osso: só desloca (não extrapola o estiramento)
        self.assertEqual(tuple(round(c, 6) for c in bm.apply((0, 0, 3.0))), (0, 0, 4.0))
        # antes da cabeça: não estica
        self.assertEqual(tuple(round(c, 6) for c in bm.apply((0, 0, -1.0))), (0, 0, -1.0))


class TestDobras(unittest.TestCase):
    """O ajuste pode dobrar a malha sobre si mesma (ombro de casaco); ``_unfold`` abre de volta."""

    def _grade(self):
        n = 21
        src = [(float(x), float(y), 0.0) for y in range(n) for x in range(n)]
        tris = [t for y in range(n - 1) for x in range(n - 1) for a in [y * n + x]
                for t in ((a, a + 1, a + n + 1), (a, a + n + 1, a + n))]
        return n, src, tris

    def _viradas(self, P, tris):
        from mb_avatar import vmath as V
        return sum(V.cross(V.sub(P[b], P[a]), V.sub(P[c], P[a]))[2] <= 0 for a, b, c in tris)

    def test_abre_a_dobra_e_a_camada_de_cima_acompanha(self):
        n, src, tris = self._grade()
        # a metade direita anda 2,5 para a esquerda de uma vez: a coluna do meio passa por cima da vizinha
        P = [(x - 2.5 if x > 10 else x, y, z) for x, y, z in src]
        N = [(0.0, 0.0, 1.0)] * len(P)
        self.assertGreater(self._viradas(P, tris), 0)
        cima = [(x, y, 0.3) for x, y, _z in src]
        P2, antes = [(p[0], p[1], 0.3) for p in P], list(P)
        m = fit._unfold(src, lambda p: p, 1.0, 0.0, P, N, tris)
        self.assertEqual(self._viradas(P, tris), 0)
        fit._follow([(src, P), (cima, P2)], [m, {}])
        i = 10 * n + 11
        self.assertGreater(abs(P[i][0] - antes[i][0]), 0.1)
        self.assertLess(abs(P2[i][0] - P[i][0]), 0.3)         # continua em cima

    def test_malha_sem_dobra_fica_igual(self):
        _n, src, tris = self._grade()
        P = [(1.1 * x, y, z) for x, y, z in src]
        Q = list(P)
        self.assertEqual(fit._unfold(src, lambda p: p, 1.0, 0.0, P, [(0.0, 0.0, 1.0)] * len(P), tris), {})
        self.assertEqual(P, Q)


if __name__ == "__main__":
    unittest.main()
