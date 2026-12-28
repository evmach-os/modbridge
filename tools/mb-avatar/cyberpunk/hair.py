"""Cabelo modelado por script: cartões (fitas com alfa) e tubos sobre o crânio.

Nada do cabelo vem de asset: as mechas são fitas que andam sobre a superfície
da cabeça (achada a partir do centro aproximado do crânio, marchando para fora
até passar da pele), com volume controlado por um perfil de elevação. Por baixo
há uma "touca" opaca (faces do couro cabeludo da própria malha, afastadas)
para não aparecer pele entre as mechas. Textura de mechas gerada aqui (raiz
mais escura, pontas claras, fios com tons variados e mechas claras).
"""

from __future__ import annotations

import math

import bmesh
import bpy
import numpy as np
from mathutils import Vector, kdtree

from garments import Body, _image, _RNG, new_rigged

# ---------------------------------------------------------------------------
# Textura
# ---------------------------------------------------------------------------


def strand_texture(name: str, colors: dict, w: int = 512, h: int = 1024, opaque: bool = False,
                   density: int = 520, min_len: float = 0.55, streaks: float = 0.18,
                   liso: bool = False) -> bpy.types.Image:
    """Fios verticais; raiz em cima (v = 1), ponta em baixo. ``opaque``: fundo
    preenchido (touca e miolo do rabo de cavalo)."""
    root = np.array(colors["root"], np.float32)
    base = np.array(colors["base"], np.float32)
    tip = np.array(colors["tip"], np.float32)
    streak = np.array(colors["streak"], np.float32)
    rows = (np.arange(h, dtype=np.float32) / (h - 1))[:, None]      # 0 = raiz (linha de cima)
    t = rows[..., None]
    shade_col = np.where(t < 0.3, root + (base - root) * (t / 0.3), base + (tip - base) * ((t - 0.3) / 0.7))
    rgb = np.zeros((h, w, 3), np.float32) + (shade_col * 0.92 if opaque else shade_col)
    alpha = np.zeros((h, w), np.float32)
    xs = np.arange(w, dtype=np.float32)[None, :]
    for _ in range(density):
        x0 = _RNG.uniform(0, w)
        width = _RNG.uniform(1.2, 3.8)
        length = _RNG.uniform(min_len, 1.0) if not opaque else 1.0
        sway = _RNG.uniform(-10, 10)
        tone = _RNG.uniform(0.93, 1.05) if liso else _RNG.uniform(0.82, 1.15)
        if liso:                      # fio fino, com luz e sombra em mechas largas (não fio a fio)
            tone *= 1.0 + 0.055 * math.sin(x0 / w * 2 * math.pi * 5) + 0.03 * math.sin(x0 / w * 2 * math.pi * 11 + 1.3)
            sway *= 0.4
        col = shade_col * tone
        if _RNG.random() < streaks:
            col = col * 0.4 + streak * 0.6
        cx = x0 + sway * rows ** 1.5
        # só as colunas por onde o fio passa (fora delas a opacidade é 0): mesmo resultado, muito mais rápido
        c0 = int(math.floor(min(x0, x0 + sway) - width)) - 1
        c1 = int(math.ceil(max(x0, x0 + sway) + width)) + 2
        cols = np.arange(c0, c1) % w
        d = np.abs(((xs[:, cols] - cx) + w / 2) % w - w / 2)
        taper = np.clip((length - rows) / 0.3, 0, 1)
        a = np.clip(1.0 - d / (width * (0.35 + 0.65 * taper)), 0, 1) * (rows <= length)
        a = a * ((0.94 + 0.06 * np.cos(rows * 6 + x0 * 0.05)) if liso else (0.75 + 0.25 * np.cos(rows * 40 + x0)))   # brilho que corre pelo fio
        rgb[:, cols] = rgb[:, cols] * (1 - a[..., None]) + col * a[..., None]
        alpha[:, cols] = np.maximum(alpha[:, cols], a)
    if opaque:
        alpha[:] = 1.0
    else:
        alpha = np.clip(alpha * 1.3, 0, 1)
    rgba = np.concatenate([np.clip(rgb, 0, 1), alpha[..., None]], -1)
    return _image(name, rgba)


