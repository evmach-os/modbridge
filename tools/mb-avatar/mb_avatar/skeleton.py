"""Esqueleto vanilla do Skyrim: transformações de mundo dos ossos, lidas do
``skeleton.nif``/``skeleton_female.nif`` da instalação do usuário.

O mb-avatar nunca muda a orientação nem a posição dos ossos do jogo: o avatar é
que é deformado para a pose de referência deste esqueleto.
"""

from __future__ import annotations

from dataclasses import dataclass, field

from . import nif
from .vmath import Xf


def node_xf(b: nif.NiAVObject) -> Xf:
    return Xf(tuple(b.rotation), tuple(b.translation), b.scale)


@dataclass
class Skeleton:
    world: dict[str, Xf] = field(default_factory=dict)     # nome do osso → transformação de mundo
    parent: dict[str, str | None] = field(default_factory=dict)
    order: list[str] = field(default_factory=list)          # pré-ordem

    @staticmethod
    def from_nif(n: nif.NifFile) -> "Skeleton":
        sk = Skeleton()

        def walk(i: int, parent_xf: Xf, parent_name: str | None) -> None:
            b = n.blocks[i]
            if not isinstance(b, nif.NiNode):
                return
            w = parent_xf * node_xf(b)
            if b.name:
                sk.world[b.name] = w
                sk.parent[b.name] = parent_name
                sk.order.append(b.name)
            for c in b.children:
                if c >= 0:
                    walk(c, w, b.name)

        for r in n.roots:
            walk(r, Xf(), None)
        return sk

    def pos(self, name: str):
        return self.world[name].t

    def children(self, name: str) -> list[str]:
        return [c for c in self.order if self.parent.get(c) == name]

    def has(self, name: str) -> bool:
        return name in self.world


# Ossos de deformação do corpo humano (exclui câmera, armas, aljava, saias,
# bumper...). São os que o avatar pode usar.
DEFORM_BONES = [
    "NPC Pelvis [Pelv]", "NPC Spine [Spn0]", "NPC Spine1 [Spn1]", "NPC Spine2 [Spn2]",
    "NPC Neck [Neck]", "NPC Head [Head]",
] + [f"NPC {s} {b}" for s, S in (("L", "L"), ("R", "R")) for b in (
    f"Clavicle [{S}Clv]", f"UpperArm [{S}Uar]", f"UpperarmTwist1 [{S}Ut1]", f"UpperarmTwist2 [{S}Ut2]",
    f"Forearm [{S}Lar]", f"ForearmTwist1 [{S}Lt1]", f"ForearmTwist2 [{S}Lt2]", f"Hand [{S}Hnd]",
    *[f"Finger{a}{c} [{S}F{a}{c}]" for a in range(5) for c in range(3)],
    f"Thigh [{S}Thg]", f"Calf [{S}Clf]", f"Foot [{S}ft ]", f"Toe0 [{S}Toe]")
]
# Ossos de saia vanilla (quatro cadeias de três, filhas da pelve): saias e abas (ver cloth.py)
SKIRT_BONES = [f"Skirt{c}Bone0{i}" for c in "FBLR" for i in (1, 2, 3)]
DEFORM_BONES += SKIRT_BONES
