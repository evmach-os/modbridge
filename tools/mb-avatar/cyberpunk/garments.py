"""Roupas como malhas próprias, sobre o humano do MPFB.

Técnicas:
- Peças justas (corpete, macacão, camisa, calça, luvas, canos de bota): cópia das
  faces do corpo da região, afastadas pela normal; herdam UV e pesos do corpo
  e "acompanham as curvas" porque partem da própria pele. Espessura com
  Solidify (só a borda), atributo ``edge`` (distância até a borda, para
  bainhas, pespontos e bordados no material).
- Peças soltas (saias, abas do casaco, gola, lapelas, volumes de ombro):
  malhas novas; as que caem usam a simulação de tecido do Blender (cloth, poucos
  quadros, corpo como colisor) e depois recebem pesos explícitos (pelve → coxas)
  suavizados, para não atravessar as pernas.
- Acessórios (cintos, alças, fivelas, coldre, salto): sólidos com
  chanfro.
A pele do corpo coberta por roupa é apagada (menos triângulos, nada atravessa).
Materiais: ``recipes`` (shaders.py) assados depois em textura.

Coordenadas do Blender: +Z em cima; o MPFB olha para -Y; a esquerda do
personagem é +X.
"""

from __future__ import annotations

import heapq
import math

import bmesh
import bpy
import numpy as np
from mathutils import Vector, kdtree

_RNG = np.random.default_rng(20261221)


def _image(name: str, rgba: np.ndarray, non_color: bool = False) -> bpy.types.Image:
    h, w = rgba.shape[:2]
    img = bpy.data.images.new(name, w, h, alpha=True)
    img.pixels.foreach_set(np.ascontiguousarray(rgba[::-1], np.float32).ravel())
    if non_color:
        img.colorspace_settings.name = "Non-Color"
    img.pack()
    return img


# ---------------------------------------------------------------------------
# Corpo
# ---------------------------------------------------------------------------
def region(bone: str) -> str:
    b = bone.lower()
    if b == "head":
        return "head"
    if b.startswith("neck"):
        return "neck"
    if b.startswith(("spine", "clavicle")):
        return "torso"
    if b in ("pelvis", "root"):
        return "pelvis"
    if b.startswith("upperarm"):
        return "uarm"
    if b.startswith("lowerarm"):
        return "larm"
    if b.startswith("hand"):
        return "hand"
    if b.startswith(("thumb", "index", "middle", "ring", "pinky")):
        return "finger_" + b.split("_")[1]
    if b.startswith("thigh"):
        return "thigh"
    if b.startswith("calf"):
        return "calf"
    if b.startswith(("foot", "ball")):
        return "foot"
    return "torso"


def bone_head(rig, name: str) -> Vector:
    return rig.matrix_world @ rig.data.bones[name].head_local


class Body:
    """Corpo do MPFB na forma final (antes de qualquer roupa): posições,
    normais, pesos e regiões por vértice, mais pontos de referência."""

    def __init__(self, h, rig):
        self.h, self.rig = h, rig
        deform = {b.name for b in rig.data.bones if b.use_deform}
        names = {g.index: g.name for g in h.vertex_groups}
        self.W = []
        for v in h.data.vertices:
            ws = [(names[g.group], g.weight) for g in v.groups if names.get(g.group) in deform and g.weight > 0]
            s = sum(w for _, w in ws) or 1.0
            self.W.append([(b, w / s) for b, w in ws])
        self.dom = [max(ws, key=lambda x: x[1])[0] if ws else "pelvis" for ws in self.W]
        self.reg = [region(d) for d in self.dom]
        mw = h.matrix_world
        self.P = [mw @ v.co for v in h.data.vertices]
        self.N = [(mw.to_3x3() @ v.normal).normalized() for v in h.data.vertices]
        self.kd = kdtree.KDTree(len(self.P))
        for i, p in enumerate(self.P):
            self.kd.insert(p, i)
        self.kd.balance()
        b = lambda n: bone_head(rig, n)
        self.knee_l, self.knee_r = b("calf_l"), b("calf_r")
        self.knee = (self.knee_l.z + self.knee_r.z) / 2
        self.ankle = (b("foot_l").z + b("foot_r").z) / 2
        self.hip = b("pelvis").z
        self.thigh_top = (b("thigh_l").z + b("thigh_r").z) / 2
        self.waist = (b("spine_01").z + b("spine_02").z) / 2
        self.chest = b("spine_03").z
        self.neck = b("neck_01").z
        self.head = b("head").z
        self.shoulder_l, self.shoulder_r = b("upperarm_l"), b("upperarm_r")
        self.elbow_l, self.elbow_r = b("lowerarm_l"), b("lowerarm_r")
        self.wrist_l, self.wrist_r = b("hand_l"), b("hand_r")
        front = [p for p, r in zip(self.P, self.reg) if r == "torso" and abs(p.x) < 0.12]
        apex = min(front, key=lambda p: p.y)
        self.bust_z, self.front_y = apex.z, apex.y
        self.collider = None

    def side(self, i: int) -> int:
        return 1 if self.P[i].x > 0 else -1

    def section(self, z0: float, regions: set[str], band: float = 0.012, side: int = 0):
        pts = []
        for _ in range(4):
            pts = [p for p, r in zip(self.P, self.reg) if abs(p.z - z0) < band and r in regions
                   and (side == 0 or (p.x > 0) == (side > 0))]
            if len(pts) >= 6:
                break
            band *= 2
        if not pts:
            raise RuntimeError(f"seção vazia em z={z0:.3f} {regions}")
        xs, ys = [p.x for p in pts], [p.y for p in pts]
        return (min(xs) + max(xs)) / 2, (min(ys) + max(ys)) / 2, (max(xs) - min(xs)) / 2, (max(ys) - min(ys)) / 2

    def outline(self, z0: float, regions: set[str], band: float = 0.012):
        """Contorno convexo (casca 2D) do corpo na altura z0: o tecido passa por fora
        e faz ponte entre as pernas, sem virar tubo elíptico."""
        pts = []
        for _ in range(4):
            pts = [(p.x, p.y) for p, r in zip(self.P, self.reg) if abs(p.z - z0) < band and r in regions]
            if len(pts) >= 8:
                break
            band *= 2
        if len(pts) < 3:
            raise RuntimeError(f"contorno vazio em z={z0:.3f}")
        pts = sorted(set(pts))

        def cross(o, a, b):
            return (a[0] - o[0]) * (b[1] - o[1]) - (a[1] - o[1]) * (b[0] - o[0])
        lo, up = [], []
        for q in pts:
            while len(lo) >= 2 and cross(lo[-2], lo[-1], q) <= 0:
                lo.pop()
            lo.append(q)
        for q in reversed(pts):
            while len(up) >= 2 and cross(up[-2], up[-1], q) <= 0:
                up.pop()
            up.append(q)
        hull = lo[:-1] + up[:-1]
        xs, ys = [q[0] for q in pts], [q[1] for q in pts]
        return (min(xs) + max(xs)) / 2, (min(ys) + max(ys)) / 2, hull

    @staticmethod
    def hull_radius(hull, cx: float, cy: float, a_deg: float) -> float:
        """Distância do centro até a casca na direção a (0 = frente, 90 = esquerda)."""
        ar = math.radians(a_deg)
        dx, dy = math.sin(ar), -math.cos(ar)
        best = 0.0
        n = len(hull)
        for k in range(n):
            (x1, y1), (x2, y2) = hull[k], hull[(k + 1) % n]
            ex, ey = x2 - x1, y2 - y1
            den = dx * ey - dy * ex
            if abs(den) < 1e-12:
                continue
            t = ((x1 - cx) * ey - (y1 - cy) * ex) / den
            u = ((x1 - cx) * dy - (y1 - cy) * dx) / den
            if t > 0 and -1e-6 <= u <= 1 + 1e-6:
                best = max(best, t)
        return best

    def arm_dist(self, p: Vector) -> float:
        """Distância ao eixo do braço (ombro → cotovelo) do lado de p."""
        A, E = (self.shoulder_l, self.elbow_l) if p.x > 0 else (self.shoulder_r, self.elbow_r)
        d = (E - A).normalized()
        A = A - d * 0.02
        t = max(0.0, min((E - A).length, (p - A).dot(d)))
        return (p - (A + d * t)).length

    def along_arm(self, p: Vector, side: int) -> float:
        """Distância (com sinal) ao longo do braço a partir do cotovelo, positiva para o ombro."""
        e, s = (self.elbow_l, self.shoulder_l) if side > 0 else (self.elbow_r, self.shoulder_r)
        return (p - e).dot((s - e).normalized())

    def make_collider(self) -> None:
        """Cópia do corpo como colisor da simulação de tecido."""
        me = self.h.data.copy()
        col = bpy.data.objects.new("mb_collider", me)
        bpy.context.collection.objects.link(col)
        col.modifiers.new("Collision", "COLLISION")
        col.collision.thickness_outer = 0.006
        col.collision.cloth_friction = 8.0
        self.collider = col


# ---------------------------------------------------------------------------
# Construção
# ---------------------------------------------------------------------------
def _link_rigged(obj, rig) -> None:
    obj.parent = rig
    if not any(m.type == "ARMATURE" for m in obj.modifiers):
        mod = obj.modifiers.new("Armature", "ARMATURE")
        mod.object = rig


def new_rigged(name: str, verts, faces, uvs, weights, rig, material=None) -> bpy.types.Object:
    """Malha nova presa ao rig (modificador Armature + grupos de vértice)."""
    me = bpy.data.meshes.new(name)
    me.from_pydata([tuple(v) for v in verts], [], faces)
    me.update()
    uvl = me.uv_layers.new(name="UVMap")
    for poly in me.polygons:
        for li, vi in zip(poly.loop_indices, poly.vertices):
            uvl.data[li].uv = uvs[vi]
        poly.use_smooth = True
    obj = bpy.data.objects.new(name, me)
    bpy.context.collection.objects.link(obj)
    _link_rigged(obj, rig)
    set_weights(obj, weights)
    if material is not None:
        me.materials.append(material)
    return obj


def set_weights(obj, weights) -> None:
    for g in list(obj.vertex_groups):
        obj.vertex_groups.remove(g)
    groups = {}
    for vi, ws in enumerate(weights):
        for bn, w in ws:
            if w <= 1e-4:
                continue
            if bn not in groups:
                groups[bn] = obj.vertex_groups.new(name=bn)
            groups[bn].add([vi], w, "REPLACE")


def get_weights(obj) -> list[list[tuple[str, float]]]:
    names = {g.index: g.name for g in obj.vertex_groups}
    return [[(names[g.group], g.weight) for g in v.groups if g.weight > 0] for v in obj.data.vertices]


def _adjacency(me) -> list[list[int]]:
    adj = [[] for _ in me.vertices]
    for e in me.edges:
        a, b = e.vertices
        adj[a].append(b)
        adj[b].append(a)
    return adj


def smooth_weights(obj, iterations: int, keep: float = 0.5, limit: int = 4) -> None:
    """Média com os vizinhos (``keep`` do próprio valor), normaliza e limita a ``limit`` ossos."""
    W = [dict(ws) for ws in get_weights(obj)]
    adj = _adjacency(obj.data)
    for _ in range(iterations):
        new = []
        for i, ws in enumerate(W):
            acc = {b: w * keep for b, w in ws.items()}
            nb = adj[i]
            if nb:
                f = (1 - keep) / len(nb)
                for j in nb:
                    for b, w in W[j].items():
                        acc[b] = acc.get(b, 0.0) + w * f
            else:
                acc = dict(ws)
            new.append(acc)
        W = new
    out = []
    for ws in W:
        top = sorted(ws.items(), key=lambda x: -x[1])[:limit]
        s = sum(w for _, w in top) or 1.0
        out.append([(b, w / s) for b, w in top])
    set_weights(obj, out)


def weights_from_body(obj, body: Body, k: int = 8, smooth: int = 2) -> None:
    """Pesos do corpo mais próximo (média ponderada de ``k`` vértices) + suavização."""
    out = []
    for v in obj.data.vertices:
        acc = {}
        tot = 0.0
        for _co, i, d in body.kd.find_n(obj.matrix_world @ v.co, k):
            f = 1.0 / (d + 0.004) ** 2
            tot += f
            for b, w in body.W[i]:
                acc[b] = acc.get(b, 0.0) + w * f
        out.append([(b, w / tot) for b, w in acc.items()])
    set_weights(obj, out)
    if smooth:
        smooth_weights(obj, smooth)


def set_attr(obj, name: str, values) -> None:
    me = obj.data
    a = me.attributes.get(name) or me.attributes.new(name, "FLOAT", "POINT")
    if isinstance(values, (int, float)):
        values = [float(values)] * len(me.vertices)
    a.data.foreach_set("value", list(map(float, values)))


def edge_distance(obj, name: str = "edge") -> None:
    """Distância (pela malha) até a borda aberta mais próxima, por vértice."""
    me = obj.data
    adj = [[] for _ in me.vertices]
    count = {}
    for poly in me.polygons:
        vs = list(poly.vertices)
        for a, b in zip(vs, vs[1:] + vs[:1]):
            key = (min(a, b), max(a, b))
            count[key] = count.get(key, 0) + 1
    dist = [1.0] * len(me.vertices)
    heap = []
    for (a, b), c in count.items():
        la = (me.vertices[a].co - me.vertices[b].co).length
        adj[a].append((b, la))
        adj[b].append((a, la))
        if c == 1:
            for v in (a, b):
                if dist[v] > 0:
                    dist[v] = 0.0
                    heap.append((0.0, v))
    heapq.heapify(heap)
    while heap:
        d, v = heapq.heappop(heap)
        if d > dist[v]:
            continue
        for u, l in adj[v]:
            nd = d + l
            if nd < dist[u]:
                dist[u] = nd
                heapq.heappush(heap, (nd, u))
    set_attr(obj, name, [min(x, 1.0) for x in dist])