# ---------------------------------------------------------------------------
# Geometria da cabeça
# ---------------------------------------------------------------------------
class Head:
    def __init__(self, body: Body, eyes_obj):
        self.body = body
        P = [eyes_obj.matrix_world @ v.co for v in eyes_obj.data.vertices]
        L = [p for p in P if p.x > 0]
        R = [p for p in P if p.x < 0]
        self.eL = sum(L, Vector()) / len(L)
        self.eR = sum(R, Vector()) / len(R)
        self.eye_z = (self.eL.z + self.eR.z) / 2
        head = [p for p, r in zip(body.P, body.reg) if r == "head"]
        self.top = max(p.z for p in head)
        self.front = min(p.y for p in head if abs(p.x) < 0.02 and p.z > self.eye_z)
        self.back = max(p.y for p in head if abs(p.x) < 0.03)
        self.C = Vector((0.0, (self.front + self.back) / 2 + 0.008, self.eye_z + 0.02))
        ids = [i for i, r in enumerate(body.reg) if r in ("head", "neck")]
        self.ids = ids
        self.kd = kdtree.KDTree(len(ids))
        for k, i in enumerate(ids):
            self.kd.insert(body.P[i], k)
        self.kd.balance()

    def outside(self, q: Vector) -> bool:
        _co, k, _d = self.kd.find(q)
        i = self.ids[k]
        return (q - self.body.P[i]).dot(self.body.N[i]) > 0.0

    def surface(self, d: Vector, lift: float = 0.0) -> Vector:
        """Ponto da pele na direção ``d`` a partir de C (busca binária), mais ``lift``."""
        d = d.normalized()
        lo, hi = 0.02, 0.2
        for _ in range(18):
            mid = (lo + hi) / 2
            if self.outside(self.C + d * mid):
                hi = mid
            else:
                lo = mid
        return self.C + d * (hi + lift)

    def hairline_z(self, theta: float, front: float = 0.075, temple: float = 0.05, ear: float = 0.045,
                   behind: float = -0.01, nape: float = -0.075) -> float:
        a = abs(math.degrees(theta))
        pts = [(0, front), (55, temple), (85, ear), (120, behind), (180, nape)]
        for (a0, z0), (a1, z1) in zip(pts, pts[1:]):
            if a <= a1:
                return self.eye_z + z0 + (z1 - z0) * (a - a0) / (a1 - a0)
        return self.eye_z + nape

    def dir_at(self, theta: float, z: float) -> Vector:
        """Direção (a partir de C) para o ângulo ``theta`` em volta da cabeça (0 = frente) e altura ``z``."""
        return Vector((math.sin(theta) * 0.1, -math.cos(theta) * 0.1, z - self.C.z))


def _path(head: Head, d0: Vector, d1: Vector, n: int, lift, bend=None) -> list[Vector]:
    """Caminho sobre o crânio de d0 a d1 (interpolação esférica) com elevação lift(t)."""
    out = []
    for k in range(n + 1):
        t = k / n
        d = d0.normalized().slerp(d1.normalized(), t)
        if bend is not None:
            d = (d + bend(t)).normalized()
        out.append(head.surface(d, lift(t)))
    return out


