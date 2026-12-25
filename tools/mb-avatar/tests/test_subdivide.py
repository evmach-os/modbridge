"""Subdivisão adaptativa (Phong tessellation) sem o jogo."""

import math
import unittest
from collections import Counter

from mb_avatar import subdivide
from mb_avatar import vmath as V


def octahedron(seam: bool = False) -> subdivide.Mesh:
    P = [(1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1)]
    T = [(0, 2, 4), (2, 1, 4), (1, 3, 4), (3, 0, 4), (2, 0, 5), (1, 2, 5), (3, 1, 5), (0, 3, 5)]
    P = [tuple(float(x) for x in p) for p in P]
    if seam:   # duplica o vértice 0 (costura de UV) para os triângulos de baixo
        P.append(P[0])
        T = T[:4] + [tuple(6 if i == 0 else i for i in t) for t in T[4:]]
    N = [V.normalize(p) for p in P]
    UV = [(0.0, 0.0)] * len(P)
    W = [[("hips", 1.0)] for _ in P]
    return subdivide.Mesh(P, N, UV, W, T, [False] * len(T))


def edges(m: subdivide.Mesh, by_pos: bool = False) -> Counter:
    c: Counter = Counter()
    for t in m.T:
        for i, j in ((t[0], t[1]), (t[1], t[2]), (t[2], t[0])):
            if by_pos:
                a, b = subdivide._pkey(m.P[i]), subdivide._pkey(m.P[j])
            else:
                a, b = i, j
            c[(a, b) if a <= b else (b, a)] += 1
    return c


class SubdivideTest(unittest.TestCase):
    def test_fechada_sem_t_junction(self):
        m = octahedron()
        subdivide.refine([m], 200, 0.0)
        self.assertGreater(len(m.T), 8)
        self.assertTrue(all(n == 2 for n in edges(m).values()))

    def test_originais_parados_e_curvatura(self):
        m = octahedron()
        orig = list(m.P)
        subdivide.refine([m], 500, 0.0)
        self.assertEqual(m.P[:6], orig)
        # Phong arredonda: os pontos novos ficam mais perto da esfera unitária que o ponto médio reto.
        r = [V.length(p) for p in m.P[6:]]
        self.assertGreater(sum(r) / len(r), math.sqrt(0.5) + 0.05)

    def test_costura_recebe_o_mesmo_ponto(self):
        m = octahedron(seam=True)
        subdivide.refine([m], 300, 0.0)
        # Pela posição, a malha continua fechada (as duas cópias da costura dividem igual).
        self.assertTrue(all(n == 2 for n in edges(m, by_pos=True).values()))

    def test_orientacao_preservada(self):
        m = octahedron()
        subdivide.refine([m], 300, 0.0)
        for a, b, c in m.T:
            n = V.cross(V.sub(m.P[b], m.P[a]), V.sub(m.P[c], m.P[a]))
            cen = V.scale(V.add(V.add(m.P[a], m.P[b]), m.P[c]), 1 / 3)
            self.assertGreater(V.dot(n, cen), 0)   # normal para fora

    def test_aresta_minima(self):
        m = octahedron()
        info = subdivide.refine([m], 10000, 5.0)
        self.assertEqual(len(m.T), 8)
        self.assertEqual(info["passadas"], [])


if __name__ == "__main__":
    unittest.main()