def shell(body: Body, name: str, region_ok, offset, keep=None) -> bpy.types.Object:
    """Cópia das faces do corpo da região (``region_ok(i)`` em todos os vértices),
    afastadas pela normal ``offset(i)``. ``keep(p) -> float`` (positivo = fica)
    recorta a peça por uma curva suave (decotes, bainhas, recortes) em vez de
    seguir as faces do corpo em degraus."""
    src = body.h
    me = src.data.copy()
    obj = src.copy()
    obj.data = me
    obj.name = name
    bpy.context.collection.objects.link(obj)
    for m in list(obj.modifiers):
        if m.type != "ARMATURE":
            obj.modifiers.remove(m)
    ok = [bool(region_ok(i)) for i in range(len(body.P))]
    kv = [keep(p) if keep else 1.0 for p in body.P]
    bm = bmesh.new()
    bm.from_mesh(me)
    lay = bm.verts.layers.int.new("orig")
    for v in bm.verts:
        v[lay] = v.index
    bm.faces.ensure_lookup_table()
    kill = [f for f in bm.faces if not (all(ok[v.index] for v in f.verts) and any(kv[v.index] > 0 for v in f.verts))]
    bmesh.ops.delete(bm, geom=kill, context="FACES")
    for v in bm.verts:
        i = v[lay]
        v.co = body.P[i] + body.N[i] * offset(i)
    bm.to_mesh(me)
    bm.free()
    me.materials.clear()
    for p in me.polygons:
        p.use_smooth = True
    if keep is not None:
        cut(obj, keep)
    return obj


def smooth_cloth(obj, steps: int = 6) -> None:
    """Alisa o tecido sem encolher a barra: a borda só anda ao longo da própria borda. Tira as rebarbas que empurrar vértice
    por vértice para fora do corpo deixa nas fendas."""
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    links = {v: [e.other_vert(v) for e in v.link_edges if e.is_boundary or not v.is_boundary] for v in bm.verts}
    ends = {v for v in bm.verts if v.is_boundary and len(v.link_faces) == 1}      # cantos da fenda
    for _ in range(steps):
        new = {v: v.co.lerp(sum((n.co for n in near), Vector()) / len(near), 0.5) for v, near in links.items() if near and v not in ends}
        for v, co in new.items():
            v.co = co
    bm.to_mesh(obj.data)
    bm.free()


def fit_waist(obj, body: Body, rest, z_top: float, gap: float, height: float = 0.05) -> None:
    """Cós rente ao corpo e na altura do molde. O envelope redondo da saia e a simulação deixavam o alto dela largo,
    como uma prateleira em volta do quadril, e com a borda ondulada."""
    radii: dict = {}
    for v, r0 in zip(obj.data.vertices, rest):
        w = 1.0 - (z_top - r0.z) / height
        if w <= 0:
            continue
        w = min(1.0, w) ** 2 * (3 - 2 * min(1.0, w))
        key = round(r0.z, 3)
        if key not in radii:
            cx, cy, hull = body.outline(r0.z, {"pelvis", "torso", "thigh"}, band=0.012)
            R = [Body.hull_radius(hull, cx, cy, d) for d in range(360)]
            radii[key] = cx, cy, [max(R[d], sum(R[(d + k) % 360] for k in range(-8, 9)) / 17) for d in range(360)]
        cx, cy, R = radii[key]
        a = math.degrees(math.atan2(r0.x - cx, -(r0.y - cy))) % 360
        d0 = int(a) % 360
        rad = R[d0] * (1 - a % 1) + R[(d0 + 1) % 360] * (a % 1) + gap
        ar = math.radians(a)
        v.co = v.co.lerp(Vector((cx + math.sin(ar) * rad, cy - math.cos(ar) * rad, r0.z)), w)
    obj.data.update()


def push_out(obj, body: Body, min_off: float, k: int = 6) -> None:
    """Empurra para fora do corpo os vértices que ficaram por dentro (ou a menos
    de ``min_off``), usando os ``k`` pontos do corpo mais próximos."""
    for v in obj.data.vertices:
        need = 0.0
        push = Vector()
        for _co, i, _d in body.kd.find_n(v.co, k):
            d = (v.co - body.P[i]).dot(body.N[i])
            if d < min_off and (min_off - d) > need:
                need, push = min_off - d, body.N[i]
        if need > 0:
            v.co += push * need


def cut(obj, f) -> None:
    """Recorta a malha pela curva f(p) = 0 (fica o lado positivo): divide as
    arestas que cruzam a curva no ponto interpolado, divide as faces e apaga o
    lado negativo. A borda segue a curva, não os degraus da malha."""
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    val = {v: f(v.co) for v in bm.verts}
    # Ilhas negativas menores que 2,5 cm não são decote nem manga: é a curva encostando em zero (perto da axila sobrava um
    # triângulo de pele no meio do tecido).
    seen = set()
    for v0 in bm.verts:
        if v0 in seen or val[v0] > 0:
            continue
        isle, queue = [], [v0]
        seen.add(v0)
        while queue:
            v = queue.pop()
            isle.append(v)
            for e in v.link_edges:
                n = e.other_vert(v)
                if n not in seen and val[n] <= 0:
                    seen.add(n)
                    queue.append(n)
        if not any(v.is_boundary for v in isle) and all((v.co - v0.co).length < 0.025 for v in isle):
            for v in isle:
                val[v] = 1e-3
    new = set()
    for e in list(bm.edges):
        a, b = e.verts
        fa, fb = val[a], val[b]
        if (fa > 0) != (fb > 0) and abs(fa - fb) > 1e-12:
            t = fa / (fa - fb)
            if t < 1e-4 or t > 1 - 1e-4:
                continue
            _ne, nv = bmesh.utils.edge_split(e, a, t)
            val[nv] = 0.0
            new.add(nv)
    for face in list(bm.faces):
        vs = [v for v in face.verts if v in new]
        if len(vs) == 2:
            v1, v2 = vs
            if any(v2 in e.verts for e in v1.link_edges):
                continue
            try:
                bmesh.utils.face_split(face, v1, v2)
            except (ValueError, RuntimeError):
                pass
    kill = [fc for fc in bm.faces if sum(val.get(v, 0.0) for v in fc.verts) / len(fc.verts) < 0]
    bmesh.ops.delete(bm, geom=kill, context="FACES")
    bm.to_mesh(obj.data)
    bm.free()


def bridge_bust(obj, body: Body, strength: float = 0.85, band_z: float = 0.09, band: float = 0.004) -> None:
    """Tecido sobre o busto: na frente, entre os seios, o tecido não entra no
    vão; passa em ponte, com leve tensão (``strength`` < 1 deixa uma pequena
    curva entre eles). Por faixa de altura, leva cada vértice da frente para a
    casca convexa da própria peça naquela altura."""
    mw, inv = obj.matrix_world, obj.matrix_world.inverted()
    P = [mw @ v.co for v in obj.data.vertices]
    rows: dict[int, list[int]] = {}
    for i, p in enumerate(P):
        if abs(p.z - body.bust_z) < band_z and p.y < body.front_y + 0.1:
            rows.setdefault(int(round(p.z / band)), []).append(i)

    def cross(o, a, b):
        return (a[0] - o[0]) * (b[1] - o[1]) - (a[1] - o[1]) * (b[0] - o[0])
    for k, idx in rows.items():
        pts = sorted({(P[i].x, P[i].y) for i in idx})
        if len(pts) < 4:
            continue
        lo = []                      # cadeia inferior em y = frente (y menor)
        for q in pts:
            while len(lo) >= 2 and cross(lo[-2], lo[-1], q) <= 0:
                lo.pop()
            lo.append(q)
        for i in idx:
            p = P[i]
            for (x0, y0), (x1, y1) in zip(lo, lo[1:]):
                if x0 <= p.x <= x1 and x1 > x0:
                    yh = y0 + (y1 - y0) * (p.x - x0) / (x1 - x0)
                    if yh < p.y:
                        wz = 1.0 - min(1.0, abs(p.z - body.bust_z) / band_z) ** 2
                        P[i] = Vector((p.x, p.y + (yh - p.y) * strength * wz, p.z))
                    break
    for v, p in zip(obj.data.vertices, P):
        v.co = inv @ p
    obj.data.update()


def round_bust(obj, body: Body, radius: float = 0.085, cap_r: float = 0.057, iterations: int = 3,
               corset: bool = False) -> None:
    """Tecido sobre o busto sem ponta. O seio do corpo tem forma de cone (queda
    quase linear a partir da ponta); o tecido passa por cima num domo: em volta
    do ápice de cada lado, a frente da peça fica no máximo a uma calota
    elipsoidal (raio ``cap_r``; mais cheia embaixo que em cima) que toca o ápice.
    Assim o tecido cobre o volume arredondado, sem marcar a ponta, e depois um
    alisamento leve tira a costura entre a calota e o resto."""
    mw, inv = obj.matrix_world, obj.matrix_world.inverted()
    P = [mw @ v.co for v in obj.data.vertices]
    apex = []     # ápice da PRÓPRIA peça (a calota toca o tecido, não a pele)
    for sgn in (1, -1):
        cand = [p for p in P if p.x * sgn > 0.02 and abs(p.z - body.bust_z) < 0.08 and p.y < body.front_y + 0.06]
        if cand:
            apex.append(min(cand, key=lambda p: p.y))
    if not apex:
        return
    if corset:
        # sustentação de corpete: o ápice recua um pouco (a pele por baixo é removida) e a frente
        # inteira do seio vira um domo liso (parabolóide mais largo), puxando para a calota tanto o
        # que sobra (ponta) quanto o que falta (lados do cone)
        apex = [Vector((a.x, a.y + 0.006, a.z - 0.006)) for a in apex]
        radius, cap_r = 0.11, 0.12
    for v in obj.data.vertices:
        p = mw @ v.co
        best = None
        for a in apex:
            dx, dz = p.x - a.x, p.z - a.z
            if math.hypot(dx, dz) > radius or (p.x * a.x) < 0:
                continue
            dz *= 0.72 if dz < 0 else 1.0          # mais cheio embaixo
            cap = a.y + (dx * dx + dz * dz) / (2 * cap_r)   # frente = -y
            best = cap if best is None else min(best, cap)
        if best is not None and (best < p.y or (corset and p.z > min(a.z for a in apex) - 0.02)):
            d = min(math.hypot(p.x - a.x, p.z - a.z) for a in apex)
            t = 1 - min(1.0, d / radius)
            w = t * t * (3 - 2 * t)
            v.co = inv @ Vector((p.x, p.y + (best - p.y) * w, p.z))
    obj.data.update()
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    sel = [v for v in bm.verts if not v.is_boundary and min((v.co - a).length for a in apex) < radius * 1.1]
    for _ in range(iterations + (3 if corset else 0)):
        bmesh.ops.smooth_vert(bm, verts=sel, factor=0.3, use_axis_x=True, use_axis_y=True, use_axis_z=True)
    bm.to_mesh(obj.data)
    bm.free()


def corset_bust(obj, body: Body, entre: float = 0.176, r: float = 0.080, volume: float = 0.050,
                sobe: float = 0.010) -> None:
    """Busto de corpete no lugar dos cones da pele, com medidas de corpo real: ``entre`` é a distância entre os ápices (tabelas
    de modelagem: 17 a 23 cm), ``r`` o raio da base de cada seio, ``volume`` o quanto ele sai do tórax e ``sobe`` o quanto o
    corpete levanta. Por baixo é cheio e redondo; por cima desce num declive macio desde o colo (não é meia bola); o ápice aponta
    um pouco para fora. No meio os dois se encontram numa curva suave e a borda volta sem degrau ao tecido em volta."""
    mw, inv = obj.matrix_world, obj.matrix_world.inverted()
    P = np.array([mw @ v.co for v in obj.data.vertices])
    sm = lambda t: np.clip(t, 0, 1) ** 2 * (3 - 2 * np.clip(t, 0, 1))
    frente = P[:, 1] < body.front_y + 0.085
    A = []
    for sgn in (1, -1):
        c = P[frente & (P[:, 0] * sgn > 0.03) & (np.abs(P[:, 2] - body.bust_z) < 0.07)]
        if not len(c):
            return
        A.append(c[c[:, 1].argmin()])
    ax, ay, az = entre / 2, np.mean([a[1] for a in A]), np.mean([a[2] for a in A]) + sobe
    alt = []
    for sgn in (1, -1):
        dx, dz = (P[:, 0] - sgn * ax) * sgn, P[:, 2] - az        # dx > 0: para fora
        # calota esférica (a mesma curvatura no seio todo: redondo, sem ponta), esticada para cima no declive do colo
        q = np.sqrt((dx / np.where(dx > 0, 1.12, 1.16)) ** 2 + (dz / np.where(dz > 0, 1.20, 0.94)) ** 2)
        R = (r ** 2 + volume ** 2) / (2 * volume)
        alt.append(np.where(q < r, np.sqrt(np.maximum(R ** 2 - np.minimum(q, r) ** 2, 0)) - (R - volume), 0.0))
    # o tórax por baixo é curvo: recua para os lados (é o que vira o seio um pouco para fora)
    base = ay + volume + 0.55 * np.maximum(np.abs(P[:, 0]) - ax * 0.85, 0) ** 2 / 0.12
    k = 0.012                                                # união lisa: o tecido não entra no vão
    m = np.maximum(alt[0], alt[1])
    h = m + np.maximum(k - np.abs(alt[0] - alt[1]), 0) ** 2 / (4 * k) * sm(np.minimum(*alt) / 0.004)
    ye = base - h
    dentro = sm(m / (volume * 0.45))
    lado = 1 - sm((np.abs(P[:, 0]) - ax - r * 0.62) / (r * 0.50))
    w = dentro * np.where(frente, 1.0, 0.0) * np.maximum(lado, 0)
    # em volta (faixa lisa), a pele em cone que sobrar fora do volume recua para o tórax
    Y = P[:, 1] + (ye - P[:, 1]) * w
    for v, p, y in zip(obj.data.vertices, P, Y):
        v.co = inv @ Vector((p[0], float(y), p[2]))
    obj.data.update()
    zona = [i for i in range(len(P)) if frente[i] and abs(P[i][2] - az) < r * 1.7 and abs(P[i][0]) < ax + r * 1.4]
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    bm.verts.ensure_lookup_table()
    sel = [bm.verts[i] for i in zona if not bm.verts[i].is_boundary]
    for _ in range(6):
        bmesh.ops.smooth_vert(bm, verts=sel, factor=0.35, use_axis_x=False, use_axis_y=True, use_axis_z=False)
    bm.to_mesh(obj.data)
    bm.free()