def ribbons(head: Head, paths, widths, name: str, material, weights_fn=None, uv_seed: int = 0):
    """Fitas ao longo dos caminhos (largura por amostra), viradas para fora do crânio."""
    verts, uvs, faces, W = [], [], [], []
    rng = np.random.default_rng(uv_seed)
    for path, wfn in zip(paths, widths):
        n = len(path) - 1
        base = len(verts)
        u0 = float(rng.uniform(0, 0.6))
        for k, p in enumerate(path):
            tan = (path[min(k + 1, n)] - path[max(k - 1, 0)]).normalized()
            nrm = (p - head.C).normalized()
            side = tan.cross(nrm).normalized()
            wk = wfn(k / n)
            verts += [p - side * wk / 2, p + side * wk / 2]
            v = 1.0 - k / n
            uvs += [(u0, v), (u0 + 0.4, v)]
            ws = weights_fn(k / n, p) if weights_fn else [("head", 1.0)]
            W += [ws, ws]
        for k in range(n):
            a = base + 2 * k
            faces.append((a, a + 1, a + 3, a + 2))
    return new_rigged(name, verts, faces, uvs, W, head.body.rig, material)


def fitas_curvas(head: Head, paths, widths, name: str, material, uv_seed: int = 0):
    """Fitas que acompanham a curva do crânio: as bordas ficam 1,5 mm mais baixas que o meio (retas, elas levantavam e
    mostravam o avesso escuro em volta da cabeça)."""
    verts, uvs, faces = [], [], []
    rng = np.random.default_rng(uv_seed)
    for path, wfn in zip(paths, widths):
        n, base, u0 = len(path) - 1, len(verts), float(rng.uniform(0, 0.6))
        for k, p in enumerate(path):
            tan = (path[min(k + 1, n)] - path[max(k - 1, 0)]).normalized()
            side = tan.cross((p - head.C).normalized()).normalized()
            alto = (p - head.surface(p - head.C)).length
            for j, s in enumerate((-0.5, 0.0, 0.5)):
                q = p + side * wfn(k / n) * s
                verts.append(p if s == 0 else head.surface(q - head.C, max(0.0034, alto - 0.0015)))
                uvs.append((u0 + 0.2 * j, 1.0 - k / n))
        for k in range(n):
            for j in (0, 1):
                a = base + 3 * k + j
                faces.append((a, a + 1, a + 4, a + 3))
    return new_rigged(name, verts, faces, uvs, [[("head", 1.0)]] * len(verts), head.body.rig, material)


def scalp_cap(head: Head, name: str, material, hairline, lift: float = 0.0025) -> bpy.types.Object:
    """Touca opaca: faces da cabeça acima da linha do cabelo, afastadas da pele."""
    body = head.body
    src = body.h
    me = src.data.copy()
    obj = src.copy()
    obj.data = me
    obj.name = name
    bpy.context.collection.objects.link(obj)
    for m in list(obj.modifiers):
        if m.type != "ARMATURE":
            obj.modifiers.remove(m)
    keep = []
    for i, (p, r) in enumerate(zip(body.P, body.reg)):
        rel = p - head.C
        theta = math.atan2(rel.x, -rel.y)
        keep.append(r == "head" and p.z > hairline(theta) and not (abs(rel.x) > 0.06 and p.z < head.eye_z + 0.02
                                                                    and abs(math.degrees(theta)) < 120))
    bm = bmesh.new()
    bm.from_mesh(me)
    bm.faces.ensure_lookup_table()
    kill = [f for f in bm.faces if sum(keep[v.index] for v in f.verts) < len(f.verts)]
    bmesh.ops.delete(bm, geom=kill, context="FACES")
    bm.to_mesh(me)
    bm.free()
    for v in me.vertices:
        _co, k, _d = head.kd.find(v.co)
        i = head.ids[k]
        v.co = body.P[i] + body.N[i] * lift
    # UV: v ao longo da direção do penteado (para cima/trás), u em volta
    uvl = me.uv_layers.active.data
    for poly in me.polygons:
        for li, vi in zip(poly.loop_indices, poly.vertices):
            p = me.vertices[vi].co - head.C
            uvl[li].uv = ((math.atan2(p.x, -p.y) / (2 * math.pi) + 0.5) * 3.0, (p.z + 0.1) * 6.0)
    me.materials.clear()
    me.materials.append(material)
    for p in me.polygons:
        p.material_index = 0
        p.use_smooth = True
    for g in list(obj.vertex_groups):
        if g.name != "head":
            obj.vertex_groups.remove(g)
    hg = obj.vertex_groups.get("head") or obj.vertex_groups.new(name="head")
    hg.add(list(range(len(me.vertices))), 1.0, "REPLACE")
    return obj


