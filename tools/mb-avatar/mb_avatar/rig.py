"""Tabelas do rig: ossos humanoides (nomes do VRM 1.0) → ossos do esqueleto
vanilla do Skyrim, cadeias para o ajuste, regiões e slots de corpo."""

from __future__ import annotations


def _side(s: str) -> dict[str, str]:
    S = "L" if s == "left" else "R"
    n = f"NPC {S} "
    m = {
        f"{s}Shoulder": n + f"Clavicle [{S}Clv]",
        f"{s}UpperArm": n + f"UpperArm [{S}Uar]",
        f"{s}LowerArm": n + f"Forearm [{S}Lar]",
        f"{s}Hand": n + f"Hand [{S}Hnd]",
        f"{s}UpperLeg": n + f"Thigh [{S}Thg]",
        f"{s}LowerLeg": n + f"Calf [{S}Clf]",
        f"{s}Foot": n + f"Foot [{S}ft ]",
        f"{s}Toes": n + f"Toe0 [{S}Toe]",
    }
    fingers = {"Thumb": (0, ("Metacarpal", "Proximal", "Distal")),
               "Index": (1, ("Proximal", "Intermediate", "Distal")),
               "Middle": (2, ("Proximal", "Intermediate", "Distal")),
               "Ring": (3, ("Proximal", "Intermediate", "Distal")),
               "Little": (4, ("Proximal", "Intermediate", "Distal"))}
    for f, (k, segs) in fingers.items():
        for c, seg in enumerate(segs):
            m[f"{s}{f}{seg}"] = n + f"Finger{k}{c} [{S}F{k}{c}]"
    return m


HUMANOID_TO_SKYRIM: dict[str, str] = {
    "hips": "NPC Pelvis [Pelv]",
    "spine": "NPC Spine [Spn0]",
    "chest": "NPC Spine1 [Spn1]",
    "upperChest": "NPC Spine2 [Spn2]",
    "neck": "NPC Neck [Neck]",
    "head": "NPC Head [Head]",
    **_side("left"),
    **_side("right"),
}

# Pai humanoide (para subir quando um osso não existe no avatar).
HUMANOID_PARENT: dict[str, str | None] = {
    "hips": None, "spine": "hips", "chest": "spine", "upperChest": "chest", "neck": "upperChest",
    "head": "neck",
    # Sem par no esqueleto do Skyrim: sobem para a cabeça.
    "leftEye": "head", "rightEye": "head", "jaw": "head",
}
for _s in ("left", "right"):
    HUMANOID_PARENT.update({
        f"{_s}Shoulder": "upperChest", f"{_s}UpperArm": f"{_s}Shoulder", f"{_s}LowerArm": f"{_s}UpperArm",
        f"{_s}Hand": f"{_s}LowerArm", f"{_s}UpperLeg": "hips", f"{_s}LowerLeg": f"{_s}UpperLeg",
        f"{_s}Foot": f"{_s}LowerLeg", f"{_s}Toes": f"{_s}Foot",
    })
    for _f, _segs in (("Thumb", ("Metacarpal", "Proximal", "Distal")),
                      ("Index", ("Proximal", "Intermediate", "Distal")),
                      ("Middle", ("Proximal", "Intermediate", "Distal")),
                      ("Ring", ("Proximal", "Intermediate", "Distal")),
                      ("Little", ("Proximal", "Intermediate", "Distal"))):
        prev = f"{_s}Hand"
        for _seg in _segs:
            HUMANOID_PARENT[f"{_s}{_f}{_seg}"] = prev
            prev = f"{_s}{_f}{_seg}"

# Filho que define a direção do osso no ajuste (o primeiro que existir).
HUMANOID_CHILD: dict[str, list[str]] = {}
for _h, _p in HUMANOID_PARENT.items():
    if _p is not None:
        HUMANOID_CHILD.setdefault(_p, []).append(_h)
for _s in ("left", "right"):
    HUMANOID_CHILD[f"{_s}Hand"] = [f"{_s}MiddleProximal", f"{_s}IndexProximal", f"{_s}RingProximal"]
    HUMANOID_CHILD[f"{_s}Shoulder"] = [f"{_s}UpperArm"]

# Tronco: ajuste só na vertical (as juntas do tronco do Skyrim ficam perto das
# costas; girar o tronco para elas entortaria a barriga e o quadril).
TORSO = ["hips", "spine", "chest", "upperChest", "neck", "head"]

# Regiões (para não transferir pesos de um braço para o tronco, etc.).
def region(skyrim_bone: str) -> str:
    b = skyrim_bone
    if "Head" in b or "Neck" in b:
        return "head"
    for S, side in (("L", "l"), ("R", "r")):
        if b.startswith(f"NPC {S} "):
            if any(k in b for k in ("Thigh", "Calf", "Foot", "Toe")):
                return side + "leg"
            if "Clavicle" in b:
                return "torso"
            return side + "arm"
    return "torso"


# Slots de corpo (BSDismemberSkinInstance / BOD2): 30 cabeça, 31 cabelo,
# 32 corpo, 33 mãos, 37 pés.
SLOT_HEAD, SLOT_HAIR, SLOT_BODY, SLOT_HANDS, SLOT_FEET = 30, 31, 32, 33, 37


def slot_for_bone(skyrim_bone: str) -> int:
    b = skyrim_bone
    if "Head" in b or "Neck" in b:
        return SLOT_HEAD
    if "Hand" in b or "Finger" in b:
        return SLOT_HANDS
    if "Foot" in b or "Toe" in b:
        return SLOT_FEET
    return SLOT_BODY