def caimento(obj, body: Body, entre: float, abaixo: float, lados: float = 0.005) -> None:
    """Tecido de verdade sobre o busto (referência: vestido e manequim de costura): estica em ponte entre os seios (``entre``,
    0 a 1) e desce reto deles até a cintura (``abaixo``), em vez de contornar cada um como pintura; ``lados`` alarga a silhueta
    na altura do busto (m)."""
    def mistura(passo, quanto):
        antes = [v.co.copy() for v in obj.data.vertices]
        passo()
        for v, a in zip(obj.data.vertices, antes):
            v.co = a.lerp(v.co, quanto)
    mistura(lambda: bridge_bust(obj, body, strength=1.0, band_z=0.11), entre)
    mistura(lambda: underbust_bridge(obj, body, body.waist + 0.02, body.bust_z + 0.012), abaixo)
    mw, inv = obj.matrix_world, obj.matrix_world.inverted()
    zona = []
    for v in obj.data.vertices:
        p = mw @ v.co
        if body.arm_dist(p) < 0.055 or abs(p.x) > 0.19:
            continue
        lado = min(1.0, max(0.0, (abs(p.x) - 0.07) / 0.06))
        p.x += math.copysign(lados * lado * math.exp(-((p.z - body.bust_z) / 0.075) ** 2), p.x)
        v.co = inv @ p
        if p.y < body.front_y + 0.12 and body.waist < p.z < body.bust_z + 0.10:
            zona.append(v.index)
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    bm.verts.ensure_lookup_table()
    sel = [bm.verts[i] for i in zona if not bm.verts[i].is_boundary]
    for _ in range(5):
        bmesh.ops.smooth_vert(bm, verts=sel, factor=0.4, use_axis_x=False, use_axis_y=True, use_axis_z=False)
    bm.to_mesh(obj.data)
    bm.free()


def over_skin(obj, body: Body, keep, folga: float = 0.0022, faixa: float = 0.030, alisar: int = 3) -> None:
    """Perto das bordas da peça (``keep(p)`` pequeno) a pele de baixo continua existindo: ali o tecido fica sempre por fora
    dela. Longe das bordas não mexe (a pele some e o tecido pode ter a própria forma)."""
    from mathutils.bvhtree import BVHTree
    bm = bmesh.new()
    bm.from_mesh(body.h.data)
    bm.transform(body.h.matrix_world)
    bm.normal_update()
    pele = BVHTree.FromBMesh(bm)
    bm.free()
    mw, inv = obj.matrix_world, obj.matrix_world.inverted()
    mexidos: set[int] = set()
    for v in obj.data.vertices:
        p = mw @ v.co
        w = 1.0 - min(1.0, max(0.0, (keep(p) - faixa) / faixa))
        if w <= 0.0:
            continue
        q, n, _i, _d = pele.find_nearest(p, 0.04)
        if q is None:
            continue
        falta = folga - (p - q).dot(n)
        if falta > 0.0:
            v.co = inv @ (p + n * falta * w)
            mexidos.add(v.index)
    # alisa em volta do que saiu (senão fica um vinco na divisa)
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    bm.verts.ensure_lookup_table()
    zona = {bm.verts[i] for i in mexidos}
    for _ in range(2):
        zona |= {e.other_vert(v) for v in zona for e in v.link_edges}
    for _ in range(alisar):
        bmesh.ops.smooth_vert(bm, verts=[v for v in zona if not v.is_boundary], factor=0.4, use_axis_x=True, use_axis_y=True, use_axis_z=True)
    bm.to_mesh(obj.data)
    bm.free()
    obj.data.update()


def underbust_bridge(obj, body: Body, z_lo: float, z_hi: float, reach: float = 0.07) -> None:
    """Transição de corpete do busto para a barriga: em cada coluna (x) da frente, o perfil (z, y)
    entre ``z_lo`` e ``z_hi`` vai para o envelope convexo da frente (o tecido passa reto do busto à
    cintura, sem entrar no sulco sob o seio, que virava uma dobra funda em gancho no perfil)."""
    mw, inv = obj.matrix_world, obj.matrix_world.inverted()
    P = [mw @ v.co for v in obj.data.vertices]
    bw = 0.008
    cols: dict[int, list[int]] = {}
    for i, p in enumerate(P):
        if z_lo - 0.02 <= p.z <= z_hi + 0.02 and p.y < body.front_y + 0.12:
            cols.setdefault(int(math.floor(p.x / bw)), []).append(i)

    def envelope(idx):
        pts = sorted(((P[i].z, -P[i].y) for i in idx))     # frente = maior -y
        hull = []
        for q in pts:          # cadeia de cima (maior -y) do casco convexo
            while len(hull) >= 2 and ((hull[-1][0] - hull[-2][0]) * (q[1] - hull[-2][1])
                                      - (hull[-1][1] - hull[-2][1]) * (q[0] - hull[-2][0])) >= 0:
                hull.pop()
            hull.append(q)
        return hull

    new_y = {}
    for k, idx in cols.items():
        hull = envelope(idx)
        if len(hull) < 2:
            continue
        for i in idx:
            p = P[i]
            if not (z_lo <= p.z <= z_hi):
                continue
            for a, b in zip(hull, hull[1:]):
                if a[0] <= p.z <= b[0]:
                    e = a[1] + (b[1] - a[1]) * (p.z - a[0]) / max(b[0] - a[0], 1e-6)
                    break
            else:
                continue
            gap = e - (-p.y)
            if 0 < gap < reach:              # só a superfície da frente (não puxa as costas)
                fade = min(1.0, (p.z - z_lo) / 0.03, (z_hi - p.z) / 0.03)
                new_y[i] = p.y - gap * max(0.0, fade)
    for i, y in new_y.items():
        p = P[i]
        obj.data.vertices[i].co = inv @ Vector((p.x, y, p.z))
    obj.data.update()


def smooth_shell(obj, body: Body, weight, iterations: int = 6, min_off: float = 0.002) -> None:
    """Alisa a peça onde ``weight(p)`` > 0 (o tecido não marca detalhes da pele,
    ponte entre volumes) e garante que fique por fora do corpo."""
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    sel = [v for v in bm.verts if weight(v.co) > 0.01 and not v.is_boundary]
    for _ in range(iterations):
        bmesh.ops.smooth_vert(bm, verts=sel, factor=0.5, use_axis_x=True, use_axis_y=True, use_axis_z=True)
    for v in sel:
        _co, i, _d = body.kd.find(v.co)
        d = (v.co - body.P[i]).dot(body.N[i])
        if d < min_off:
            v.co += body.N[i] * (min_off - d)
    bm.to_mesh(obj.data)
    bm.free()


def orig_index(obj) -> list[int]:
    a = obj.data.attributes.get("orig")
    vals = [0] * len(obj.data.vertices)
    a.data.foreach_get("value", vals)
    return vals


def solidify(obj, thickness: float, rim_only: bool = True, offset: float = -1.0) -> None:
    bpy.context.view_layer.objects.active = obj
    m = obj.modifiers.new("mb_solid", "SOLIDIFY")
    m.thickness = thickness
    m.offset = offset
    m.use_rim_only = rim_only
    m.use_even_offset = True
    _apply(obj, m)


def recalc(obj) -> None:
    """Normais para fora (só em malhas fechadas)."""
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    bm.to_mesh(obj.data)
    bm.free()


def bevel(obj, width: float, segments: int = 2) -> None:
    m = obj.modifiers.new("mb_bevel", "BEVEL")
    m.width = width
    m.segments = segments
    m.limit_method = "ANGLE"
    _apply(obj, m)


def _apply(obj, mod) -> None:
    """Aplica um modificador que esteja depois do Armature (move-o para o topo)."""
    for o in bpy.context.view_layer.objects:
        o.select_set(False)
    obj.select_set(True)
    bpy.context.view_layer.objects.active = obj
    bpy.ops.object.modifier_move_to_index(modifier=mod.name, index=0)
    bpy.ops.object.modifier_apply(modifier=mod.name)


def run(steps):
    """Executa um gerador de etapas até o fim e devolve o resultado dele (modo de lote, sem interface)."""
    while True:
        try:
            next(steps)
        except StopIteration as e:
            return e.value


def simulate(obj, body: Body, pin, frames: int, mass: float = 0.2, tension: float = 15.0,
             bending: float = 0.5, shrink: float = 0.0, air: float = 1.0):
    """Simulação de tecido (gravidade + colisão com o corpo); ``pin`` 0..1 por vértice. Gerador: uma etapa
    por quadro (no Blender aberto, dá para ver o tecido cair)."""
    if body.collider is None:
        body.make_collider()
    g = obj.vertex_groups.new(name="mb_pin")
    for i, w in enumerate(pin):
        if w > 0:
            g.add([i], float(w), "REPLACE")
    mod = obj.modifiers.new("mb_cloth", "CLOTH")
    st = mod.settings
    st.quality = 8
    st.mass = mass
    st.air_damping = air
    st.tension_stiffness = tension
    st.compression_stiffness = tension
    st.shear_stiffness = tension * 0.5
    st.bending_stiffness = bending
    st.vertex_group_mass = "mb_pin"
    st.pin_stiffness = 2.0
    st.shrink_min = shrink
    cs = mod.collision_settings
    cs.use_collision = True
    cs.distance_min = 0.005
    cs.collision_quality = 5
    cs.use_self_collision = False
    mod.point_cache.frame_start = 1
    mod.point_cache.frame_end = frames + 1
    sc = bpy.context.scene
    for f in range(1, frames + 1):
        sc.frame_set(f)
        yield f"tecido: quadro {f} de {frames}"
    dg = bpy.context.evaluated_depsgraph_get()
    ev = obj.evaluated_get(dg)
    m2 = ev.to_mesh()
    co = [v.co.copy() for v in m2.vertices]
    ev.to_mesh_clear()
    obj.modifiers.remove(mod)
    for v, c in zip(obj.data.vertices, co):
        v.co = c
    obj.vertex_groups.remove(g)
    sc.frame_set(1)


def join(objs, name: str) -> bpy.types.Object:
    objs = [o for o in objs if o is not None]
    for o in bpy.context.view_layer.objects:
        o.select_set(False)
    for o in objs:
        o.select_set(True)
    bpy.context.view_layer.objects.active = objs[0]
    if len(objs) > 1:
        bpy.ops.object.join()
    obj = bpy.context.view_layer.objects.active
    obj.name = name
    return obj


def _uv_escala(me, faces) -> float:
    """Tamanho no mapa por metro de malha (raiz da razão das áreas)."""
    if me.is_editmode:
        bpy.ops.object.mode_set(mode="OBJECT")
        try:
            return _uv_escala(me, faces)
        finally:
            bpy.ops.object.mode_set(mode="EDIT")
    uv, a3, a2 = me.uv_layers.active.data, 0.0, 0.0
    for i in (faces if faces is not None else range(len(me.polygons))):
        f = me.polygons[i]
        q = [uv[li].uv for li in f.loop_indices]
        a3 += f.area
        a2 += abs(sum(q[j - 1].x * q[j].y - q[j].x * q[j - 1].y for j in range(len(q)))) / 2
    return math.sqrt(a2 / max(a3, 1e-12))


def smart_uv(obj, margin: float = 0.004) -> None:
    for o in bpy.context.view_layer.objects:
        o.select_set(False)
    obj.select_set(True)
    bpy.context.view_layer.objects.active = obj
    me = obj.data
    while len(me.uv_layers) > 1:
        me.uv_layers.remove(me.uv_layers[-1])
    if not me.uv_layers:
        me.uv_layers.new(name="UVMap")
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.uv.smart_project(angle_limit=math.radians(60), island_margin=margin, scale_to_bounds=False)
    # Uma ilha curva pode dobrar sobre si mesma: duas faces no mesmo lugar da textura, e a pintura de uma sai na outra (mancha).
    # As que se sobrepõem são projetadas de novo, em ilhas próprias, e tudo é reempacotado.
    sync = bpy.context.scene.tool_settings
    antes, sync.use_uv_select_sync = sync.use_uv_select_sync, True
    for angulo in (35, 15, 5):
        bpy.ops.mesh.select_all(action="SELECT")
        bpy.ops.uv.select_overlap()
        bpy.ops.object.mode_set(mode="OBJECT")
        dobradas = [f.index for f in me.polygons if f.select]
        if not dobradas:
            bpy.ops.object.mode_set(mode="EDIT")
            break
        bpy.ops.object.mode_set(mode="EDIT")
        escala = _uv_escala(me, None)
        bpy.ops.uv.smart_project(angle_limit=math.radians(angulo), island_margin=margin, scale_to_bounds=False)
        bpy.ops.object.mode_set(mode="OBJECT")
        k = escala / max(_uv_escala(me, dobradas), 1e-9)          # mesma densidade de textura do resto
        uv = me.uv_layers.active.data
        for i in dobradas:
            for li in me.polygons[i].loop_indices:
                uv[li].uv = uv[li].uv * k + Vector((2.0, 0.0))
        bpy.ops.object.mode_set(mode="EDIT")
        bpy.ops.mesh.select_all(action="SELECT")
        bpy.ops.uv.pack_islands(margin=margin)
    sync.use_uv_select_sync = antes
    bpy.ops.object.mode_set(mode="OBJECT")