def tube(points: list[Vector], radius, sides: int, name: str, material, rig, weights_fn,
         twist: float = 0.0, u_scale: float = 1.0) -> bpy.types.Object:
    """Tubo ao longo de uma curva (miolo do rabo de cavalo, anéis)."""
    verts, uvs, faces, W = [], [], [], []
    n = len(points) - 1
    prev_side = None
    for k, p in enumerate(points):
        tan = (points[min(k + 1, n)] - points[max(k - 1, 0)]).normalized()
        side = prev_side if prev_side is not None else tan.orthogonal().normalized()
        side = (side - tan * side.dot(tan)).normalized()
        prev_side = side
        up = tan.cross(side).normalized()
        r = radius(k / n)
        for j in range(sides + 1):
            a = 2 * math.pi * j / sides + twist * k / n
            verts.append(p + (side * math.cos(a) + up * math.sin(a)) * r)
            uvs.append((j / sides * u_scale, 1.0 - k / n))
            W.append(weights_fn(k / n, p))
    for k in range(n):
        for j in range(sides):
            a = k * (sides + 1) + j
            b = a + sides + 1
            faces.append((a, b, b + 1, a + 1))
    return new_rigged(name, verts, faces, uvs, W, rig, material)


def catmull(ctrl: list[Vector], n: int) -> list[Vector]:
    pts = []
    P = [ctrl[0]] + ctrl + [ctrl[-1]]
    segs = len(ctrl) - 1
    for k in range(n + 1):
        t = k / n * segs
        i = min(int(t), segs - 1)
        u = t - i
        p0, p1, p2, p3 = P[i], P[i + 1], P[i + 2], P[i + 3]
        pts.append(0.5 * ((2 * p1) + (-p0 + p2) * u + (2 * p0 - 5 * p1 + 4 * p2 - p3) * u * u
                          + (-p0 + 3 * p1 - 3 * p2 + p3) * u ** 3))
    return pts


