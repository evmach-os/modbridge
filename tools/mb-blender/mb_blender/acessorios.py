"""Acessórios prontos e pontos do corpo: quem mede é o Blender, não a IA.

Um modelo pequeno escolhe bem de uma lista, mas erra conta de metros. Aqui ele diz *o quê* e *onde* ("chapeu_de_bruxa", "peito") e o
tamanho e a posição saem do corpo que está na cena. Tudo no espaço do esqueleto, na pose de repouso: a peça acompanha o osso.
"""

from __future__ import annotations

import math

import bmesh
import bpy
from mathutils import Matrix, Vector

from . import character as ch
from .executor import OpError

# ponto -> osso que ele acompanha
POINTS = {
    "topo_da_cabeca": "head", "testa": "head", "rosto": "head", "peito": "spine_03", "costas": "spine_03", "barriga": "spine_01",
    "cintura": "spine_01", "ombro_esquerdo": "clavicle_l", "ombro_direito": "clavicle_r", "mao_esquerda": "hand_l", "mao_direita": "hand_r",
    "antebraco_esquerdo": "lowerarm_l", "antebraco_direito": "lowerarm_r",
}


class Measured:
    """As medidas de um personagem, em metros, na pose de repouso."""

    def __init__(self, rig):
        self.rig = rig
        self.bones = rig.data.bones
        self.body = self._points("corpo")
        # a roupa conta: um acessório no peito encosta no tecido, não na pele por baixo dele
        self.skin = self.body + self._points("roupa", "neutra")
        if not self.body:
            raise OpError("O personagem está sem corpo: crie um com criar_corpo.")
        eyes = self._points("olhos")
        self.eyes = sum(p.z for p in eyes) / len(eyes) if eyes else self.bone("head").z + 0.07
        # o contorno onde um chapéu assenta: acima das orelhas
        head = [p for p in self.body if p.z > self.eyes + 0.035 and abs(p.x) < 0.13]
        self.lo = Vector(min(p[i] for p in head) for i in range(3))
        self.hi = Vector(max(p[i] for p in head) for i in range(3))
        self.width, self.depth = self.hi.x - self.lo.x, self.hi.y - self.lo.y
        # a pele coberta pela roupa pode estar cortada: a altura conta tudo o que se vê
        everything = self.skin + self._points("sapato")
        self.height = max(p.z for p in self.body) - min(p.z for p in everything)

    def _points(self, *roles) -> list[Vector]:
        """Vértices visíveis, com a pose desligada enquanto mede."""
        data, before = self.rig.data, self.rig.data.pose_position
        inverse, out = self.rig.matrix_world.inverted(), []
        data.pose_position = "REST"
        bpy.context.view_layer.update()
        try:
            deps = bpy.context.evaluated_depsgraph_get()
            for o in ch.owned(self.rig, *roles):
                if o.type != "MESH":
                    continue
                done = o.evaluated_get(deps)
                mesh, world = done.to_mesh(), inverse @ o.matrix_world
                out += [world @ v.co for v in mesh.vertices]
                done.to_mesh_clear()
        finally:
            data.pose_position = before
            bpy.context.view_layer.update()
        return out

    def bone(self, name: str) -> Vector:
        found = self.bones.get(name)
        if found is None:
            raise OpError(f"O esqueleto não tem o osso {name}.")
        return found.head_local.copy()

    def _near(self, x: float, z: float, reach: float = 0.03) -> list[Vector]:
        for grow in (1, 2, 4):
            found = [p for p in self.skin if abs(p.x - x) < reach * grow and abs(p.z - z) < reach * grow]
            if found:
                return found
        raise OpError("Não achei a superfície do corpo nesse ponto.")

    def front(self, x: float, z: float) -> Vector:
        return Vector((x, min(p.y for p in self._near(x, z)), z))

    def back(self, x: float, z: float) -> Vector:
        return Vector((x, max(p.y for p in self._near(x, z)), z))

    def point(self, name: str) -> tuple[Vector, Matrix]:
        """O ponto e a orientação: o Z local sai do corpo; o Y local aponta para cima (ou para trás, no topo da cabeça)."""
        middle = (self.lo + self.hi) / 2
        ahead, behind = _frame((0, -1, 0), (0, 0, 1)), _frame((0, 1, 0), (0, 0, 1))
        if name == "topo_da_cabeca":
            return Vector((middle.x, middle.y, self.hi.z)), Matrix.Identity(3)
        if name == "testa":
            return self.front(middle.x, self.eyes + 0.045), ahead
        if name == "rosto":
            return self.front(middle.x, self.eyes), ahead
        if name in ("peito", "costas"):
            chest = (self.bone("spine_03").z + self.bone("neck_01").z) / 2
            return (self.front(0.0, chest), ahead) if name == "peito" else (self.back(0.0, chest), behind)
        if name in ("barriga", "cintura"):
            return self.front(0.0, self.bone("spine_01").z + 0.04), ahead
        side = -1 if name.endswith("direito") or name.endswith("direita") else 1
        if name.startswith("ombro"):
            joint = self.bone("upperarm_l" if side > 0 else "upperarm_r")
            top = max((p.z for p in self.skin if abs(p.x - joint.x) < 0.03 and abs(p.y - joint.y) < 0.05), default=joint.z)
            return Vector((joint.x, joint.y, top)), Matrix.Identity(3)
        if name.startswith("mao"):
            hand, finger = self.bone(POINTS[name]), self.bones.get("middle_01_" + POINTS[name][-1])
            # o que se segura atravessa a palma e aponta para a frente
            return ((hand + finger.head_local) / 2 if finger else hand), _frame((0, -1, 0), (0, 0, 1))
        if name.startswith("antebraco"):
            start, end = self.bone(POINTS[name]), self.bone("hand_l" if side > 0 else "hand_r")
            along = (end - start).normalized()
            outward = Vector((0, -1, 0)).cross(along) * -side
            outward = outward if outward.x * side > 0 else -outward
            return (start + end) / 2 + outward.normalized() * 0.05, _frame(outward, -along)
        raise OpError(f"Ponto desconhecido: {name}. Use: {', '.join(POINTS)}.")

    def gap(self, mesh) -> float:
        """A menor distância entre a peça e o corpo (amostra: basta para saber se ficou solta no ar). Conta também o meio das
        arestas: um cabo comprido só tem vértices nas pontas."""
        ends = [(mesh.vertices[e.vertices[0]].co, mesh.vertices[e.vertices[1]].co) for e in mesh.edges]
        ends = ends[:: max(1, len(ends) // 150)]
        some = [a.lerp(b, i / 12) for a, b in ends for i in (range(13) if (a - b).length > 0.05 else (0,))]
        skin = self.skin[:: max(1, len(self.skin) // 4000)]
        return min((a - b).length for a in some for b in skin)

    def summary(self) -> dict:
        r = lambda v: round(v, 2)  # noqa: E731
        return {"altura": r(self.height), "largura_da_cabeca": r(self.width), "altura_dos_olhos": r(self.eyes)}


def _frame(out, up) -> Matrix:
    z = Vector(out).normalized()
    x = Vector(up).cross(z).normalized()
    return Matrix((x, z.cross(x), z)).transposed()


class Builder:
    """Junta formas simples numa malha só, com um material por cor."""

    def __init__(self, name: str):
        self.name, self.mesh, self.colors = name, bmesh.new(), []

    def add(self, make, color, metal: float = 0.0, rough: float = 0.6, at=(0, 0, 0), size=(1, 1, 1), turn=None, flat: bool = False) -> None:
        key = (color, metal, rough)
        if key not in self.colors:
            self.colors.append(key)
        before = set(self.mesh.faces)
        verts = make(self.mesh)["verts"]
        matrix = Matrix.Translation(at) @ (turn.to_4x4() if turn else Matrix.Identity(4)) @ Matrix.Diagonal((*size, 1))
        bmesh.ops.transform(self.mesh, matrix=matrix, verts=verts)
        for f in self.mesh.faces:
            if f not in before:
                f.material_index, f.smooth = self.colors.index(key), not flat

    def box(self, color, size, at=(0, 0, 0), **kw):
        self.add(lambda m: bmesh.ops.create_cube(m, size=1), color, size=size, at=at, flat=True, **kw)

    def ball(self, color, size, at=(0, 0, 0), **kw):
        self.add(lambda m: bmesh.ops.create_uvsphere(m, u_segments=20, v_segments=12, radius=0.5), color, size=size, at=at, **kw)

    def cone(self, color, bottom, top, height, at=(0, 0, 0), sides: int = 32, **kw):
        """A base fica em ``at``."""
        self.add(lambda m: bmesh.ops.create_cone(m, cap_ends=True, segments=sides, radius1=bottom, radius2=top, depth=height),
                 color, at=Vector(at) + Vector((0, 0, height / 2)), **kw)

    def ring(self, color, rx, ry, thick, at=(0, 0, 0), tall: float | None = None, turn=None, **kw):
        tall = tall or thick

        def make(m):
            rows = [[m.verts.new((math.cos(a) * (rx + math.cos(b) * thick / 2), math.sin(a) * (ry + math.cos(b) * thick / 2), math.sin(b) * tall / 2))
                     for b in (j * math.tau / 10 for j in range(10))] for a in (i * math.tau / 40 for i in range(40))]
            for i in range(40):
                for j in range(10):
                    m.faces.new((rows[i][j], rows[(i + 1) % 40][j], rows[(i + 1) % 40][(j + 1) % 10], rows[i][(j + 1) % 10]))
            return {"verts": [v for row in rows for v in row]}
        self.add(make, color, at=at, turn=turn, **kw)

    def finish(self, matrix: Matrix):
        data = bpy.data.meshes.new(self.name)
        bmesh.ops.recalc_face_normals(self.mesh, faces=self.mesh.faces)
        self.mesh.to_mesh(data)
        self.mesh.free()
        data.transform(matrix)
        obj = bpy.data.objects.new(self.name, data)
        bpy.context.view_layer.active_layer_collection.collection.objects.link(obj)
        for i, (color, metal, rough) in enumerate(self.colors):
            mat = bpy.data.materials.new(f"{self.name}_{i + 1}")
            mat.use_nodes = True
            bsdf = next(n for n in mat.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
            bsdf.inputs["Base Color"].default_value = (*ch.linear(color), 1.0)
            bsdf.inputs["Metallic"].default_value, bsdf.inputs["Roughness"].default_value = metal, rough
            mat["mb_roughness"] = rough
            data.materials.append(mat)
        return obj


BLACK, GOLD, STEEL, LEATHER, BLOOD = (0.05, 0.05, 0.06), (0.85, 0.62, 0.2), (0.72, 0.74, 0.78), (0.25, 0.14, 0.08), (0.42, 0.01, 0.01)
WOOD, WHITE = (0.36, 0.22, 0.12), (0.93, 0.93, 0.95)


def _blade(b: Builder, m: Measured, color, blade: float, wide: float, stuck: bool, bloody: bool) -> None:
    """Cabo em volta da origem e lâmina para +Z; cravada, vira ao contrário: a lâmina entra e o cabo fica para fora."""
    grip, guard = 0.10 + wide, wide * 3.2
    inside = blade * 0.55 if stuck else 0.0
    start = grip / 2
    flip = Matrix.Rotation(math.pi, 3, "X")
    # cravada: o ponto do corpo (z = 0) fica no meio da lâmina
    place = (lambda z: (blade + start - inside) - z) if stuck else (lambda z: z)
    turn = flip if stuck else None
    part = lambda lo, hi: (0, 0, (place(lo) + place(hi)) / 2)  # noqa: E731
    b.add(lambda k: bmesh.ops.create_cone(k, cap_ends=True, segments=20, radius1=0.013, radius2=0.013, depth=grip), LEATHER, at=part(-start, start), rough=0.7)
    b.ball(GOLD, (0.036, 0.036, 0.036), at=(0, 0, place(-start - 0.012)), metal=1.0, rough=0.3)
    b.box(GOLD, (guard, 0.022, 0.02), at=(0, 0, place(start + 0.01)), metal=1.0, rough=0.3)
    body = blade * 0.86
    b.box(color, (wide, 0.007, body), at=part(start + 0.02, start + 0.02 + body), metal=1.0, rough=0.25)
    tip = blade - body
    b.add(lambda k: bmesh.ops.create_cone(k, cap_ends=True, segments=4, radius1=0.5, radius2=0.01, depth=1), color, metal=1.0, rough=0.25,
          at=part(start + 0.02 + body, start + 0.02 + blade), size=(wide, 0.007, tip), turn=turn, flat=True)
    if bloody:
        if stuck:
            b.box(BLOOD, (wide * 1.06, 0.0085, blade * 0.22), at=(0, 0, blade * 0.11), rough=0.2)
            b.ball(BLOOD, (0.075, 0.085, 0.012), rough=0.25)
            b.ball(BLOOD, (0.022, 0.10, 0.010), at=(0.008, -0.06, 0), rough=0.25)
        else:
            b.box(BLOOD, (wide * 1.06, 0.0085, blade * 0.4), at=part(start + blade * 0.5, start + blade * 0.9), rough=0.2)


def _witch(b, m, c, o):
    r = max(m.width, m.depth) / 2 + 0.018
    b.cone(c, r * 2.15, r * 2.1, 0.010, at=(0, 0, -0.065), sides=48)
    b.cone(c, r, r * 0.52, 0.19, at=(0, 0, -0.06), sides=40)
    b.cone(c, r * 0.52, 0.006, 0.19, at=(0, 0, 0.125), sides=40, turn=None)
    b.ring(o or (0.45, 0.2, 0.6), r * 0.99, r * 0.99, 0.012, tall=0.045, at=(0, 0, -0.032))


def _top_hat(b, m, c, o):
    r = max(m.width, m.depth) / 2 + 0.016
    b.cone(c, r * 1.55, r * 1.55, 0.010, at=(0, 0, -0.06), sides=48)
    b.cone(c, r, r * 1.08, 0.20, at=(0, 0, -0.055), sides=48, rough=0.3)
    b.ring(o or (0.5, 0.05, 0.08), r, r, 0.012, tall=0.035, at=(0, 0, -0.03))


def _crown(b, m, c, o):
    rx, ry = m.width / 2 + 0.012, m.depth / 2 + 0.012
    b.ring(c, rx, ry, 0.010, tall=0.05, at=(0, 0, -0.045), metal=1.0, rough=0.25)
    for i in range(8):
        a = i * math.tau / 8 + math.tau / 16
        at = (math.cos(a) * rx, math.sin(a) * ry, -0.025)
        b.cone(c, 0.022, 0.003, 0.055, at=at, sides=12, metal=1.0, rough=0.25)
        b.ball(o or (0.7, 0.05, 0.1), (0.014, 0.014, 0.014), at=(at[0] * 1.06, at[1] * 1.06, -0.045), rough=0.15)


def _horns(b, m, c, o):
    for s in (-1, 1):
        at, tilt = Vector((s * m.width * 0.30, -m.depth * 0.18, -0.035)), 0.35
        for i in range(6):
            r = 0.022 * (1 - i / 6.5)
            turn = Matrix.Rotation(s * (tilt - i * 0.13), 3, "Y") @ Matrix.Rotation(0.12 * i, 3, "X")
            step = turn @ Vector((0, 0, 0.028))
            b.add(lambda k, r=r: bmesh.ops.create_cone(k, cap_ends=True, segments=20, radius1=r, radius2=max(0.001, r - 0.0035 if i < 5 else 0.001), depth=0.034),
                  c, at=at + step / 2, turn=turn, rough=0.35)
            at += step


def _halo(b, m, c, o):
    b.ring(c, m.width * 0.62, m.width * 0.62, 0.012, at=(0, 0, 0.07), metal=0.8, rough=0.2)


def _glasses(b, m, c, o):
    r, gap = m.width * 0.155, m.width * 0.20
    side = max(abs(p.x) for p in m.body if abs(p.z - m.eyes) < 0.02 and p.y < (m.lo.y + m.hi.y) / 2 and abs(p.x) < 0.13) + 0.004
    for s in (-1, 1):
        b.ring(c, r, r * 0.85, 0.005, at=(s * gap, 0, 0.012), metal=0.6, rough=0.3)
        b.box(c, (0.004, 0.006, m.depth * 0.55), at=(s * side, r * 0.3, 0.012 - m.depth * 0.275), rough=0.3)
        b.box(c, (side - gap - r, 0.006, 0.004), at=(s * (side + gap + r) / 2, r * 0.3, 0.012), rough=0.3)
    b.box(c, (2 * (gap - r), 0.005, 0.005), at=(0, 0, 0.013), rough=0.3)


def _shield(b, m, c, o):
    b.cone(c, 0.24, 0.235, 0.018, sides=48, rough=0.5)
    b.ring(o or STEEL, 0.24, 0.24, 0.026, at=(0, 0, 0.01), metal=1.0, rough=0.3)
    b.ball(o or STEEL, (0.12, 0.12, 0.07), at=(0, 0, 0.02), metal=1.0, rough=0.3)


def _staff(b, m, c, o):
    b.cone(c, 0.016, 0.013, 1.5, at=(0, 0, -0.75), sides=16, rough=0.8)
    b.ball(o or (0.25, 0.55, 0.95), (0.09, 0.09, 0.09), at=(0, 0, 0.79), rough=0.08)


def _backpack(b, m, c, o):
    b.ball(c, (0.30, 0.36, 0.20), at=(0, -0.08, 0.08), rough=0.8)
    b.ball(o or LEATHER, (0.20, 0.16, 0.10), at=(0, -0.13, 0.17), rough=0.8)


def _belt(b, m, c, o):
    """No espaço do corpo: segue o contorno da cintura."""
    low, high = m.bone("spine_01").z, m.bone("spine_03").z
    rings = [(z, [p for p in m.skin if abs(p.z - z) < 0.015 and abs(p.x) < 0.22]) for z in (low + (high - low) * i / 12 for i in range(13))]
    rings = [(z, r) for z, r in rings if len(r) >= 8]
    if not rings:
        raise OpError("Não achei o contorno da cintura.")
    z, ring = min(rings, key=lambda r: max(p.x for p in r[1]) - min(p.x for p in r[1]))     # onde a cintura é mais fina
    lo, hi = Vector(min(p[i] for p in ring) for i in range(3)), Vector(max(p[i] for p in ring) for i in range(3))
    mid = (lo + hi) / 2
    b.ring(c, (hi.x - lo.x) / 2 + 0.006, (hi.y - lo.y) / 2 + 0.006, 0.010, tall=0.042, at=(mid.x, mid.y, z), rough=0.55)
    b.box(o or GOLD, (0.052, 0.012, 0.050), at=(mid.x, lo.y - 0.010, z), metal=1.0, rough=0.3)


# nome -> (função, ponto padrão, cor padrão)
ITEMS = {
    "chapeu_de_bruxa": (_witch, "topo_da_cabeca", BLACK), "cartola": (_top_hat, "topo_da_cabeca", BLACK),
    "coroa": (_crown, "topo_da_cabeca", GOLD), "chifres": (_horns, "topo_da_cabeca", (0.12, 0.08, 0.07)),
    "aureola": (_halo, "topo_da_cabeca", GOLD), "oculos": (_glasses, "rosto", BLACK), "cinto": (_belt, "cintura", LEATHER),
    "espada": (None, "mao_direita", STEEL), "adaga": (None, "mao_direita", STEEL), "escudo": (_shield, "antebraco_esquerdo", WOOD),
    "cajado": (_staff, "mao_direita", WOOD), "mochila": (_backpack, "costas", LEATHER),
}
HEAD_ONLY = ("chapeu_de_bruxa", "cartola", "coroa", "chifres", "aureola", "oculos", "cinto")


def build(rig, kind: str, where: str, color, detail, scale: float, stuck: bool, bloody: bool):
    """Monta e encaixa. Devolve (objeto, osso, ponto, medidas)."""
    maker, default, base = ITEMS[kind]
    where = default if kind in HEAD_ONLY else (where or ("peito" if stuck else default))
    m = Measured(rig)
    b = Builder(kind)
    if kind in ("espada", "adaga"):
        # na mão não há onde cravar
        stuck = stuck and not where.startswith("mao")
        blade, wide = (0.78, 0.045) if kind == "espada" else (0.22, 0.028)
        _blade(b, m, color or base, blade, wide, stuck, bloody)
    else:
        maker(b, m, color or base, detail)
    if kind == "cinto":
        matrix = Matrix.Identity(4)
    else:
        at, turn = m.point(where)
        if kind in ("espada", "adaga") and not stuck and not where.startswith("mao"):
            # guardada junto do corpo: deitada na superfície, com a lâmina para baixo
            at, turn = at + turn @ Vector((0, 0, 0.02)), turn @ Matrix.Rotation(math.radians(90), 3, "X")
        if kind == "cajado":
            turn = Matrix.Identity(3)       # em pé, como apoio
        matrix = Matrix.Translation(at) @ turn.to_4x4() @ Matrix.Scale(scale, 4)
        if kind in ("chapeu_de_bruxa", "cartola"):
            # a cabeça é mais funda que larga: o chapéu acompanha
            matrix = matrix @ Matrix.Diagonal((min(1.0, max(0.75, (m.width + 0.03) / (m.depth + 0.03))), 1, 1, 1))
    return b.finish(matrix), POINTS[where], where, m
