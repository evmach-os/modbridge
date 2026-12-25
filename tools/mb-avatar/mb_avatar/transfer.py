"""Pesos de pele: transferidos do corpo vanilla (lido da instalação) e
completados com os pesos do próprio avatar mapeados para ossos do Skyrim.

Para cada vértice do avatar já ajustado:
- procura os vértices mais próximos do corpo vanilla (corpo + mãos + pés);
- se estão perto (``near``) e na mesma região (braço esquerdo, perna direita,
  tronco, cabeça...), usa os pesos do vanilla (com os ossos de torção);
- longe (cabelo, saia, cabeça, acessórios) usa os pesos do avatar mapeados
  (humanoide → osso do Skyrim); entre ``near`` e ``far`` mistura.
No fim: no máximo 4 influências por vértice, normalizadas.
"""

from __future__ import annotations

import math
from dataclasses import dataclass, field

from . import nif, rig
from . import vmath as V
from .skeleton import node_xf


@dataclass
class VanillaBody:
    points: list[V.Vec] = field(default_factory=list)
    weights: list[list[tuple[str, float]]] = field(default_factory=list)
    cell: float = 5.0  # = distância máxima de busca padrão: varre só 3x3x3 células
    grid: dict[tuple[int, int, int], list[int]] = field(default_factory=dict)

    @staticmethod
    def from_nifs(nifs: list[nif.NifFile]) -> "VanillaBody":
        vb = VanillaBody()
        for n in nifs:
            for _i, sh in n.of_type(nif.BSTriShape):
                if sh.skin < 0:
                    continue
                inst = n.blocks[sh.skin]
                sp = n.blocks[inst.partition]
                names = [n.blocks[b].name for b in inst.bones]
                X = node_xf(sh)
                verts = sp.vertices if sp.vertices else sh.vertices
                for v in verts:
                    vb.points.append(X.apply(v.pos))
                    ws = [(names[b], float(w)) for b, w in zip(v.bones, v.weights) if w > 0]
                    vb.weights.append(ws)
        vb._build()
        return vb

    def _key(self, p: V.Vec) -> tuple[int, int, int]:
        c = self.cell
        return (math.floor(p[0] / c), math.floor(p[1] / c), math.floor(p[2] / c))

    def _build(self) -> None:
        self.grid = {}
        for i, p in enumerate(self.points):
            self.grid.setdefault(self._key(p), []).append(i)

    def nearest(self, p: V.Vec, k: int, max_dist: float) -> list[tuple[float, int]]:
        kx, ky, kz = self._key(p)
        r = int(math.ceil(max_dist / self.cell))
        best: list[tuple[float, int]] = []
        md2 = max_dist * max_dist
        for dx in range(-r, r + 1):
            for dy in range(-r, r + 1):
                for dz in range(-r, r + 1):
                    for i in self.grid.get((kx + dx, ky + dy, kz + dz), ()):
                        q = self.points[i]
                        d2 = (q[0] - p[0]) ** 2 + (q[1] - p[1]) ** 2 + (q[2] - p[2]) ** 2
                        if d2 <= md2:
                            best.append((d2, i))
        best.sort()
        return [(math.sqrt(d2), i) for d2, i in best[:k]]


def _dominant(ws: list[tuple[str, float]]) -> str:
    return max(ws, key=lambda x: x[1])[0]


@dataclass
class TransferStats:
    vertices: int = 0
    vanilla: int = 0
    mixed: int = 0
    mapped: int = 0


def transfer(humanoid_weights: list[list[tuple[str, float]]], positions: list[V.Vec],
             body: VanillaBody, available: set[str], near: float = 1.5, far: float = 5.0,
             stats: TransferStats | None = None, use_vanilla: bool = True
             ) -> list[list[tuple[str, float]]]:
    out = []
    for hw, p in zip(humanoid_weights, positions):
        mapped: dict[str, float] = {}
        for h, w in hw:
            b = rig.HUMANOID_TO_SKYRIM.get(h)
            hh = h
            while (b is None or b not in available) and hh is not None:
                hh = rig.HUMANOID_PARENT.get(hh)
                b = rig.HUMANOID_TO_SKYRIM.get(hh) if hh else None
            if b is None:
                b = "NPC Pelvis [Pelv]"
            mapped[b] = mapped.get(b, 0.0) + w
        alpha = 0.0
        van: dict[str, float] = {}
        if use_vanilla:
            nb = body.nearest(p, 3, far)
            if nb:
                reg = rig.region(_dominant(list(mapped.items())))
                tot = 0.0
                for d, i in nb:
                    if rig.region(_dominant(body.weights[i])) != reg:
                        continue
                    wi = 1.0 / max(d, 1e-3)
                    tot += wi
                    for b, w in body.weights[i]:
                        van[b] = van.get(b, 0.0) + w * wi
                if tot > 0:
                    van = {b: w / tot for b, w in van.items()}
                    d0 = nb[0][0]
                    alpha = 1.0 if d0 <= near else max(0.0, (far - d0) / (far - near))
        comb: dict[str, float] = {}
        for b, w in mapped.items():
            comb[b] = comb.get(b, 0.0) + w * (1.0 - alpha)
        for b, w in van.items():
            comb[b] = comb.get(b, 0.0) + w * alpha
        top = sorted(((b, w) for b, w in comb.items() if w > 1e-4), key=lambda x: -x[1])[:4]
        s = sum(w for _, w in top) or 1.0
        out.append([(b, w / s) for b, w in top])
        if stats is not None:
            stats.vertices += 1
            if alpha >= 0.999:
                stats.vanilla += 1
            elif alpha > 0:
                stats.mixed += 1
            else:
                stats.mapped += 1
    return out