# ---------------------------------------------------------------------------
# Penteados
# ---------------------------------------------------------------------------
def lucy_hair(body: Body, parts, colors, simple_material) -> tuple[list, Vector]:
    """Rabo de cavalo alto e longo (até o meio das costas), franja curta. Devolve
    (objetos, ponto do prendedor)."""
    head = Head(body, parts["eyes"])
    cards = simple_material("hair_cards_alpha", strand_texture("lucy_hair", colors, density=900, min_len=0.8, liso=True), alpha=True)
    opaque = simple_material("hair_cap", strand_texture("lucy_hair_cap", colors, opaque=True, density=600, liso=True))
    objs = []
    hl = lambda th: head.hairline_z(th, front=0.064, temple=0.030, ear=0.004, behind=-0.035, nape=-0.07)
    objs.append(scalp_cap(head, "hair_cap", opaque, hl))
    # prendedor: alto, atrás do topo
    tie_dir = Vector((0.0, 0.62, 0.78))
    T = head.surface(tie_dir, 0.012)
    strips, widths = [], []
    n_strips = 44
    for layer in range(2):
        for s in range(n_strips):
            th = math.radians(-180 + (s + 0.5 * layer) * 360 / n_strips)
            z = hl(th)
            d0 = head.dir_at(th, z)
            lift_extra = 0.0025 * layer
            # perto do prendedor a mecha volta a encostar (as pontas não ficam em leque acima dele)
            strips.append(_path(head, d0, tie_dir, 14,
                                lambda t, e=lift_extra: (0.003 + e + 0.006 * t ** 2) * (1 - 0.6 * max(0.0, (t - 0.8) / 0.2))))
            widths.append(lambda t: 0.032 - 0.026 * t ** 1.5)    # fecha no prendedor (sem pontas abertas)
    objs.append(ribbons(head, strips, widths, "hair_cards_alpha", cards, uv_seed=1))
    # frente como na referência: repartida no meio, franja leve até as sobrancelhas, mais longa para os lados, e duas
    # mechas compridas emoldurando o rosto, que também cobrem a têmpora e o alto da orelha
    fringe_mat = simple_material("hair_fringe_alpha",
                                 strand_texture("lucy_fringe", colors, density=700, min_len=0.72, streaks=0.12, liso=True),
                                 alpha=True)
    fr_paths, fr_w = [], []
    rng = np.random.default_rng(11)
    raiz = lambda s, k: head.dir_at(s * math.radians(1.5 + 36.5 * k), hl(0) + 0.030 - 0.012 * k)
    for s in (1, -1):
        for layer in range(3):
            n = 12
            for k in range(n):
                u = (k + 0.33 * layer) / n
                th = s * math.radians(1.5 + 53.5 * u + (5.0 if u > 0.22 else -2.5 * u / 0.22)) + float(rng.uniform(-0.03, 0.03))
                z_end = head.eye_z + 0.019 - 0.052 * u ** 2.2 + float(rng.uniform(-0.004, 0.009)) + 0.003 * layer
                lift = 0.005 + 0.0025 * layer
                cheio = 0.012 - 0.003 * u
                fr_paths.append(_path(head, raiz(s, u), head.dir_at(th, z_end), 14,
                                      lambda t, l=lift, c=cheio: l + c * math.sin(math.pi * min(1.0, t * 0.8 + 0.1)) + 0.002 * t))
                wid = float(rng.uniform(0.010, 0.016))
                fr_w.append(lambda t, w=wid: w * (0.75 + 0.25 * min(1.0, t * 4)) * (1 - 0.85 * max(0.0, (t - 0.45) / 0.55) ** 1.6))
    objs.append(ribbons(head, fr_paths, fr_w, "hair_fringe_alpha", fringe_mat, uv_seed=2))
    objs.append(_side_locks(head, hl, fringe_mat, raiz))
    # rabo de cavalo: sobe e cai pelas costas até o meio
    sp2 = _bone_z(body, "spine_02")
    back_y = lambda z: max([p.y for p, r in zip(body.P, body.reg)
                            if abs(p.z - z) < 0.02 and abs(p.x) < 0.06 and r in ("torso", "neck", "head", "pelvis")]
                           or [head.back])
    up = T + Vector((0, 0.05, 0.012))
    c1 = Vector((0, head.back + 0.055, head.eye_z + 0.0))
    c2 = Vector((0, max(back_y(body.neck) + 0.06, head.back + 0.02), body.neck - 0.01))
    c3 = Vector((0, back_y((body.neck + sp2) / 2) + 0.055, (body.neck + sp2) / 2))
    c4 = Vector((0.01, back_y(sp2) + 0.04, sp2 - 0.03))
    line = catmull([T, up, c1, c2, c3, c4], 32)
    L = len(line) - 1
    # incha logo depois do prendedor e se mantém cheio até perto da ponta (antes o seno zerava
    # a partir de 60% do comprimento e o rabo virava um fio visto de trás)
    # sai fechado do prendedor (raio do prendedor) e incha nos primeiros ~8%: antes as fitas abriam em
    # leque logo acima do prendedor e as pontas ficavam soltas
    tie_r = 0.012
    # abre devagar (~30% do comprimento): visto de frente, o rabo sai para trás e um início largo virava um
    # leque de fitas com frestas escuras acima do prendedor
    _open = lambda t: min(1.0, t / 0.3) ** 2 * (3 - 2 * min(1.0, t / 0.3))
    rad = lambda t: tie_r + ((0.018 + 0.044 * math.sin(math.pi * min(0.5, t * 1.5 + 0.1)) ** 0.7 * (1 - 0.45 * t))
                             * (1 - 0.55 * max(0.0, (t - 0.82) / 0.18)) - tie_r) * _open(t)

    def tail_w(t, p):
        if t < 0.12:
            return [("head", 1.0)]
        if t < 0.35:
            a = (t - 0.12) / 0.23
            return [("head", 1 - a), ("neck_01", a * 0.6), ("spine_03", a * 0.4)]
        a = min(1.0, (t - 0.35) / 0.4)
        return [("neck_01", 0.6 * (1 - a)), ("spine_03", 0.4 + 0.3 * a), ("spine_02", 0.3 * a)]

    objs.append(tube(line, lambda t: rad(t) * 0.92, 16, "hair_tail_core", opaque, body.rig, tail_w, u_scale=2.0))
    # prendedor: cabelo enrolado em volta da base do rabo; cobre o encontro das mechas da cabeça com o rabo
    tan0 = (line[1] - line[0]).normalized()
    wrap = [T - tan0 * 0.014, T - tan0 * 0.004, line[1], line[2]]
    objs.append(tube(wrap, lambda t: tie_r + 0.010 - 0.002 * t, 14, "hair_tie", opaque, body.rig,
                     lambda t, p: [("head", 1.0)], twist=6.0, u_scale=3.0))
    # cartões em volta do miolo (duas camadas, com giro) = volume
    tail_paths, tail_widths = [], []
    for layer, (rf, nr) in enumerate(((0.9, 14), (1.15, 12), (1.38, 9))):
        for j in range(nr):
            a0 = 2 * math.pi * j / nr + layer * 0.3
            pts = []
            prev = None
            for k, p in enumerate(line):
                tan = (line[min(k + 1, L)] - line[max(k - 1, 0)]).normalized()
                side = prev if prev is not None else Vector((1, 0, 0))
                side = (side - tan * side.dot(tan)).normalized()
                prev = side
                upv = tan.cross(side)
                a = a0 + 0.9 * k / L
                pts.append(p + (side * math.cos(a) + upv * math.sin(a)) * rad(k / L) * rf)
            end = int(L * (0.86 + 0.14 * ((j * 5) % 4) / 3))
            tail_paths.append(pts[: end + 1])
            tail_widths.append(lambda t, r=rf: 0.036 * r * max(0.08, 1 - t) ** 0.6 * (0.12 + 0.88 * _open(t)))
    # fitas do rabo: ``ribbons`` vira a largura para fora do crânio; aqui o "fora" é o eixo do rabo
    tail_mat = simple_material("hair_tail_alpha",
                               strand_texture("lucy_tail", colors, density=1100, min_len=0.8, liso=True), alpha=True)
    objs.append(_tail_ribbons(line, tail_paths, tail_widths, body, tail_mat, tail_w))
    return objs, T, line[min(3, L)] - line[0]