def costura(obj) -> None:
    """Fecha a costura de um pano de ``drape`` que dá a volta inteira: junta a primeira e a última coluna."""
    av = [0.0] * len(obj.data.vertices)
    obj.data.attributes["ang"].data.foreach_get("value", av)
    lo, hi = min(av, key=lambda a: abs(a - 180.5)), min(av, key=lambda a: abs(a - 179.5))
    A = [v for v, a in zip(obj.data.vertices, av) if abs(a - lo) < 1e-3]
    B = [v for v, a in zip(obj.data.vertices, av) if abs(a - hi) < 1e-3]
    if len(A) != len(B):
        raise RuntimeError(f"costura: colunas diferentes ({len(A)} e {len(B)})")
    for p, q in zip(A, B):
        m = (p.co + q.co) / 2
        p.co, q.co = m, m
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    bm.verts.ensure_lookup_table()
    bmesh.ops.remove_doubles(bm, verts=[bm.verts[v.index] for v in (*A, *B)], dist=1e-5)
    bm.to_mesh(obj.data)
    bm.free()
    obj.data.update()


def pele_sob(obj, body: Body, zona, fora, folga: float = 0.0045) -> None:
    """Na borda de um decote a pele passa por baixo do tecido: a coberta (``fora(p)`` > 0) recua até ficar atrás dele e a
    aparente acompanha em curva. (Mexer no tecido, como ``over_skin``, desenhava a pele no busto da roupa.)"""
    from mathutils.bvhtree import BVHTree
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    bm.transform(obj.matrix_world)
    pano = BVHTree.FromBMesh(bm)
    bm.free()
    me, mw, inv = body.h.data, body.h.matrix_world, body.h.matrix_world.inverted()
    P = [mw @ v.co for v in me.vertices]
    dentro = [i for i, p in enumerate(P) if zona(p) or (p.y < body.front_y + 0.09 and fora(p) < 0)]
    viz = _adjacency(me)
    recuo, preso = {i: 0.0 for i in dentro}, set()
    for i in dentro:
        if fora(P[i]) <= 0.001:
            continue
        hit, *_ = pano.ray_cast(Vector((P[i].x, body.front_y - 0.3, P[i].z)), Vector((0, 1, 0)))
        if hit is not None:
            recuo[i] = max(0.0, hit.y + folga - P[i].y)
            preso.add(i)
    for _ in range(25):
        novo = {i: sum(recuo.get(j, 0.0) for j in viz[i]) / max(1, len(viz[i])) for i in dentro if i not in preso}
        recuo.update(novo)
    for i in dentro:
        if recuo[i] > 0:
            me.vertices[i].co = inv @ (P[i] + Vector((0, recuo[i], 0)))
    me.update()


def delete_body_faces(body: Body, covered) -> None:
    """Apaga do corpo as faces totalmente cobertas por roupa (``covered[i]``). As que ficam pela metade (na borda da roupa)
    recuam 5 mm no lado coberto: sem isso um canto da pele furava o tecido ao lado da cava."""
    me = body.h.data
    normais = [v.normal.copy() for v in me.vertices]
    for v, n in zip(me.vertices, normais):
        if covered[v.index]:
            v.co = v.co - n * 0.005
    bm = bmesh.new()
    bm.from_mesh(me)
    bm.faces.ensure_lookup_table()
    kill = [f for f in bm.faces if all(covered[v.index] for v in f.verts)]
    bmesh.ops.delete(bm, geom=kill, context="FACES")
    bm.to_mesh(me)
    bm.free()


