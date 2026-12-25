"""Subdivisão adaptativa com curvatura suave ("Phong tessellation").

Divide as arestas mais longas (até um orçamento de triângulos) e põe o ponto
novo na superfície curva que as normais dos vértices descrevem (projeção do
ponto médio nos planos tangentes das duas pontas, Boubekeur & Alexa 2008).
Os vértices originais não se mexem; UV e pesos são interpolados.

Sem T-junctions: a decisão é por aresta, e cada triângulo é dividido em 2, 3
ou 4 conforme quantas arestas dele foram divididas. Costuras de UV (vértices
duplicados na mesma posição) recebem o mesmo ponto novo, porque a posição é
guardada pela chave de posição da aresta, não pelo índice.
"""

from __future__ import annotations

from dataclasses import dataclass

from . import vmath as V

ALPHA = 0.75  # quanto da curvatura usar (0 = ponto médio reto, 1 = Phong pleno)


@dataclass
class Mesh:
    P: list           # posições
    N: list           # normais
    UV: list
    W: list           # pesos: lista de (chave, peso) por vértice
    T: list           # triângulos
    tri_tag: list     # um valor por triângulo, herdado pelos filhos


def _pkey(p) -> tuple:
    return (round(p[0], 4), round(p[1], 4), round(p[2], 4))


def _mix_w(a, b) -> list:
    d: dict = {}
    for k, w in a:
        d[k] = d.get(k, 0.0) + 0.5 * w
    for k, w in b:
        d[k] = d.get(k, 0.0) + 0.5 * w
    return sorted(d.items(), key=lambda x: -x[1])


def _phong_mid(pa, na, pb, nb):
    m = V.lerp(pa, pb, 0.5)
    qa = V.sub(m, V.scale(na, V.dot(V.sub(m, pa), na)))
    qb = V.sub(m, V.scale(nb, V.dot(V.sub(m, pb), nb)))
    ph = V.lerp(qa, qb, 0.5)
    return V.lerp(m, ph, ALPHA)


def edge_lengths(meshes: list[Mesh]) -> list[float]:
    out = []
    for m in meshes:
        seen = set()
        for a, b, c in m.T:
            for i, j in ((a, b), (b, c), (c, a)):
                e = (i, j) if i < j else (j, i)
                if e not in seen:
                    seen.add(e)
                    out.append(V.length(V.sub(m.P[i], m.P[j])))
    return out


def split_pass(m: Mesh, threshold: float) -> int:
    """Divide as arestas mais longas que ``threshold``. Devolve quantas."""
    pos_cache: dict = {}
    mid: dict[tuple[int, int], int] = {}
    P, N, UV, W = m.P, m.N, m.UV, m.W

    def midpoint(i: int, j: int) -> int:
        e = (i, j) if i < j else (j, i)
        if e in mid:
            return mid[e]
        ki, kj = _pkey(P[i]), _pkey(P[j])
        pk = (ki, kj) if ki <= kj else (kj, ki)
        if pk not in pos_cache:
            pos_cache[pk] = (_phong_mid(P[i], N[i], P[j], N[j]),
                             V.normalize(V.add(N[i], N[j])) if V.length(V.add(N[i], N[j])) > 1e-6 else N[i])
        p, n = pos_cache[pk]
        P.append(p)
        N.append(n)
        UV.append(((UV[i][0] + UV[j][0]) / 2, (UV[i][1] + UV[j][1]) / 2))
        W.append(_mix_w(W[i], W[j]))
        mid[e] = len(P) - 1
        return mid[e]

    def long(i: int, j: int) -> bool:
        return V.length(V.sub(P[i], P[j])) > threshold

    newT, newTag = [], []
    for (a, b, c), tag in zip(m.T, m.tri_tag):
        sab, sbc, sca = long(a, b), long(b, c), long(c, a)
        k = sab + sbc + sca
        if k == 0:
            out = [(a, b, c)]
        elif k == 3:
            ab, bc, ca = midpoint(a, b), midpoint(b, c), midpoint(c, a)
            out = [(a, ab, ca), (ab, b, bc), (ca, bc, c), (ab, bc, ca)]
        elif k == 1:
            # gira para a aresta dividida ser (x, y)
            x, y, z = (a, b, c) if sab else (b, c, a) if sbc else (c, a, b)
            mxy = midpoint(x, y)
            out = [(x, mxy, z), (mxy, y, z)]
        else:
            # duas arestas: a que NÃO foi dividida é (y, z)
            x, y, z = (a, b, c) if not sbc else (b, c, a) if not sca else (c, a, b)
            mxy, mzx = midpoint(x, y), midpoint(z, x)
            out = [(x, mxy, mzx)]
            # quadrilátero mxy, y, z, mzx: diagonal mais curta
            if V.length(V.sub(P[mxy], P[z])) < V.length(V.sub(P[y], P[mzx])):
                out += [(mxy, y, z), (mxy, z, mzx)]
            else:
                out += [(mxy, y, mzx), (y, z, mzx)]
        newT += out
        newTag += [tag] * len(out)
    m.T, m.tri_tag = newT, newTag
    return len(mid)


def refine(meshes: list[Mesh], target_tris: int, min_edge: float, max_passes: int = 3) -> dict:
    """Divide até chegar perto de ``target_tris`` no total (sem dividir arestas
    menores que ``min_edge``). Cada aresta dividida acrescenta ~2 triângulos."""
    info = {"antes": sum(len(m.T) for m in meshes), "passadas": []}
    for _ in range(max_passes):
        cur = sum(len(m.T) for m in meshes)
        need = target_tris - cur
        if need <= cur * 0.05:
            break
        L = sorted(edge_lengths(meshes), reverse=True)
        k = min(len(L) - 1, max(0, need // 2))
        thr = max(min_edge, L[k] * (1.0 - 1e-6))   # empates no limiar também dividem
        if thr >= L[0]:
            break
        split = sum(split_pass(m, thr) for m in meshes)
        info["passadas"].append({"limiar": round(thr, 3), "arestas": split})
        if split == 0:
            break
    info["depois"] = sum(len(m.T) for m in meshes)
    return info