def _side_locks(head: Head, hl, material, raiz):
    """Mechas compridas dos dois lados: saem da risca, passam pela têmpora e caem na frente da orelha até o alto do peito."""
    body = head.body
    rng = np.random.default_rng(23)
    paths, widths = [], []
    frente = lambda x, z: min([p.y for p, r in zip(body.P, body.reg)
                               if abs(p.z - z) < 0.015 and abs(abs(p.x) - x) < 0.02 and r in ("torso", "neck", "head")] or [0.0])
    for s in (1, -1):
        for k in range(9):
            u = k / 8
            j = float(rng.uniform(-1, 1))
            d0 = raiz(s, 0.55 + 0.45 * u)
            th = s * math.radians(58 + 30 * u)
            d1 = head.dir_at(th, head.eye_z - 0.004)
            topo = _path(head, d0, d1, 9, lambda t: 0.007 + 0.010 * math.sin(math.pi * min(1.0, t * 0.9 + 0.05)) + 0.0015 * (k % 3))
            q = topo[-1]
            fim = body.bust_z + 0.075 + 0.05 * u + 0.018 * j
            pts = list(topo)
            n = 16
            for i in range(1, n + 1):
                t = i / n
                z = q.z + (fim - q.z) * t
                x = abs(q.x) + 0.006 * math.sin(math.pi * t) - 0.010 * t + 0.0025 * j * t
                y0 = q.y - 0.012 * t
                # abaixo do queixo a mecha acompanha a frente do pescoço, da gola e do ombro, sem entrar neles
                if z < head.eye_z - 0.085:
                    y0 = min(y0, frente(x, z) - 0.016 - 0.002 * (k % 3))
                pts.append(Vector((s * x, y0, z)))
            for _ in range(3):              # tira os cantos onde a mecha muda de apoio
                pts = [pts[0]] + [(a + b * 2 + c) / 4 for a, b, c in zip(pts, pts[1:], pts[2:])] + [pts[-1]]
            paths.append(pts)
            w = float(rng.uniform(0.013, 0.020))
            widths.append(lambda t, w=w: w * (1 - 0.8 * max(0.0, (t - 0.45) / 0.55) ** 1.5))
    queixo = head.eye_z - 0.10

    def peso(t, p):
        a = min(1.0, max(0.0, (queixo - p.z) / 0.14))
        return [("head", 1.0)] if a <= 0 else [("head", 1 - 0.8 * a), ("neck_01", 0.35 * a), ("spine_03", 0.45 * a)]
    return ribbons(head, paths, widths, "hair_side_alpha", material, weights_fn=peso, uv_seed=5)