# ---------------------------------------------------------------------------
# Peças paramétricas
# ---------------------------------------------------------------------------
def band(body: Body, name: str, z: float, regions: set[str], width: float, thick: float, margin: float,
         side: int = 0, tilt: float = 0.0, segs: int = 40) -> bpy.types.Object:
    """Faixa achatada (cinto, alça, cano) em volta de uma seção do corpo."""
    cx, cy, rx, ry = body.section(z, regions, side=side)
    loops = []
    for (dz, dr) in ((-width / 2, 0.0), (width / 2, 0.0), (width / 2, thick), (-width / 2, thick)):
        lp = []
        for k in range(segs):
            a = 2 * math.pi * k / segs
            x = cx + math.sin(a) * (rx + margin + dr)
            y = cy - math.cos(a) * (ry + margin + dr)
            lp.append(Vector((x, y, z + dz + tilt * math.cos(a))))
        loops.append(lp)
    verts = [p for lp in loops for p in lp]
    faces = []
    for li in range(4):
        a0, a1 = li * segs, ((li + 1) % 4) * segs
        for k in range(segs):
            k2 = (k + 1) % segs
            faces.append((a0 + k, a0 + k2, a1 + k2, a1 + k))
    uvs = [((i % segs) / segs, (i // segs) / 4) for i in range(len(verts))]
    W = [body.W[body.kd.find(p)[1]] for p in verts]
    o = new_rigged(name, verts, faces, uvs, W, body.rig)
    recalc(o)
    smooth_weights(o, 2)
    return o


def block(body: Body, name: str, center: Vector, size: Vector, bevel_w: float = 0.003,
          weights=None, rot_z: float = 0.0) -> bpy.types.Object:
    sx, sy, sz = size / 2
    c, s = math.cos(rot_z), math.sin(rot_z)
    verts = []
    for x in (-1, 1):
        for y in (-1, 1):
            for z in (-1, 1):
                lx, ly = x * sx, y * sy
                verts.append(center + Vector((lx * c - ly * s, lx * s + ly * c, z * sz)))
    faces = [(0, 1, 3, 2), (4, 6, 7, 5), (0, 4, 5, 1), (2, 3, 7, 6), (0, 2, 6, 4), (1, 5, 7, 3)]
    uvs = [((i & 1) * 1.0, ((i >> 1) & 1) * 1.0) for i in range(8)]
    W = [weights or body.W[body.kd.find(center)[1]]] * 8
    o = new_rigged(name, verts, faces, uvs, W, body.rig)
    recalc(o)
    if bevel_w:
        bevel(o, bevel_w, 2)
    return o


def drape(body: Body, name: str, z_top: float, length, hem, gap_deg=(), cols: int = 96, rows: int = 22,
          margin: float = 0.006, leg_margin: float = 0.02, flare=None, taper: float = 0.0,
          hull: bool = True, round_hull: bool = False, torce=None, prumo=None) -> bpy.types.Object:
    """Saia/aba em volta do quadril, antes da simulação.

    ``length(a)``: comprimento (m) por ângulo a (graus; 0 = frente, 90 = esquerda).
    ``hem(a)``: recorte extra da barra (m, ≥ 0 encompridando). ``gap_deg``:
    intervalos sem tecido (fendas/aberturas). O raio de cada linha é o que
    contorna o corpo naquela altura (cai junto ao corpo, sem armação).
    """
    def in_gap(a):
        d = ((a + 180) % 360) - 180
        return any(g0 <= d <= g1 for g0, g1 in gap_deg)

    # panos contínuos entre as aberturas
    spans, cur = [], []
    start = 0
    for d in range(360):
        if in_gap(d - 1) and not in_gap(d):
            start = d
            break
    for k in range(360):
        d = start + k
        if in_gap(d):
            if cur:
                spans.append(cur)
                cur = []
        else:
            cur.append(d)
    if cur:
        spans.append(cur)
    sections = {}

    def sec(z):
        key = round(z, 3)
        if key not in sections:
            try:
                if hull:
                    sections[key] = body.outline(z, {"pelvis", "torso", "thigh", "calf"}, band=0.015)
                else:
                    sections[key] = body.section(z, {"pelvis", "torso", "thigh", "calf"}, band=0.015)
            except RuntimeError:
                sections[key] = sections.get(round(z_top, 3))
        return sections[key]

    rounded: dict = {}

    def hull_r(z, sc, a_deg):
        """Raio da casca convexa; com ``round_hull``, o envelope liso por cima dela (sem quinas
        laterais nem frente reta entre as coxas: a saia é redonda, não um tubo quadrado)."""
        cx, cy, hl_ = sc
        if not round_hull:
            return Body.hull_radius(hl_, cx, cy, a_deg)
        key = round(z, 3)
        if key not in rounded:
            R = [Body.hull_radius(hl_, cx, cy, d) for d in range(360)]
            Rs = list(R)
            for _ in range(6):
                Rs = [max(r, q) for r, q in zip(R, Rs)]
                Rs = [sum(Rs[(d + k) % 360] for k in range(-14, 15, 2)) / 15 for d in range(360)]
            Rs = [max(r, q) for r, q in zip(R, Rs)]
            Rs = [sum(Rs[(d + k) % 360] for k in range(-6, 7)) / 13 for d in range(360)]
            rounded[key] = Rs
        Rs = rounded[key]
        d0 = math.floor(a_deg) % 360
        f = a_deg - math.floor(a_deg)
        return Rs[d0] * (1 - f) + Rs[(d0 + 1) % 360] * f

    verts, uvs, faces, hemd, angs = [], [], [], [], []
    for span in spans:
        a0, a1 = span[0] - 0.5, span[-1] + 0.5
        ac = (a0 + a1) / 2
        nc = max(4, int(cols * (a1 - a0) / 360))
        base = len(verts)
        for c in range(nc + 1):
            a = a0 + (a1 - a0) * c / nc
            L = length(a) + hem(a)
            for r in range(rows + 1):
                t = r / rows
                z = z_top - L * t
                sc = sec(z)
                mg = margin + (leg_margin - margin) * min(1.0, t * 1.5)
                if flare is not None:
                    mg += flare(a, t)
                ar_deg = ac + (a - ac) * (1 - taper * t)          # painel afina para baixo
                if torce is not None:
                    ar_deg += torce(a, t)
                ar = math.radians(ar_deg)
                if hull:
                    cx, cy, hl_ = sc
                    rad = hull_r(z, sc, ar_deg) + mg
                    if prumo is not None:          # pano solto cai reto do quadril, não acompanha a perna que afina
                        z_ref, quanto = prumo(a)
                        if z < z_ref:
                            falta = hull_r(z_ref, sec(z_ref), ar_deg) - hull_r(z, sc, ar_deg)
                            rad += max(0.0, falta) * quanto * min(1.0, (z_ref - z) / 0.05)
                    verts.append(Vector((cx + math.sin(ar) * rad, cy - math.cos(ar) * rad, z)))
                else:                                              # elipse da seção (couro: forma lisa)
                    cx, cy, rx, ry = sc
                    verts.append(Vector((cx + math.sin(ar) * (rx + mg), cy - math.cos(ar) * (ry + mg), z)))
                uvs.append((c / nc, 1 - t))
                hemd.append(L * (1 - t))
                angs.append(a % 360)
        for c in range(nc):
            for r in range(rows):
                i0 = base + c * (rows + 1) + r
                faces.append((i0, i0 + 1, i0 + rows + 2, i0 + rows + 1))     # normal para fora
    o = new_rigged(name, verts, faces, uvs, [[("pelvis", 1.0)]] * len(verts), body.rig)
    set_attr(o, "hem", hemd)
    set_attr(o, "ang", angs)
    o["mb_double_sided"] = True
    return o


def leg_weights(obj, body: Body, z_top: float, z_full: float, pelvis_keep: float = 0.15,
                smooth: int = 4) -> None:
    """Pelve no alto → coxas (pelo lado, transição suave) para baixo; nas costas
    e na frente, entre as pernas, a pelve segura mais (não atravessa as pernas)."""
    out = []
    for v in obj.data.vertices:
        p = obj.matrix_world @ v.co
        t = min(1.0, max(0.0, (z_top - p.z) / max(z_full, 1e-3)))
        t = t * t * (3 - 2 * t)
        s = 1.0 / (1.0 + math.exp(-p.x / 0.035))
        center = math.exp(-(p.x / 0.05) ** 2)          # meio (entre as pernas)
        lw = t * (1 - pelvis_keep - 0.35 * center)
        out.append([("pelvis", 1 - lw), ("thigh_l", lw * s), ("thigh_r", lw * (1 - s))])
    set_weights(obj, out)
    smooth_weights(obj, smooth)


def skin_attr(obj) -> None:
    """Atributos que os materiais esperam (valores neutros onde faltarem)."""
    for n, v in (("edge", 1.0), ("trim", 0.0), ("hem", 1.0), ("panel", 0.0)):
        if obj.data.attributes.get(n) is None:
            set_attr(obj, n, v)


# ---------------------------------------------------------------------------
# Peças compartilhadas
# ---------------------------------------------------------------------------
def gloves(body: Body, name: str, above_elbow: float, fingerless: bool = False, cuff: float = 0.004):
    """Luvas: mão (+ dedos) e braço até ``above_elbow`` acima do cotovelo (negativo = abaixo)."""
    def region_ok(i):
        r = body.reg[i]
        if r.startswith("finger"):
            return (not fingerless) or r == "finger_01"
        return r in ("hand", "larm", "uarm")

    keep = lambda p: above_elbow - body.along_arm(p, 1 if p.x > 0 else -1)

    def off(i):
        r = body.reg[i]
        if r.startswith("finger"):
            return 0.0012
        if r == "hand":
            return 0.0018
        top = keep(body.P[i])
        return 0.0024 + cuff * math.exp(-max(top, 0) / 0.02)

    o = shell(body, name, region_ok, off, keep)
    edge_distance(o)
    set_attr(o, "trim", 1.0)
    solidify(o, 0.0025)
    covered = [region_ok(i) and keep(body.P[i]) > 0.005 for i in range(len(body.P))]
    return o, covered


def _hull2(pts):
    """Casca convexa 2D (cadeia monótona), em ordem anti-horária."""
    pts = sorted(set(pts))
    if len(pts) < 3:
        return pts
    cr = lambda o, a, b: (a[0] - o[0]) * (b[1] - o[1]) - (a[1] - o[1]) * (b[0] - o[0])
    lo, hi = [], []
    for q in pts:
        while len(lo) >= 2 and cr(lo[-2], lo[-1], q) <= 0:
            lo.pop()
        lo.append(q)
    for q in reversed(pts):
        while len(hi) >= 2 and cr(hi[-2], hi[-1], q) <= 0:
            hi.pop()
        hi.append(q)
    return lo[:-1] + hi[:-1]


def _ray_hull(hull, c, d) -> float:
    """Distância de ``c`` até a borda da casca na direção ``d`` (2D)."""
    best = 0.0
    for (x0, y0), (x1, y1) in zip(hull, hull[1:] + hull[:1]):
        ex, ey = x1 - x0, y1 - y0
        den = d[0] * ey - d[1] * ex
        if abs(den) < 1e-12:
            continue
        t = ((x0 - c[0]) * ey - (y0 - c[1]) * ex) / den
        u = ((x0 - c[0]) * d[1] - (y0 - c[1]) * d[0]) / den
        if t > 0 and -1e-6 <= u <= 1 + 1e-6:
            best = max(best, t)
    return best


def boot_loft(body: Body, name: str, top_z: float, cols: int = 44) -> tuple:
    """Bota feminina numa superfície só, da sola à boca do cano: em cada altura, o contorno convexo da perna ou do pé (os
    dedos não marcam), com bico fino, peito do pé contínuo com o cano e uma dobra leve no tornozelo. Devolve (bota, solas)."""
    sm = lambda t: 0.0 if t <= 0 else 1.0 if t >= 1 else t * t * (3 - 2 * t)
    pecas, solas = [], []
    for side in (1, -1):
        P = [q for q, r in zip(body.P, body.reg) if r in ("foot", "calf", "thigh") and (q.x > 0) == (side > 0)]
        idx = {i for i, r in enumerate(body.reg) if r in ("foot", "calf", "thigh") and (body.P[i].x > 0) == (side > 0)}
        arestas = [(body.P[a], body.P[c]) for a, c in (e.vertices for e in body.h.data.edges) if a in idx and c in idx]
        pe = [q for q in P if q.z < body.ankle + 0.03]
        low = min(q.z for q in pe)
        frente = min(q.y for q in pe)
        dedos = [q for q in pe if q.y < frente + 0.03]
        bico = Vector((sum(q.x for q in dedos) / len(dedos), frente - 0.016, low + 0.010))
        alto_dedos = max(q.z for q in dedos) + 0.004
        # alturas: densas no pé (o peito do pé é quase deitado), largas no cano
        zs, zc = [], low - 0.003
        while zc < top_z:
            zs.append(zc)
            zc += 0.0035 if zc < body.ankle + 0.03 else 0.012
        zs.append(top_z)
        aneis = []
        for zv in zs:
            zq = max(zv, low + 0.004)
            pts = []                       # corte exato da malha nesta altura (por pontos próximos, ondulava)
            for p0, p1 in arestas:
                if (p0.z - zq) * (p1.z - zq) < 0:
                    q = p0.lerp(p1, (zq - p0.z) / (p1.z - p0.z))
                    pts.append((q.x, q.y))
            if zv < alto_dedos:            # bico: sai da largura dos dedos e fecha num ponto baixo
                k = 1 - max(0.0, (zv - bico.z) / (alto_dedos - bico.z)) ** 2
                pts.append((bico.x, frente + (bico.y - frente) * k))
            hull = _hull2(pts)
            c = ((min(q[0] for q in hull) + max(q[0] for q in hull)) / 2, (min(q[1] for q in hull) + max(q[1] for q in hull)) / 2)
            d = 0.0032 + 0.0035 * sm(1 - (top_z - zv) / 0.022)
            linha = []
            for j in range(cols):
                an = 2 * math.pi * j / cols
                u = (math.sin(an), -math.cos(an))
                raio = _ray_hull(hull, c, u) + d
                linha.append(Vector((c[0] + u[0] * raio, c[1] + u[1] * raio, zv)))
            aneis.append(linha)
        n = len(aneis)
        for _ in range(3):                 # tira os degraus entre alturas e as quinas do contorno
            novo = [[p.copy() for p in l] for l in aneis]
            for i in range(1, n - 1):
                for j in range(cols):
                    m = (aneis[i - 1][j] + aneis[i + 1][j] + aneis[i][j - 1] + aneis[i][(j + 1) % cols]) / 4
                    novo[i][j].x += (m.x - aneis[i][j].x) * 0.5
                    novo[i][j].y += (m.y - aneis[i][j].y) * 0.5
            aneis = novo
        verts = [p for l in aneis for p in l]
        uvs = [(j / cols, i / (n - 1)) for i in range(n) for j in range(cols)]
        faces = [(i * cols + j, i * cols + (j + 1) % cols, (i + 1) * cols + (j + 1) % cols, (i + 1) * cols + j)
                 for i in range(n - 1) for j in range(cols)]
        meio = len(verts)                  # fecha por baixo
        verts.append(sum(aneis[0], Vector()) / cols)
        uvs.append((0.5, 0.0))
        faces += [(meio, (j + 1) % cols, j) for j in range(cols)]
        W = [body.W[body.kd.find(p)[1]] for p in verts]
        o = new_rigged(f"{name}_{side}", verts, faces, uvs, W, body.rig)
        smooth_weights(o, 2)
        pecas.append(o)
        # sola: o contorno de baixo, um pouco mais largo
        cx, cy = meio, aneis[1]
        c = sum(cy, Vector()) / cols
        sv, sf = [], []
        for dz, f in ((0.004, 0.0015), (0.003, 0.0032), (-0.003, 0.0032), (-0.004, 0.0015)):
            for p in cy:
                u = Vector((p.x - c.x, p.y - c.y, 0)).normalized()
                sv.append(Vector((p.x, p.y, low - 0.003 + dz)) + u * f)
        for i in range(3):
            sf += [(i * cols + j, (i + 1) * cols + j, (i + 1) * cols + (j + 1) % cols, i * cols + (j + 1) % cols) for j in range(cols)]
        sv.append(Vector((c.x, c.y, low - 0.007)))
        sf += [(4 * cols, 3 * cols + (j + 1) % cols, 3 * cols + j) for j in range(cols)]
        s = new_rigged(f"{name}_sola_{side}", sv, sf, [(p.x * 4, p.y * 4) for p in sv],
                       [body.W[body.kd.find(p)[1]] for p in sv], body.rig)
        recalc(s)
        for at, val in (("edge", 1.0), ("trim", 0.0), ("panel", 1.0)):
            set_attr(s, at, val)
        solas.append(s)
    return join(pecas, name), solas


def boots(body: Body, name: str, shoe, top_z: float, knee_plate: bool = True, top_flare: float = 0.006,
          slim: bool = False):
    """Bota: o sapato do MakeHuman (pé) + cano justo até ``top_z``, estruturado
    (mais afastado no alto, borda alargada, placa no joelho) + salto baixo.

    Sem ``shoe`` a bota inteira é uma superfície só (``boot_loft``), feminina, de bico fino, com salto. ``slim``: cano rente à perna (segue a panturrilha e a coxa do
    corpo, sem engrossar a silhueta)."""
    region_ok = lambda i: body.reg[i] in ("foot", "calf", "thigh")
    keep = lambda p: top_z - p.z
    base, grow, plate = (0.0022, 0.0012, 0.0025) if slim else (0.0045, 0.004, 0.004)

    def off(i):
        p = body.P[i]
        t = max(0.0, min(1.0, (p.z - body.ankle) / max(top_z - body.ankle, 1e-3)))
        o = base + grow * t + top_flare * math.exp(-max(top_z - p.z, 0) / 0.015)
        if knee_plate:
            k = body.knee_l if p.x > 0 else body.knee_r
            d = Vector((p.x - k.x, 0, (p.z - k.z) * 0.8)).length
            if p.y < k.y:
                o += plate * math.exp(-(d / 0.045) ** 4)
        return o

    if shoe is None:
        o, soles = boot_loft(body, name + "_cano", top_z)
    else:
        o = shell(body, name + "_cano", region_ok, off, keep)
    edge_distance(o)
    if shoe is None:      # borda prata só na boca do cano (no pé o cano entra no sapato, sem friso)
        set_attr(o, "trim", [0.0 if (o.matrix_world @ v.co).z < body.ankle else 1.0 for v in o.data.vertices])
    else:
        set_attr(o, "trim", 1.0)
    solidify(o, 0.003)
    parts = [o]
    if shoe is None:
        parts += soles
        # salto fino sob o calcanhar da casca (bota feminina)
        for side in (1, -1):
            foot = [q for q, r in zip(body.P, body.reg) if r == "foot" and (q.x > 0) == (side > 0)]
            if not foot:
                continue
            heel_y = max(q.y for q in foot)
            low = min(q.z for q in foot)
            xs = [q.x for q in foot if q.y > heel_y - 0.04]
            hc = Vector(((min(xs) + max(xs)) / 2, heel_y - 0.025, low - 0.004))
            h = block(body, f"{name}_salto", hc, Vector((0.036, 0.040, 0.020)),
                      weights=[("foot_l" if side > 0 else "foot_r", 1.0)])
            set_attr(h, "edge", 1.0)
            set_attr(h, "trim", 0.0)
            set_attr(h, "panel", 1.0)
            parts.append(h)
    else:
        shoe.name = name + "_pe"
        set_attr(shoe, "edge", 1.0)
        set_attr(shoe, "trim", 0.0)
        parts.append(shoe)
        # salto baixo: bloco sob o calcanhar (afunda ~1 cm no chão; o pé vanilla é plano)
        sp = [shoe.matrix_world @ v.co for v in shoe.data.vertices]
        for side in (1, -1):
            mine = [p for p in sp if (p.x > 0) == (side > 0)]
            heel_y = max(p.y for p in mine)
            low = min(p.z for p in mine)
            xs = [p.x for p in mine if p.y > heel_y - 0.05]
            hc = Vector(((min(xs) + max(xs)) / 2, heel_y - 0.03, low - 0.006))
            bw = [("foot_l" if side > 0 else "foot_r", 1.0)]
            h = block(body, f"{name}_salto", hc, Vector((max(xs) - min(xs) - 0.01, 0.045, 0.022)), weights=bw)
            set_attr(h, "edge", 1.0)
            set_attr(h, "trim", 0.0)
            parts.append(h)
    covered = [region_ok(i) and keep(body.P[i]) > 0.005 for i in range(len(body.P))]
    return parts, covered


def collar(body: Body, name: str, z0: float, height: float, gap0: float, flare: float, open_deg: float = 0.0,
           rows: int = 6, segs: int = 48, front_drop: float = 0.0, justa: bool = False) -> bpy.types.Object:
    """Gola alta estruturada em volta do pescoço (aberta na frente se ``open_deg``). ``justa``: segue só o
    pescoço (a medida na altura do queixo pegava o queixo e fazia um bico para a frente)."""
    verts, uvs, faces = [], [], []
    a_from = open_deg
    a_to = 360 - open_deg
    nc = segs
    for c in range(nc + 1):
        a = math.radians(a_from + (a_to - a_from) * c / nc)
        # gola mais baixa perto da abertura da frente (pontas arredondadas, sem "chifres")
        fa = abs(((math.degrees(a) + 180) % 360) - 180)
        hf = 1.0 - front_drop * math.exp(-((fa - open_deg) / 35.0) ** 2) if open_deg else 1.0
        for r in range(rows + 1):
            t = r / rows
            z = z0 + height * hf * t
            if justa:
                zs = min(z, z0 + 0.4 * height)
                cx, cy, rx, ry = body.section(zs, {"neck", "torso"})
                cy -= 0.22 * (z - zs)            # o pescoço sobe inclinado para a frente
                _x, _y, rx1, ry1 = body.section(z0 + 0.4 * height, {"neck", "torso"})
                rx, ry = min(rx, 1.10 * rx1), min(ry, 1.15 * ry1)        # na base, o ombro reto entrava na medida
            else:
                cx, cy, rx, ry = body.section(min(z, body.head - 0.02), {"neck", "torso", "head"})
            g = gap0 + flare * t * t
            verts.append(Vector((cx + math.sin(a) * (rx + g), cy - math.cos(a) * (ry + g) + 0.004, z)))
            uvs.append((c / nc, t))
    for c in range(nc):
        for r in range(rows):
            i0 = c * (rows + 1) + r
            faces.append((i0, i0 + rows + 1, i0 + rows + 2, i0 + 1))
    if not open_deg:
        pass
    W = []
    for p in verts:
        t = min(1.0, (p.z - z0) / height)
        W.append([("neck_01", 0.5 + 0.4 * t), ("spine_03", 0.5 - 0.4 * t), ("head", 0.1 * t)])
    o = new_rigged(name, verts, faces, uvs, W, body.rig)
    edge_distance(o)
    set_attr(o, "trim", 1.0)
    solidify(o, 0.003, rim_only=False, offset=0.0)
    recalc(o)
    return o


# ---------------------------------------------------------------------------
# Lucy: vestido (tango + gótico) e traje de combate
# ---------------------------------------------------------------------------
def vivo_z(body: Body, x: float) -> float:
    """Altura do vivo prata do vestido: sai da gola e desce em curva até a axila (recipes.cetim desenha)."""
    return body.neck - 0.030 - 0.105 * (abs(x) / 0.13) ** 1.3


def alamar(body: Body, base, x: float, z: float, largura: float, inclina: float) -> bpy.types.Object:
    """Fecho de cordão: um laço para cada lado e o botão no meio, assentado na peça ``base``."""
    from mathutils.bvhtree import BVHTree
    bm = bmesh.new()
    bm.from_mesh(base.data)
    bm.transform(base.matrix_world)
    bvh = BVHTree.FromBMesh(bm)
    bm.free()
    s = -1 if x < 0 else 1
    dx, dz = math.cos(inclina), -math.sin(inclina) * s * (1 if x else 0)
    ultimo = [body.front_y]

    def ponto(u, v):
        """u ao longo do fecho, v atravessado; na superfície, 2 mm para fora."""
        px, pz = x + u * dx - v * dz, z + u * dz + v * dx
        hit, *_ = bvh.ray_cast(Vector((px, body.front_y - 0.3, pz)), Vector((0, 1, 0)))
        if hit is not None and hit.y < body.front_y + 0.12:
            ultimo[0] = hit.y
        return Vector((px, ultimo[0] - 0.0020, pz))

    n, lados, r = 40, 6, 0.0015
    C = []
    for k in range(n):          # dois laços de cada lado (rosácea achatada)
        a = 2 * math.pi * k / n
        raio = 0.5 * largura * abs(math.cos(a)) ** 0.6
        C.append(ponto(raio * (1 if math.cos(a) >= 0 else -1), 0.0075 * math.sin(2 * a)))
    verts, faces, uvs = [], [], []
    for k in range(n):
        tg = (C[(k + 1) % n] - C[k - 1])
        tg = tg.normalized() if tg.length > 1e-9 else Vector((1, 0, 0))
        fora = Vector((0, -1, 0))
        lado = tg.cross(fora).normalized()
        for j in range(lados):
            q = 2 * math.pi * j / lados
            verts.append(C[k] + (lado * math.cos(q) + fora * math.sin(q)) * r)
            uvs.append((k / n, j / lados))
    for k in range(n):
        for j in range(lados):
            k2, j2 = (k + 1) % n, (j + 1) % lados
            faces.append((k * lados + j, k * lados + j2, k2 * lados + j2, k2 * lados + j))
    c0, base_v, R = ponto(0, 0), len(verts), 0.0042
    for i in range(5):          # botão
        f = math.pi * i / 4
        for j in range(8):
            q = 2 * math.pi * j / 8
            verts.append(c0 + Vector((R * math.sin(f) * math.cos(q), -R * math.cos(f), R * math.sin(f) * math.sin(q))))
            uvs.append((j / 8, i / 4))
    for i in range(4):
        for j in range(8):
            j2 = (j + 1) % 8
            faces.append((base_v + i * 8 + j, base_v + i * 8 + j2, base_v + (i + 1) * 8 + j2, base_v + (i + 1) * 8 + j))
    o = new_rigged(f"lucy_alamar_{int(abs(x) * 1000)}", verts, faces, uvs, [body.W[body.kd.find(c0)[1]]] * len(verts), body.rig)
    bm = bmesh.new()
    bm.from_mesh(o.data)
    bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=1e-6)
    bm.to_mesh(o.data)
    bm.free()
    recalc(o)
    set_attr(o, "panel", 2.0)
    set_attr(o, "edge", 1.0)
    set_attr(o, "trim", 0.0)
    return o


def outfit_lucy_dress(body: Body, parts, mats) -> dict:
    """Vestido da referência aprovada (docs/propostas/lucy/vestido-opcao-A): cetim justo de gola
    oriental, vivo prata em curva da gola às axilas com alamares, decote em gota e losango nas
    costas; saia de um tecido só, justa no quadril: curta na frente, com barra em diagonal e
    fenda, desce pelos lados e fica longa atrás, em ondas, com forro branco. Meia escura, luvas longas e botas até o joelho."""
    b = body
    hem_front = (b.thigh_top + b.knee) / 2
    # costura no ponto mais fino da cintura, como na referência (mais baixa, o quadril abria num degrau logo abaixo dela)
    z_skirt = min((b.waist + k * 0.005 for k in range(0, 23)), key=lambda z: b.section(z, {"torso", "pelvis"})[2])
    collar_z = b.neck - 0.005

    S_x = (abs(b.shoulder_l.x) + abs(b.shoulder_r.x)) / 2
    pesc_y = b.section(b.neck, {"neck", "torso"})[1]

    up_arm = [b.arm_dist(p) for p, r in zip(b.P, b.reg) if r == "uarm"]
    r_arm = sorted(up_arm)[len(up_arm) // 2]

    def bodice_region(i):
        p, r = b.P[i], b.reg[i]
        if r in ("torso", "pelvis", "neck", "uarm"):
            return True
        if r == "thigh":
            return p.z > b.thigh_top - 0.05
        return False

    def sleeve(p):
        """Manga curta: cobre o ombro, a axila e uns 8 cm do braço, com a barra reta em volta dele."""
        side = 1 if p.x > 0 else -1
        S = b.shoulder_l if side > 0 else b.shoulder_r
        E = b.elbow_l if side > 0 else b.elbow_r
        down = (E - S).length - b.along_arm(p, side)          # distância abaixo da junta do ombro
        return 0.082 - down

    def gota(p):
        """Decote em gota (distância com sinal; > 0 fora): redondo embaixo, mostrando a curva entre os seios, e fino em cima."""
        r1, r2, z1 = 0.043, 0.005, b.neck - 0.063
        zc = b.bust_z + 0.040
        alt, x, z = z1 - zc, abs(p.x), p.z - zc
        s = (r1 - r2) / alt
        c = math.sqrt(1 - s * s)
        k = -s * x + c * z
        if k < 0:
            return math.hypot(x, z) - r1
        if k > c * alt:
            return math.hypot(x, z - alt) - r2
        return c * x + s * z - r1

    def bodice_keep(p):
        # em cima acaba dentro da gola; longe do pescoço não há corte (o ombro reto passa da altura dela)
        v = min(p.z - (z_skirt - 0.02), max((collar_z + 0.02) - p.z, math.hypot(p.x, p.y - pesc_y) - 0.074))
        # o tronco (fora do cilindro do braço) ou a manga
        v = min(v, max(min(b.arm_dist(p) - (r_arm + 0.012), S_x + 0.005 - abs(p.x)), sleeve(p)))
        if p.y < b.front_y + 0.09:                    # recorte em gota no colo
            v = min(v, gota(p))
        if p.y > b.front_y + 0.12:                    # costas abertas em losango
            z0, z1 = max(b.waist + 0.1, z_skirt + 0.045), b.neck - 0.07
            t = min(1.0, max(0.0, (p.z - z0) / (z1 - z0)))
            v = min(v, max(abs(p.x) - 0.09 * math.sin(math.pi * t), z0 - p.z, p.z - z1))
        return v

    bodice_in = lambda i: bodice_region(i) and bodice_keep(b.P[i]) > 0.004
    def bod_off(i):     # manga um pouco afastada do braço (não marca o deltoide)
        r = b.reg[i]
        return 0.0022 + (0.0030 if r == "uarm" else 0.0)

    bod = shell(b, "lucy_corpete", bodice_region, bod_off, bodice_keep)
    bridge_bust(bod, b)
    # o tecido passa por cima do colo (não marca a pele) e faz ponte entre os seios
    smooth_shell(bod, b, lambda p: 1.0 if (p.y < b.front_y + 0.1 and abs(p.z - b.bust_z) < 0.1) else 0.0, 14,
                 min_off=-1.0)   # sem trava no colo: a pele por baixo é removida; o tecido não marca detalhes
    underbust_bridge(bod, b, b.waist, b.bust_z - 0.045)  # termina abaixo do domo (senão vira tenda)
    smooth_shell(bod, b, lambda p: 1.0 if (p.y < b.front_y + 0.1 and b.waist - 0.02 < p.z < b.bust_z + 0.04)
                 else 0.0, 10, min_off=-1.0)   # sem trava no corpo (a pele sob o corpete é removida;
    # a trava de distância devolvia ao tecido a forma do mamilo)
    corset_bust(bod, b)    # por último: domo liso de corpete (o alisamento depois dele o encolhia em ponta)
    caimento(bod, b, 0.5, 0.4)
    for alisar in (3, 3, 0):            # na cava, a pele furava o tecido (repete: o alisamento devolve um pouco)
        over_skin(bod, b, lambda p: bodice_keep(p) + max(0.0, 0.10 - abs(p.x)) * 3, folga=0.0045 if alisar else 0.0025, alisar=alisar)
    pele_sob(bod, b, lambda p: p.y < b.front_y + 0.09 and abs(gota(p)) < 0.035, gota)
    edge_distance(bod)
    set_attr(bod, "trim", [0.0 if (bod.matrix_world @ v.co).z < z_skirt + 0.03 else 1.0 for v in bod.data.vertices])   # sem vivo na cintura
    solidify(bod, 0.0025)
    yield "corpete"
    # meia escura e opaca, da cintura para baixo da boca da bota (parte fixa da roupa): nenhuma pose,
    # física ou ângulo mostra a pele por baixo da saia
    short_region = lambda i: b.reg[i] in ("pelvis", "thigh", "torso", "calf")
    short_keep = lambda p: min(p.z - (b.knee - 0.085), (z_skirt - 0.012) - p.z)
    # no quadril fica rente e para dentro (a pele ali não existe): correndo, furava a parte justa da saia
    meia = shell(b, "lucy_meia", short_region,
                 lambda i: 0.0014 - 0.0064 * min(1.0, max(0.0, (b.P[i].z - b.thigh_top + 0.04) / 0.04)), short_keep)
    set_attr(meia, "trim", 0.0)
    set_attr(meia, "edge", 1.0)
    solidify(meia, 0.0015)
    short_in = lambda i: short_region(i) and short_keep(b.P[i]) > 0.004
    col = collar(b, "lucy_gola", collar_z, 0.052, 0.003, 0.003, open_deg=3, front_drop=0.4, rows=8, justa=True)   # gola oriental, rente
    yield "gola"

    # alamares (fechos de cordão) na gola e no vivo do lado direito
    alamares = [alamar(b, bod, x, vivo_z(b, x), larg, inc) for x, larg, inc in
                ((0.0, 0.052, 0.0), (-0.066, 0.034, 0.75), (-0.100, 0.034, 0.95))]

    # saia: um tecido só. Justa da cintura ao quadril; na frente para no meio da coxa, com fenda; pelos lados a barra desce
    # e atrás vai até a panturrilha. Abaixo do quadril sobra pano (godê): cai em ondas que crescem até a barra e, nos
    # lados, em cascata, mostrando o forro branco
    from mathutils.bvhtree import BVHTree
    slit = 34.0
    ang = lambda a, c: abs((a - c + 180) % 360 - 180)
    sm = lambda x: 0.0 if x <= 0 else 1.0 if x >= 1 else x * x * (3 - 2 * x)
    longo = z_skirt - (b.knee - 0.20)
    justo = z_skirt - (b.thigh_top - 0.035)             # até onde a saia segue o corpo

    def tras(a):
        return sm((ang(a, 0.0) - 58.0) / 66.0)

    def L_saia(a):
        frente = (z_skirt - hem_front) + 0.030 + 0.022 * math.cos(math.radians(a + 60))
        frente -= 0.135 * max(0.0, 1 - ang(a, slit) / 11.0) ** 0.8
        return frente + (longo - frente) * tras(a)

    def fase(a):            # ondas de larguras diferentes (iguais, pareciam uma cortina)
        r = math.radians(a)
        return 10 * r + 0.9 * math.sin(2 * r + 0.6) + 0.6 * math.sin(3 * r + 2.0)

    def solto(a, t):
        return max(0.0, (L_saia(a) * t - justo) / (longo - justo))

    def flare(a, t):
        s = solto(a, t)
        lado, costas = abs(math.sin(math.radians(a))), max(0.0, -math.cos(math.radians(a)))
        cai = (0.020 + 0.055 * costas + 0.045 * lado) * s
        onda = (0.5 + 0.5 * math.cos(fase(a))) ** 0.8
        return cai + 0.052 * onda * s ** 0.9 * (0.12 + 0.88 * tras(a))

    def torce(a, t):        # o pano dobra para o lado na crista (onda de verdade, não só um raio que varia)
        return 5.5 * math.sin(fase(a) * 2 + 0.7) * solto(a, t) ** 1.2 * tras(a)

    saia = drape(b, "lucy_saia", z_skirt, L_saia, lambda a: 0.008 * math.sin(fase(a)) * tras(a), gap_deg=((-180, -180),),
                 margin=0.003, leg_margin=0.007, flare=flare, torce=torce,
                 prumo=lambda a: (b.thigh_top + 0.01, 0.95 * tras(a)), cols=230, rows=46, round_hull=True)
    rest = [v.co.copy() for v in saia.data.vertices]
    push_out(saia, b, 0.007)
    smooth_cloth(saia, 2)
    _bm = bmesh.new()               # na parte justa, liso: os pontos do corpo marcavam o cetim
    _bm.from_mesh(saia.data)
    alto = [v for v in _bm.verts if not v.is_boundary and v.co.z > z_skirt - justo - 0.03]
    for _ in range(14):
        bmesh.ops.smooth_vert(_bm, verts=alto, factor=0.5, use_axis_x=True, use_axis_y=True, use_axis_z=False)
    _bm.to_mesh(saia.data)
    _bm.free()
    push_out(saia, b, 0.0025)
    fit_waist(saia, b, rest, z_skirt, 0.0075)
    _bm = bmesh.new()       # a cintura da saia sempre por fora do corpete (que aparecia num risco)
    _bm.from_mesh(bod.data)
    _bm.transform(bod.matrix_world)
    bod_bvh = BVHTree.FromBMesh(_bm)
    _bm.free()
    cx, cy = b.section(z_skirt, {"torso", "pelvis"})[:2]
    inv = saia.matrix_world.inverted()
    for v in saia.data.vertices:
        p = saia.matrix_world @ v.co
        if p.z < z_skirt - 0.05:
            continue
        u = Vector((p.x - cx, p.y - cy, 0.0))
        r0 = u.length
        u.normalize()
        pior = 0.0
        for dz in (-0.004, 0.0, 0.004):
            hit, *_ = bod_bvh.ray_cast(Vector((cx, cy, p.z + dz)) + u * 0.4, -u, 0.4)
            if hit is not None:
                pior = max(pior, Vector((hit.x - cx, hit.y - cy, 0.0)).length)
        falta = pior + 0.0045 - r0        # a folha ainda ganha 2 mm de espessura para dentro
        if falta > 0:
            v.co = inv @ (p + u * falta * min(1.0, (p.z - (z_skirt - 0.05)) / 0.02))
    costura(saia)
    leg_weights(saia, b, z_skirt, z_skirt - b.knee, pelvis_keep=0.25)
    # o cós anda com o mesmo corpo que o corpete (só na pelve, os dois se separavam e o corpete saía pelos lados)
    pesos = get_weights(saia)
    for i, v in enumerate(saia.data.vertices):
        p = saia.matrix_world @ v.co
        k = 1.0 - sm((z_skirt - p.z - 0.02) / 0.07)
        if k > 0:
            m = {}
            for w, x in ((pesos[i], 1 - k), (b.W[b.kd.find(p)[1]], k)):
                for osso, y in w:
                    m[osso] = m.get(osso, 0.0) + x * y
            pesos[i] = sorted(m.items(), key=lambda kv: -kv[1])[:4]
    set_weights(saia, pesos)
    edge_distance(saia)
    vs = [saia.matrix_world @ v.co for v in saia.data.vertices]
    av = [0.0] * len(vs)
    saia.data.attributes["ang"].data.foreach_get("value", av)
    set_attr(saia, "trim", [0.0 if p.z > z_skirt - 0.05 else 1.0 for p in vs])      # vivo só na barra e na fenda
    set_attr(saia, "bordado", [max(0.0, 1 - ang(a, slit) / 26.0) for a in av])
    solidify(saia, 0.0025, rim_only=False)          # cetim por fora, forro branco por dentro
    n = len(vs)                     # na parte solta, forro mais afastado: rente, o cetim aparecia por ele nas ondas
    for i in range(n):
        fora, dentro = saia.data.vertices[i].co, saia.data.vertices[n + i]
        dentro.co = fora + (dentro.co - fora) * (1.0 + 1.4 * sm((z_skirt - justo - vs[i].z) / 0.08))
    set_attr(saia, "forro", [0.0 if i < len(vs) else 1.0 for i in range(len(saia.data.vertices))])
    skirt = saia
    # cada pano tem a face de fora e a de dentro: material de um lado só (com dois, a face de dentro aparecia
    # em lascas pela de fora quando o tecido dobrava)
    skirt["mb_double_sided"] = False
    skirt["mb_solta"] = True
    yield "saia"

    glv, g_cov = gloves(b, "lucy_luvas", 0.11)
    yield "luvas"
    boot_parts, b_cov = boots(b, "lucy_botas", parts.get("clothes"), b.knee - 0.045, knee_plate=False,
                                top_flare=0.003, slim=True)
    dress = join([bod, col, *alamares], "lucy_vestido")
    # pele sob as peças some (inclusive sob os volumes dos ombros): no ajuste ao esqueleto do
    # jogo cada camada anda pelos próprios pesos e a de baixo vazava pela de cima
    covered = [bodice_in(i) or short_in(i) or g_cov[i] or b_cov[i] for i in range(len(b.P))]
    return {"covered": covered,
            "pieces": [(dress, "lucy_vestido", mats["satin_gothic"], 2048),
                       (skirt, "lucy_saia", mats["satin_skirt"], 2048),
                       (meia, "lucy_meia", mats["tights"], 512),
                       (glv, "lucy_luvas", mats["glove_satin"], 1024),
                       (join(boot_parts, "lucy_botas"), "lucy_botas", mats["boot_leather"], 1024)]}


def outfit_lucy_suit(body: Body, parts, mats) -> dict:
    """Traje de combate justo: tecido técnico preto/grafite com painéis, linhas
    prata, reforços nos ombros, quadril e joelhos, cinto fino, luvas e botas."""
    b = body
    collar_top = b.neck + 0.045

    # sem os pés: a bota tem pé próprio (sapato sobre a fôrma) e o traje furava por ele
    suit_region = lambda i: not (b.reg[i] in ("head", "hand", "foot") or b.reg[i].startswith("finger"))
    suit_keep = lambda p: min(collar_top - p.z, p.z - (b.knee - 0.068))    # acaba dentro do cano da bota (furava a canela)
    suit_in = lambda i: suit_region(i) and suit_keep(b.P[i]) > 0.004
    suit = shell(b, "lucy_traje_corpo", suit_region,
                 lambda i: 0.0022 if b.P[i].z > b.knee - 0.03 else 0.0006, suit_keep)
    bridge_bust(suit, b)
    smooth_shell(suit, b, lambda p: 1.0 if (p.y < b.front_y + 0.1 and abs(p.z - b.bust_z) < 0.1) else 0.0, 14,
                 min_off=-1.0)   # sem trava no colo: a pele por baixo é removida; o tecido não marca detalhes
    underbust_bridge(suit, b, b.waist, b.bust_z - 0.045)
    smooth_shell(suit, b, lambda p: 1.0 if (p.y < b.front_y + 0.1 and b.waist - 0.02 < p.z < b.bust_z + 0.08)
                 else 0.0, 10, min_off=-1.0)
    corset_bust(suit, b)   # sem trava no corpo (a pele sob o corpete é removida;
    # a trava de distância devolvia ao tecido a forma do mamilo)
    caimento(suit, b, 0.3, 0.25)
    edge_distance(suit)
    set_attr(suit, "trim", 1.0)
    solidify(suit, 0.0025)
    yield "macacão"
    plates = []

    def plate(nm, center: Vector, radius: float, lift: float, extra=lambda p: 1.0):
        o = shell(b, nm, lambda i: b.reg[i] not in ("head", "hand"),
                  lambda i: lift + 0.004 * max(0.0, 1 - (b.P[i] - center).length / radius),
                  lambda p: min(radius - (p - center).length, extra(p)))
        edge_distance(o)
        set_attr(o, "trim", 1.0)
        set_attr(o, "panel", 1.0)
        solidify(o, 0.004)
        plates.append(o)

    for side, S in ((1, b.shoulder_l), (-1, b.shoulder_r)):
        alto = max(p.z for p in b.P if abs(p.x - S.x) < 0.012 and p.z < b.neck + 0.05)
        plate(f"ombreira_{side}", Vector((S.x + 0.012 * side, S.y, alto - 0.018)), 0.055, 0.005,   # ombreira pequena
              lambda p, S=S: p.z - (S.z - 0.03))
        cx, cy, rx, ry = b.section(b.thigh_top + 0.02, {"pelvis", "thigh"})
        plate(f"quadril_{side}", Vector((cx + side * (rx - 0.01), cy, b.thigh_top + 0.03)), 0.085, 0.005)
        k = b.knee_l if side > 0 else b.knee_r
        plate(f"joelheira_{side}", k + Vector((0, -0.04, 0.01)), 0.06, 0.007, lambda p, k=k: k.y - p.y)
    cx, cy, rx, ry = b.section(b.thigh_top + 0.085, {"pelvis", "torso"})
    # segue a superfície do corpo (a faixa oval afundava nas costas e nos lados), mais baixo na frente
    meio = lambda p: p.z - (b.thigh_top + 0.085 + 0.015 * max(-1.0, min(1.0, (p.y - cy) / ry)))
    belt = shell(b, "lucy_traje_cinto", lambda i: b.reg[i] in ("pelvis", "torso", "thigh"), lambda i: 0.0085,
                 lambda p: 0.010 - meio(p))
    cut(belt, lambda p: 0.010 + meio(p))        # uma borda por vez: a faixa é mais estreita que as faces do corpo
    edge_distance(belt)
    solidify(belt, 0.004)
    buckle = block(b, "lucy_traje_fivela", Vector((0, cy - ry - 0.009, b.thigh_top + 0.07)),
                   Vector((0.035, 0.008, 0.026)), bevel_w=0.003)
    for o in (belt, buckle):
        set_attr(o, "panel", 2.0)
    yield "reforços e cinto"
    glv, g_cov = gloves(b, "lucy_traje_luvas", -0.1)
    yield "luvas"
    boot_parts, b_cov = boots(b, "lucy_traje_botas", parts.get("clothes"), b.knee - 0.04, knee_plate=False,
                                top_flare=0.003, slim=True)
    covered = [suit_in(i) or g_cov[i] or b_cov[i] for i in range(len(b.P))]
    traje = join([suit, *plates, belt, buckle], "lucy_traje")
    return {"covered": covered,
            "pieces": [(traje, "lucy_traje", mats["tech_suit"], 2048),
                       (glv, "lucy_traje_luvas", mats["tech_glove"], 1024),
                       (join(boot_parts, "lucy_traje_botas"), "lucy_traje_botas", mats["boot_leather"], 1024)]}


# ---------------------------------------------------------------------------
# Kael
# ---------------------------------------------------------------------------
OUTFIT_ATUAL = ["cidade"]


def outfit_kael(body: Body, parts, mats) -> dict:
    b = body
    boot_top = b.ankle + 0.2

    shirt_region = lambda i: b.reg[i] in ("torso", "neck", "pelvis", "uarm", "larm")
    shirt_keep = lambda p: min(b.neck + 0.035 - p.z, p.z - (b.waist - 0.08))
    shirt_in = lambda i: shirt_region(i) and shirt_keep(b.P[i]) > 0.004
    # camadas de baixo só onde aparecem (abertura do casaco, pescoço, punhos): o ajuste ao
    # esqueleto do jogo move cada camada pelos próprios pesos, e o que fica por baixo do casaco
    # vazava através dele nos ombros. A pele sob tudo isso continua removida (``covered``).
    ccx, ccy, _rx0, _ry0 = b.section(b.waist, {"torso", "pelvis"})

    def front_open(p):
        if p.y > ccy:
            return -1.0
        op = 0.06 + 0.045 * max(0.0, (b.neck - 0.12 - p.z) / 0.35)
        return op + 0.03 - abs(p.x - ccx)

    def under_vis(p):
        wr = 0.1 - min((p - b.wrist_l).length, (p - b.wrist_r).length)
        neck = min(p.z - (b.neck - 0.02), 0.075 - math.hypot(p.x, p.y - ccy))   # só o pescoço, não o trapézio
        return max(front_open(p), wr, neck)

    shirt = shell(b, "kael_camisa", shirt_region, lambda i: 0.0018, lambda p: min(shirt_keep(p), under_vis(p)))
    smooth_shell(shirt, b, lambda p: 1.0 if (p.y < b.front_y + 0.08 and abs(p.z - b.bust_z) < 0.08) else 0.0, 6)
    # debaixo do casaco a camisa recua (furava a borda da abertura, na gola)
    for v in shirt.data.vertices:
        p = shirt.matrix_world @ v.co
        sob = abs(p.x - ccx) - (front_open(p) + abs(p.x - ccx) - 0.03) - 0.002 if p.y < ccy else 0.0
        if sob > 0 and p.z > b.chest:
            n = b.N[b.kd.find(p)[1]]
            v.co = shirt.matrix_world.inverted() @ (p - n * min(0.009, sob * 0.6))
    edge_distance(shirt)
    solidify(shirt, 0.002)

    S_x = (abs(b.shoulder_l.x) + abs(b.shoulder_r.x)) / 2

    def vest_keep(p):
        v = min(p.z - (b.waist - 0.06), (S_x - 0.035) - abs(p.x), b.neck - 0.045 - p.z)
        if p.y < ccy:      # decote em V (até a base do pescoço, que fica mais para trás que o peito)
            v = min(v, max(abs(p.x) - (0.02 + 0.6 * (p.z - b.chest + 0.02)), (b.chest - 0.02) - p.z))
        return v
    vest = shell(b, "kael_colete", lambda i: b.reg[i] in ("torso", "pelvis"), lambda i: 0.0045,
                 lambda p: min(vest_keep(p), front_open(p)))
    smooth_shell(vest, b, lambda p: 1.0 if (p.y < b.front_y + 0.08 and abs(p.z - b.bust_z) < 0.08) else 0.0, 6,
                 min_off=0.004)
    edge_distance(vest)
    set_attr(vest, "trim", 1.0)
    set_attr(vest, "panel", 1.0)
    solidify(vest, 0.003)
    buttons = []
    for k in range(5):
        z = b.waist - 0.03 + k * (b.chest - b.waist + 0.01) / 4
        p = b.P[b.kd.find(Vector((0, b.front_y, z)))[1]]
        _co, i, _d = b.kd.find(Vector((0, p.y - 0.01, z)))
        q = b.P[i] + b.N[i] * 0.008
        bt = block(b, f"kael_botao_{k}", q, Vector((0.012, 0.005, 0.012)), bevel_w=0.003)
        set_attr(bt, "panel", 2.0)
        buttons.append(bt)
    top = join([shirt, vest, *buttons], "kael_camisa_colete")
    yield "camisa e colete"

    pants_region = lambda i: b.reg[i] in ("torso", "pelvis", "thigh", "calf")
    pants_keep = lambda p: min((b.waist - 0.035) - p.z, p.z - (boot_top - 0.03))
    pants_in = lambda i: pants_region(i) and pants_keep(b.P[i]) > 0.004
    # (a calça fica inteira: sem ela sob as abas, qualquer fresta mostrava a perna oca)
    pants = shell(b, "kael_calca", pants_region, lambda i: 0.0045, pants_keep)
    edge_distance(pants)
    solidify(pants, 0.003)
    pads = []
    for side, k in ((1, b.knee_l), (-1, b.knee_r)):
        c = k + Vector((0, -0.04, 0.0))
        o = shell(b, f"kael_joelheira_{side}", lambda i: b.reg[i] in ("thigh", "calf"),
                  lambda i, c=c: 0.008 + 0.004 * max(0.0, 1 - (b.P[i] - c).length / 0.065),
                  lambda p, c=c, k=k: min(0.065 - (p - c).length, k.y + 0.01 - p.y))
        edge_distance(o)
        set_attr(o, "panel", 1.0)
        solidify(o, 0.004)
        pads.append(o)
    calca = join([pants, *pads], "kael_calca")
    yield "calça"

    glv, g_cov = gloves(b, "kael_luvas", -0.2, fingerless=True, cuff=0.003)
    boot_parts, b_cov = boots(b, "kael_botas", parts.get("clothes"), boot_top, knee_plate=False, top_flare=0.004)
    cuffb = []
    for side in (1, -1):
        o = band(b, f"kael_bota_tira_{side}", b.ankle + 0.07, {"calf", "foot"}, 0.016, 0.003, 0.009, side=side)
        set_attr(o, "panel", 1.0)
        cuffb.append(o)
    boots_obj = join(boot_parts + cuffb, "kael_botas")
    yield "luvas e botas"

    # ---------------- casaco
    cx, cy, _rx, _ry = b.section(b.waist, {"torso", "pelvis"})

    def opening(z):
        return 0.06 + 0.045 * max(0.0, (b.neck - 0.12 - z) / 0.35)

    coat_region = lambda i: b.reg[i] in ("torso", "neck", "pelvis", "uarm", "larm")

    def coat_keep(p):
        v = min(p.z - (b.waist - 0.07), min((p - b.wrist_l).length, (p - b.wrist_r).length) - 0.045,
                b.neck + 0.03 - p.z)    # sobe até debaixo da gola (o trapézio fica acima da base do pescoço)
        if p.y < cy:      # abertura da frente até a gola (antes fechava sob a gola e a camisa vazava em pontas)
            v = min(v, abs(p.x - cx) - opening(p.z))
        return v

    def coat_off(i):
        p = b.P[i]
        o = 0.010 if b.reg[i] in ("torso", "pelvis") else 0.0075
        for S in (b.shoulder_l, b.shoulder_r):       # ombros estruturados
            d = (p - (S + Vector((0, 0, 0.03)))).length
            o += 0.0005 * math.exp(-(d / 0.07) ** 2)
        return o

    coat = shell(b, "kael_casaco_corpo", coat_region, coat_off, coat_keep)
    smooth_shell(coat, b, lambda p: 1.0 if (p.z < b.chest + 0.02 and b.reg[b.kd.find(p)[1]] in ("torso", "pelvis"))
                 else 0.0, 4, min_off=0.008)
    # corpo do casaco: couro estruturado, sem simulação (não cede nos ombros); pesos suavizados
    smooth_weights(coat, 3, keep=0.6)
    edge_distance(coat)
    set_attr(coat, "trim", 1.0)

    if "cidade" in OUTFIT_ATUAL:
        import cidade
        cidade.dobras(coat, b, 0.0050)
    # lapelas
    from mathutils.bvhtree import BVHTree
    _bm = bmesh.new()
    _bm.from_mesh(coat.data)
    coat_bvh = BVHTree.FromBMesh(_bm)
    _bm.free()
    lapels = []
    for side in (1, -1):
        verts, uvs, faces = [], [], []
        n = 14
        for k in range(n + 1):
            t = k / n
            z = b.neck - 0.06 - 0.25 * t       # topo abaixo da gola (mais alto, a projeção saía do casaco e virava aba solta)
            # lapela com entalhe: topo reto e largo, máximo no peito, afina até o ponto de dobra
            if t < 0.28:
                wdt = 0.052 + 0.024 * math.sin(0.5 * math.pi * t / 0.28)
            else:
                wdt = 0.076 * (1 - (t - 0.28) / 0.72) ** 1.15 + 0.004
            for j in range(4):
                u = j / 3
                x = cx + side * (opening(z) - 0.008 + wdt * u)     # passa por cima da borda da abertura
                # projeta na superfície do casaco (raio de frente) e afasta 4-7 mm
                xr = cx + side * max(abs(x - cx), opening(z) + 0.01)    # a abertura não tem casaco
                hit, nrm, _fi, _d = coat_bvh.ray_cast(Vector((xr, b.front_y - 0.4, z)), Vector((0, 1, 0)))
                if hit is not None:
                    hit = Vector((x, hit.y, z))
                if hit is None or hit.y > b.front_y + 0.1:
                    if k > 0:        # sem casaco na frente: segue a linha de baixo (não sai em aba solta)
                        hit = Vector((x, verts[(k - 1) * 4 + j].y + 0.004 + 0.004 * (1 - u) ** 2, z))
                    else:
                        _co, i, _d = b.kd.find(Vector((x, b.front_y - 0.05, z)))
                        hit = b.P[i] + b.N[i] * 0.017
                q = hit + Vector((0, -1, 0)) * (0.004 + 0.004 * (1 - u) ** 2)     # dobra: alta na borda
                verts.append(q)
                uvs.append((u, t))
        for k in range(n):
            for j in range(3):
                a = k * 4 + j
                faces.append((a, a + 1, a + 5, a + 4) if side > 0 else (a, a + 4, a + 5, a + 1))
        o = new_rigged(f"kael_lapela_{side}", verts, faces, uvs, [[("spine_03", 1.0)]] * len(verts), b.rig)
        bm = bmesh.new()
        bm.from_mesh(o.data)
        for _ in range(12):          # superfície lisa (a projeção no corpo dá degraus)
            bmesh.ops.smooth_vert(bm, verts=list(bm.verts), factor=0.5, use_axis_x=False, use_axis_y=True,
                                  use_axis_z=False)
        bm.to_mesh(o.data)
        bm.free()
        weights_from_body(o, b, smooth=2)
        edge_distance(o)
        set_attr(o, "trim", 1.0)
        solidify(o, 0.003, rim_only=False, offset=0.0)
        recalc(o)
        lapels.append(o)
    gola = collar(b, "kael_gola", b.neck - 0.01, 0.09, 0.02, 0.02, open_deg=26, front_drop=0.55)
    solidify(coat, 0.003)
    casaco = join([coat, *lapels, gola], "kael_casaco")
    yield "casaco"

    # abas: 4 painéis (fendas atrás no meio e dos lados), caem junto às pernas
    z_t = b.waist - 0.03
    def tail_len(a):
        # cantos da barra arredondados (não retangular)
        d = min(abs(((a - g + 180) % 360) - 180) for g in (27, -27, 177, 183))
        return (z_t - (b.knee - 0.12)) * (1 - 0.1 * math.exp(-(d / 14) ** 2))

    tails = drape(b, "kael_abas", z_t, tail_len, lambda a: 0.0,
                  gap_deg=((-27, 27), (177, 183)), margin=0.024, leg_margin=0.055,
                  cols=80, rows=24, taper=0.3, hull=False,
                  flare=lambda a, t: 0.012 * t ** 1.5)
    # sem simulação: o couro simulado embolava (fendas + pernas); o caimento vem do contorno do
    # corpo + leve abertura para baixo (flare) e do afinamento dos painéis (taper)
    push_out(tails, b, 0.02)
    # (r6b) superfície lisa e borda reta: alisa tudo (bordas inclusive) e só depois garante a folga;
    # o movimento vem da física, não de dobras esculpidas
    _bm = bmesh.new()
    _bm.from_mesh(tails.data)
    for _ in range(12):
        bmesh.ops.smooth_vert(_bm, verts=_bm.verts, factor=0.5, use_axis_x=True, use_axis_y=True, use_axis_z=True)
    _bm.to_mesh(tails.data)
    _bm.free()
    push_out(tails, b, 0.016)
    import cidade
    cidade.pesos_abas(tails, b, z_t)
    edge_distance(tails)
    set_attr(tails, "trim", 1.0)

    yield "abas do casaco"
    # cinto, coldre e alças com fivelas
    acc = []
    bz = b.waist - 0.045
    cinto = band(b, "kael_cinto", bz, {"pelvis", "torso"}, 0.035, 0.005, 0.007)
    # só na abertura (e um pouco sob a borda): debaixo do casaco não aparece, e furava o couro na cintura
    cut(cinto, lambda p: opening(p.z) + 0.018 - abs(p.x - cx) if p.y < cy else -0.05)
    acc.append(cinto)
    cx2, cy2, rx2, ry2 = b.section(bz, {"pelvis", "torso"})
    acc.append(block(b, "kael_fivela", Vector((cx2, cy2 - ry2 - 0.015, bz)), Vector((0.05, 0.01, 0.042)),
                     bevel_w=0.004))
    zm = (b.thigh_top + b.knee) / 2
    def front_arc(o, cyy):
        """Só o arco da frente da alça (atrás ela some sob a aba do casaco)."""
        bm = bmesh.new()
        bm.from_mesh(o.data)
        # só a frente da coxa: a aba lateral não passa por cima da alça (antes empurrava e amassava)
        kill = [f for f in bm.faces if f.calc_center_median().y > cyy - 0.03]
        bmesh.ops.delete(bm, geom=kill, context="FACES")
        bm.to_mesh(o.data)
        bm.free()
        return o

    for k, dz in enumerate((0.07, -0.05)):
        _sx, _sy, _srx, _sry = b.section(zm + dz, {"thigh"}, side=-1)
        acc.append(front_arc(band(b, f"kael_alca_{k}", zm + dz, {"thigh"}, 0.022, 0.004, 0.006, side=-1), _sy))
        tx, ty, trx, _ = b.section(zm + dz, {"thigh"}, side=-1)
        _tx, _ty, _trx, tr_y = b.section(zm + dz, {"thigh"}, side=-1)
        acc.append(block(b, f"kael_alca_fivela_{k}", Vector((_tx - 0.01, _ty - tr_y - 0.014, zm + dz)),
                         Vector((0.026, 0.007, 0.03)), bevel_w=0.003))
    tx, ty, trx, _ = b.section(zm, {"thigh"}, side=-1)
    _tx, _ty, _trx, _try = b.section(zm, {"thigh"}, side=-1)
    # coldre na frente da coxa (aparece na abertura do casaco; do lado ficava sob a aba e vazava)
    acc.append(block(b, "kael_coldre", Vector((_tx - 0.25 * _trx, _ty - _try - 0.022, zm - 0.01)),
                     Vector((0.07, 0.034, 0.16)), bevel_w=0.008))
    for o in acc:
        set_attr(o, "panel", 1.0 if "fivela" not in o.name else 2.0)
    acess = join(acc, "kael_acessorios")
    # alças e coldre ficam por baixo das abas: a aba passa por fora deles (não vaza)
    from mathutils.bvhtree import BVHTree
    dg = bpy.context.evaluated_depsgraph_get()
    acc_bvh = BVHTree.FromObject(acess, dg)
    for v in tails.data.vertices:
        hit, nrm, _i, d = acc_bvh.find_nearest(v.co, 0.05)
        if hit is None:
            continue
        side = (v.co - hit).dot(nrm)
        if side < 0.012:
            v.co = v.co + nrm * (0.012 - side)
    smooth_shell(tails, b, lambda p: 1.0 if acc_bvh.find_nearest(p, 0.06)[0] is not None else 0.0, 3,
                 min_off=0.012)
    solidify(tails, 0.003)

    covered = []
    for i in range(len(b.P)):
        r = b.reg[i]
        cov = shirt_in(i) or pants_in(i) or g_cov[i] or b_cov[i]
        covered.append(cov)
    return {"covered": covered,
            "pieces": [(casaco, "kael_casaco", mats["coat_leather"], 2048),
                       (tails, "kael_casaco_abas", mats["coat_leather"], 1024),
                       (top, "kael_camisa_colete", mats["shirt_vest"], 1024),
                       (calca, "kael_calca", mats["pants"], 1024),
                       (glv, "kael_luvas", mats["glove_leather"], 512),
                       (boots_obj, "kael_botas", mats["boot_brown"], 1024),
                       (acess, "kael_acessorios", mats["straps"], 1024)]}


# Cada roupa é um gerador: entrega o nome da etapa e devolve {"covered", "pieces"} no fim (ver ``run``).
from cidade import outfit_iris, outfit_kael_cidade  # noqa: E402
OUTFITS = {"iris": outfit_iris, "kael_cidade": outfit_kael_cidade, "lucy": outfit_lucy_dress, "lucy_traje": outfit_lucy_suit, "kael": outfit_kael}