def _bone_z(body: Body, name: str) -> float:
    from garments import bone_head
    return bone_head(body.rig, name).z


def _tail_ribbons(line, paths, widths, body, material, weights_fn):
    verts, uvs, faces, W = [], [], [], []
    rng = np.random.default_rng(7)
    L = len(line) - 1
    for path, wfn in zip(paths, widths):
        n = len(path) - 1
        base = len(verts)
        u0 = float(rng.uniform(0, 0.6))
        for k, p in enumerate(path):
            tan = (path[min(k + 1, n)] - path[max(k - 1, 0)]).normalized()
            axis = line[min(k, L)]
            nrm = (p - axis).normalized()
            side = tan.cross(nrm).normalized()
            wk = wfn(k / max(n, 1))
            verts += [p - side * wk / 2, p + side * wk / 2]
            v = 1.0 - k / L
            uvs += [(u0, v), (u0 + 0.4, v)]
            ws = weights_fn(k / L, p)
            W += [ws, ws]
        for k in range(n):
            a = base + 2 * k
            faces.append((a, a + 1, a + 3, a + 2))
    return new_rigged("hair_tail_alpha", verts, faces, uvs, W, body.rig, material)


def kael_hair(body: Body, parts, colors, simple_material) -> list:
    """Mechas médias repartidas do lado esquerdo: volume no topo varrendo para a
    direita, lado curto da risca, laterais e nuca curtas, franja varrendo a testa
    acima das sobrancelhas (não cobre os olhos)."""
    head = Head(body, parts["eyes"])
    cards = simple_material("hair_cards_alpha",
                            strand_texture("kael_hair", colors, density=700, min_len=0.8, streaks=0.22), alpha=True)
    cap_colors = dict(colors, root=colors["base"])         # sem raiz escura aparecendo entre as mechas
    opaque = simple_material("hair_cap", strand_texture("kael_hair_cap", cap_colors, opaque=True, density=420))
    hl = lambda th: head.hairline_z(th, front=0.078, temple=0.058, ear=0.05, behind=0.012, nape=-0.045)
    objs = [scalp_cap(head, "hair_cap", opaque, hl, lift=0.003)]
    rng = np.random.default_rng(5)
    th_part = math.radians(24)                                # risca do lado esquerdo
    front = head.dir_at(th_part, hl(th_part) + 0.012)
    crown = Vector((math.sin(th_part) * 0.03, 0.06, 0.1))
    part = lambda s: front.normalized().slerp(crown.normalized(), s)
    strips, widths = [], []
    # lado grande (direita): do alto da risca, varrendo por cima até a têmpora/lateral direita
    for layer in range(2):
        n = 20 - 4 * layer
        for k in range(n):
            sv = (k + 0.5 * layer) / n
            if sv < 0.18 and layer == 0:
                continue                                       # a frente é da franja
            th_end = -math.radians(40 + 130 * sv) + float(rng.uniform(-0.05, 0.05))
            d1 = head.dir_at(th_end, hl(th_end) + 0.004)
            top = (0.024 - 0.008 * sv) * (1 - 0.3 * layer)
            strips.append(_path(head, part(sv), d1, 16,
                                lambda t, v=top, q=1.25 + 0.65 * min(1.0, sv / 0.35), l=layer:
                                0.0055 - 0.001 * l + (v - 0.0025) * math.sin(math.pi * min(1.0, t * q)) ** 0.6))
            widths.append(lambda t, l=layer: (0.044 - 0.006 * l) * (1 - 0.45 * t))
    # lado curto da risca (esquerda): mechas baixas até a lateral
    for k in range(12):
        sv = (k + 0.5) / 12
        th_end = math.radians(70 + 90 * sv)
        d1 = head.dir_at(th_end, hl(th_end) + 0.004)
        strips.append(_path(head, part(sv), d1, 12,
                            lambda t: 0.0038 + 0.005 * math.sin(math.pi * t) ** 0.8 * (1 - t)))
        widths.append(lambda t: 0.04 * (1 - 0.4 * t))
    # nuca: do cocuruto para baixo, curto
    # sobe com o mesmo volume do topo atrás; nos lados fica por baixo das mechas de cima (saindo, via-se de frente o avesso delas)
    for k in range(26):
        th_end = math.radians(104 + 152 * k / 25)
        d1 = head.dir_at(th_end, hl(th_end) + 0.006)
        alto = 0.0005 + 0.0115 * math.sin(math.pi * k / 25) ** 1.5      # rente nos lados, cheio só atrás
        strips.append(_path(head, crown, d1, 14, lambda t, v=alto: 0.0035 + v * math.sin(math.pi * min(1.0, t * 1.15)) ** 0.6))
        widths.append(lambda t: 0.042 * (1 - 0.4 * t))
    objs.append(fitas_curvas(head, strips, widths, "hair_cards_alpha", cards, uv_seed=3))
    # franja: sai da frente da risca e varre a testa para a direita, acima das sobrancelhas
    fr, fw = [], []
    brow = head.eye_z + 0.038
    for k in range(11):
        u = k / 10
        d0 = part(0.04 + 0.16 * u)
        x_end = 0.02 - 0.1 * u - float(rng.uniform(0.0, 0.01))
        z_end = brow + 0.012 * u + float(rng.uniform(-0.003, 0.006))
        d1 = Vector((x_end, head.front - 0.004 - head.C.y, z_end - head.C.z))
        fr.append(_path(head, d0, d1, 14,
                        lambda t: 0.006 + 0.018 * math.sin(math.pi * min(1.0, t * 1.05)) ** 0.8 + 0.004 * t))
        wd = float(rng.uniform(0.034, 0.042))
        fw.append(lambda t, w=wd: w * max(0.1, 1 - t) ** 0.7)
    objs.append(ribbons(head, fr, fw, "hair_fringe_alpha", cards, uv_seed=4))
    return objs
