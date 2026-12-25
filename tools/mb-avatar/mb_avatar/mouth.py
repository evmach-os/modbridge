"""Boca que mexe com a voz (``--boca``): mandíbula, lábios e cantos no próprio .nif.

O esqueleto do Skyrim não tem osso de boca (o rosto vanilla usa .tri, que uma armadura não pode ter). Aqui a malha da
pele ganha cinco ossos a mais, todos **cópias do osso da cabeça** (mesmo nome, mesma transformação): o motor liga os
cinco à cabeça e o rosto fica rígido, como antes. O plugin (``Mouth.cpp``) troca esses cinco por nós dele, filhos da
cabeça, enquanto ela fala. ``<nome>.mouth.json``, ao lado do .nif, diz quais são e a pose de cada vogal.

A linha dos lábios sai da própria malha: na base do MakeHuman o lábio de cima e o de baixo só se ligam pelos cantos,
então dois pontos encostados mas longe um do outro pela superfície estão em lábios diferentes.

Extras: os dentes, a escuridão de dentro da boca e cinco desenhos de boca (escondidos; ``[avatar] mouth = "texture"``).
"""

from __future__ import annotations

import heapq
import io
import math
from dataclasses import dataclass, field

from . import gltf, subdivide
from . import vmath as V
from .skeleton import Skeleton

HEAD = "NPC Head [Head]"
SEP = "#boca"
BONES = ["mandibula", "labio_baixo", "labio_cima", "canto_e", "canto_d"]
PSEUDO = [f"{HEAD}{SEP}{i}" for i in range(len(BONES))]
VOWELS = "AEIOU"

# Pose de cada formato com a boca toda aberta, para uma boca de meia largura 1 (o resto escala): graus que a mandíbula
# desce; lábio de baixo e de cima (frente, cima); canto (para fora, frente, cima).
SHAPES = {
    "neutro": (4.0, (0.00, 0.00), (0.00, 0.03), (0.00, 0.00, 0.00)),
    "A": (8.5, (0.00, -0.02), (0.00, 0.08), (-0.04, 0.00, -0.04)),
    "E": (5.0, (0.00, -0.03), (0.00, 0.08), (0.12, -0.05, 0.02)),
    "I": (2.6, (0.00, -0.04), (0.00, 0.08), (0.18, -0.07, 0.04)),
    "O": (6.0, (0.10, 0.04), (0.12, 0.02), (-0.24, 0.08, 0.00)),
    "U": (3.2, (0.20, 0.06), (0.22, 0.00), (-0.34, 0.14, 0.00)),
}


def bone_name(b: str) -> str:
    """Nome que vai para o .nif (as cópias voltam a ser a cabeça)."""
    return b.split(SEP)[0]


def register(sk: Skeleton) -> None:
    """Põe os ossos da boca no esqueleto em memória, logo depois da cabeça."""
    if PSEUDO[0] in sk.world:
        return
    at = sk.order.index(HEAD) + 1
    sk.order[at:at] = PSEUDO
    for b in PSEUDO:
        sk.world[b] = sk.world[HEAD]
        sk.parent[b] = HEAD


@dataclass
class Rig:
    lip: V.Vec                    # centro da linha dos lábios (mundo do esqueleto)
    half: float                   # meia largura da boca
    corner: V.Vec                 # canto do lado +x
    pivot: V.Vec                  # eixo da mandíbula
    lower: list[float] = field(default_factory=list)   # por vértice soldado: 0 (cima) a 1 (mandíbula)
    weld: list[int] = field(default_factory=list)      # vértice → vértice soldado
    points: list = field(default_factory=list)         # posições soldadas
    inside: list[int] = field(default_factory=list)    # como weld, para a malha de split_inside


def _smooth(t: float) -> float:
    t = min(1.0, max(0.0, t))
    return t * t * (3 - 2 * t)


def _geodesic(adj, src: int, limit: float) -> dict[int, float]:
    dist: dict[int, float] = {}
    heap = [(0.0, src)]
    while heap:
        d, u = heapq.heappop(heap)
        if u in dist or d > limit:
            continue
        dist[u] = d
        for v, w in adj[u].items():
            if v not in dist:
                heapq.heappush(heap, (d + w, v))
    return dist


def analyze(P, T) -> Rig:
    key: dict[tuple, int] = {}
    weld = [key.setdefault((round(p[0], 2), round(p[1], 2), round(p[2], 2)), len(key)) for p in P]
    pts = list(key)
    adj: list[dict[int, float]] = [{} for _ in pts]
    for t in T:
        a, b, c = (weld[i] for i in t)
        for i, j in ((a, b), (b, c), (c, a)):
            if i != j:
                adj[i][j] = adj[j][i] = math.dist(pts[i], pts[j])
    top = max(p[2] for p in pts)
    mid = [i for i, p in enumerate(pts) if abs(p[0]) < 0.3 and p[2] > top - 18]
    nose = max(mid, key=lambda i: pts[i][1])
    n = pts[nose]
    dn = _geodesic(adj, nose, 12.0)
    near = [i for i, p in enumerate(pts) if i in dn and abs(p[0]) < 4 and n[2] - 5 < p[2] < n[2] and p[1] > n[1] - 5]
    # encostados no espaço, longe pela superfície: (de cima, de baixo)
    pairs = [(i, j) for i in near for j in near
             if dn[i] + 0.7 < dn[j] and math.dist(pts[i], pts[j]) < 0.16]
    centre = [(i, j) for i, j in pairs if abs(pts[i][0]) < 0.3]
    if not centre:
        raise ValueError("boca: não achei a linha dos lábios nesta malha (os lábios precisam ser separados)")
    up, low = max(centre, key=lambda q: pts[q[0]][1])
    lip = V.scale(V.add(pts[up], pts[low]), 0.5)
    half = max(max(abs(pts[i][0]), abs(pts[j][0])) for i, j in pairs) * 1.08
    line = sorted({pts[i] for i, _ in pairs})
    edge = max(line, key=lambda p: p[0])
    corner = (half, edge[1] - 0.05, edge[2])

    du, dl = _geodesic(adj, up, 14.0), _geodesic(adj, low, 14.0)
    lower = [_smooth(0.5 + (du.get(i, 99.0) - dl.get(i, 99.0)) / (1.1 * half)) if i in du or i in dl else 0.0
             for i in range(len(pts))]
    pivot = (0.0, lip[1] - 9.2, lip[2] + 2.0)
    return Rig(lip, half, corner, pivot, lower, weld, pts)


def _gauss(p, c, r) -> float:
    return math.exp(-((p[0] - c[0]) ** 2 + ((p[1] - c[1]) * 0.6) ** 2 + (p[2] - c[2]) ** 2) / (r * r))


def weights(rig: Rig, P, W, weld: list[int] | None = None) -> list[list[tuple[str, float]]]:
    """Tira da cabeça a parte que é da mandíbula, dos lábios e dos cantos. O pescoço não muda."""
    out = []
    weld = rig.weld if weld is None else weld
    lx, ly, lz = rig.lip
    h = rig.half
    for i, (p, ws) in enumerate(zip(P, W)):
        head = sum(w for b, w in ws if b == HEAD)
        if head <= 0.01 or p[1] < rig.pivot[1] or p[2] > lz + 2.5 * h or p[2] < lz - 7.0:
            out.append(ws)
            continue
        low = rig.lower[weld[i]]
        # mandíbula: some para trás (bochecha, fundo da boca) e para baixo do queixo
        jaw = low * _smooth((p[1] - rig.pivot[1] - 1.0) / 4.5)
        d = abs(p[2] - lz)
        lipness = math.exp(-(d / (0.55 * h)) ** 2) * _smooth(1.15 - abs(p[0]) / h) * _smooth((p[1] - ly + 2.2) / 1.2)
        corner = [0.85 * _gauss(p, (s * h, rig.corner[1], rig.corner[2]), 0.62 * h) for s in (1, -1)]
        c = min(0.9, sum(corner))
        m = {
            PSEUDO[3]: corner[0], PSEUDO[4]: corner[1],
            PSEUDO[1]: jaw * lipness * (1 - c),
            PSEUDO[0]: jaw * (1 - lipness) * (1 - c),
            PSEUDO[2]: (1 - low) * lipness * (1 - c),
        }
        total = sum(m.values())
        if total < 0.004:
            out.append(ws)
            continue
        new = [(b, w * head) for b, w in m.items() if w > 0.004]
        rest = [(b, w) for b, w in ws if b != HEAD] + [(HEAD, head * max(0.0, 1.0 - total))]
        # quatro influências no máximo: as menores saem antes de normalizar
        new = sorted([x for x in new + rest if x[1] > 0.004], key=lambda x: -x[1])[:4]
        s = sum(w for _, w in new)
        out.append([(b, w / s) for b, w in new])
    return out


# ---- extras: dentes, escuro de dentro e desenhos -------------------------------------------------------------------

def _png(img) -> bytes:
    buf = io.BytesIO()
    img.save(buf, "PNG")
    return buf.getvalue()


def _inside_png() -> bytes:
    """Do vermelho atrás dos lábios (em cima) ao escuro do fundo."""
    from PIL import Image
    img = Image.new("RGBA", (4, 64))
    for y in range(64):
        t = _smooth(y / 40.0)
        for x in range(4):
            img.putpixel((x, y), (*(int(a + (b - a) * t) for a, b in zip((128, 62, 60), (26, 9, 9))), 255))
    return _png(img)


def split_inside(av: gltf.Avatar, rig: Rig, sm: subdivide.Mesh):
    """Tira da malha da pele o interior da boca (que usa a textura da pele e ficaria claro) → (material, malha)."""
    lx, ly, lz = rig.lip
    size = 0.5
    cell: dict[tuple, list[int]] = {}        # triângulos do rosto por quadrado de (x, z)
    for t, tri in enumerate(sm.T):
        q = [sm.P[i] for i in tri]
        if max(p[1] for p in q) > ly - 9 and abs(q[0][0]) < 6 and abs(q[0][2] - lz) < 7:
            for i in range(math.floor(min(p[0] for p in q) / size), math.floor(max(p[0] for p in q) / size) + 1):
                for j in range(math.floor(min(p[2] for p in q) / size), math.floor(max(p[2] for p in q) / size) + 1):
                    cell.setdefault((i, j), []).append(t)

    def covered(p) -> bool:
        """Tem pele na frente (para +Y)?"""
        for t in cell.get((math.floor(p[0] / size), math.floor(p[2] / size)), ()):
            a, b, c = (sm.P[i] for i in sm.T[t])
            det = (b[0] - a[0]) * (c[2] - a[2]) - (c[0] - a[0]) * (b[2] - a[2])
            if abs(det) < 1e-9:
                continue
            u = ((p[0] - a[0]) * (c[2] - a[2]) - (c[0] - a[0]) * (p[2] - a[2])) / det
            v = ((b[0] - a[0]) * (p[2] - a[2]) - (p[0] - a[0]) * (b[2] - a[2])) / det
            if u >= 0 and v >= 0 and u + v <= 1 and a[1] + u * (b[1] - a[1]) + v * (c[1] - a[1]) > p[1] + 0.12:
                return True
        return False

    mids = [V.scale(V.add(V.add(sm.P[a], sm.P[b]), sm.P[c]), 1 / 3) for a, b, c in sm.T]
    ok = [ly - 9 < m[1] < ly - 0.12 and abs(m[0]) < 4 and abs(m[2] - lz) < 4 and covered(m) for m in mids]
    touch: dict[int, list[int]] = {}
    for t, tri in enumerate(sm.T):
        for i in tri:
            touch.setdefault(rig.weld[i], []).append(t)
    seed = min((t for t in range(len(mids)) if ok[t] and abs(mids[t][0]) < 0.6),
               key=lambda t: math.dist(mids[t], (0.0, ly - 3.5, lz)), default=None)
    if seed is None:
        return None
    inside, stack = {seed}, [seed]
    while stack:
        for i in sm.T[stack.pop()]:
            for u in touch[rig.weld[i]]:
                if ok[u] and u not in inside:
                    inside.add(u)
                    stack.append(u)
    index: dict[int, int] = {}
    out = subdivide.Mesh([], [], [], [], [], [])
    for t in sorted(inside):
        for i in sm.T[t]:
            if i not in index:
                index[i] = len(out.P)
                out.P.append(sm.P[i])
                out.N.append(sm.N[i])
                out.W.append(sm.W[i])
                out.UV.append((0.5, min(0.98, max(0.02, (ly - sm.P[i][1] - 0.2) / 3.5))))
        out.T.append(tuple(index[i] for i in sm.T[t]))
        out.tri_tag.append(False)
    keep = [t for t in range(len(sm.T)) if t not in inside]
    sm.T, sm.tri_tag = [sm.T[t] for t in keep], [sm.tri_tag[t] for t in keep]
    # vértices soldados desta parte, para os pesos saírem iguais aos da pele na emenda
    rig.inside = [rig.weld[i] for i in index]
    return gltf.Material(name="boca_dentro", base_texture=_add_image(av, "boca_dentro", _inside_png())), out


def _teeth_png() -> bytes:
    from PIL import Image, ImageDraw, ImageFilter
    img = Image.new("RGBA", (512, 128), (206, 198, 184, 255))
    d = ImageDraw.Draw(img)
    x = 256.0
    for w in (46, 38, 40, 36, 34, 34):       # do meio para os lados
        for s in (-1, 1):
            e = x + w if s > 0 else 512 - x - w
            d.line([(e, 0), (e, 128)], fill=(120, 104, 92, 255), width=4)
        x += w
    d.line([(256, 0), (256, 128)], fill=(120, 104, 92, 255), width=4)
    d.rectangle((0, 0, 512, 26), fill=(142, 82, 78, 255))      # gengiva
    return _png(img.filter(ImageFilter.GaussianBlur(2)))


def _mouth_png(skin: tuple[int, int, int], lip: tuple[int, int, int]) -> bytes:
    """Cinco bocas lado a lado (A, E, I, O, U), 256 x 256 cada, com o fundo transparente."""
    from PIL import Image, ImageDraw, ImageFilter
    sheet = Image.new("RGBA", (1280, 256), (*skin, 0))
    dark = tuple(int(c * 0.72) for c in lip)
    #        meia largura, meia altura do vão, dentes em cima (fração do vão), língua
    looks = {"A": (76, 62, 0.22, True), "E": (88, 38, 0.34, True), "I": (94, 22, 0.62, False),
             "O": (52, 50, 0.0, False), "U": (36, 28, 0.0, False)}
    for k, v in enumerate(VOWELS):
        w, h, teeth, tongue = looks[v]
        s = 4
        cell = Image.new("RGBA", (256 * s, 256 * s), (*lip, 0))
        d = ImageDraw.Draw(cell)
        cx, cy, t = 128 * s, 128 * s, 17 * s
        # por baixo, a pele: apaga a boca parada (os cantos dela sobram nas vogais fechadas)
        base = Image.new("L", cell.size, 0)
        ImageDraw.Draw(base).ellipse((cx - 108 * s, cy - 46 * s, cx + 108 * s, cy + 40 * s), fill=255)
        cell = Image.new("RGBA", cell.size, (*skin, 255))
        cell.putalpha(base.filter(ImageFilter.GaussianBlur(9 * s)))
        d = ImageDraw.Draw(cell)
        d.ellipse((cx - w * s - t, cy - h * s - t, cx + w * s + t, cy + h * s + t * 1.35), fill=(*lip, 255))
        gap = Image.new("L", cell.size, 0)
        ImageDraw.Draw(gap).ellipse((cx - w * s, cy - h * s, cx + w * s, cy + h * s), fill=255)
        inside = Image.new("RGBA", cell.size, (38, 12, 12, 255))
        di = ImageDraw.Draw(inside)
        if tongue:
            di.ellipse((cx - w * s * 0.62, cy + h * s * 0.30, cx + w * s * 0.62, cy + h * s * 1.7), fill=(128, 58, 56, 255))
        if teeth:
            di.rectangle((0, 0, cell.size[0], cy - h * s + int(2 * h * s * teeth)), fill=(214, 206, 192, 255))
        cell.paste(inside, (0, 0), gap)
        d.arc((cx - w * s, cy - h * s, cx + w * s, cy + h * s), 0, 360, fill=(*dark, 255), width=3 * s)
        cell = cell.filter(ImageFilter.GaussianBlur(3)).resize((256, 256), Image.LANCZOS)
        sheet.paste(cell, (k * 256, 0))
    return _png(sheet)


def _sample(av: gltf.Avatar, mat: gltf.Material, uvs) -> tuple[int, int, int]:
    from PIL import Image
    if mat.base_texture is None or not uvs:
        return (190, 130, 115)
    img = Image.open(io.BytesIO(av.images[mat.base_texture].data)).convert("RGB")
    px = [img.getpixel((int(u % 1.0 * img.width) % img.width, int(v % 1.0 * img.height) % img.height)) for u, v in uvs]
    return tuple(sorted(c[i] for c in px)[len(px) // 2] for i in range(3))


def _add_image(av: gltf.Avatar, name: str, data: bytes) -> int:
    av.images.append(gltf.Image(name=name, data=data, mime="image/png"))
    return len(av.images) - 1


def _grid(rows, normal_sign=1.0):
    """Faixa de linhas de (posição, uv) → malha virada para a frente (+Y)."""
    P, UV, T = [], [], []
    n = len(rows[0])
    for r in rows:
        for p, uv in r:
            P.append(p)
            UV.append(uv)
    for i in range(len(rows) - 1):
        for j in range(n - 1):
            a, b, c, d = i * n + j, i * n + j + 1, (i + 1) * n + j, (i + 1) * n + j + 1
            for t in ((a, b, c), (b, d, c)):
                g = V.cross(V.sub(P[t[1]], P[t[0]]), V.sub(P[t[2]], P[t[0]]))
                T.append(t if g[1] * normal_sign >= 0 else (t[0], t[2], t[1]))
    N = [(0.0, 0.0, 0.0)] * len(P)
    for t in T:
        g = V.cross(V.sub(P[t[1]], P[t[0]]), V.sub(P[t[2]], P[t[0]]))
        for i in t:
            N[i] = V.add(N[i], g)
    return subdivide.Mesh(P, [V.normalize(x) for x in N], UV, [[] for _ in P], T, [False] * len(T))


def _skin_front(P, x: float, z: float) -> float | None:
    """Até onde a pele chega à frente perto de (x, z)."""
    for r in (0.3, 0.5, 0.9):
        ys = [p[1] for p in P if abs(p[0] - x) < r and abs(p[2] - z) < r]
        if ys:
            return max(ys)
    return None


def extras(av: gltf.Avatar, mat: gltf.Material, rig: Rig, P, N, UV):
    """[(material, malha, pesos, escondida)]: dentes de cima e de baixo e os cinco desenhos."""
    out = []
    h, (lx, ly, lz) = rig.half, rig.lip
    teeth = _add_image(av, "boca_dentes", _teeth_png())
    tm = gltf.Material(name="boca_dentes", base_texture=teeth, double_sided=True)
    tl = gltf.Material(name="boca_dentes_baixo", base_texture=teeth, double_sided=True)

    def arch(top: float, bottom: float, front: float, flip: bool):
        rows = []
        for v, z in ((0.0, top), (1.0, bottom)):
            row = []
            for k in range(13):
                a = -1 + 2 * k / 12
                x = a * 0.80 * h
                row.append(((x, front - 0.75 * h * a * a, z), (0.5 + 0.5 * a, 1 - v if flip else v)))
            rows.append(row)
        return _grid(rows)

    back = ly - 0.62 * h
    out.append((tm, arch(lz + 0.30 * h, lz - 0.16 * h, back, False), HEAD, False))
    out.append((tl, arch(lz - 0.10 * h, lz - 0.50 * h, back - 0.10 * h, True), PSEUDO[0], False))

    lips = [uv for p, n, uv in zip(P, N, UV) if abs(p[0]) < 0.5 * h and 0.12 * h < lz - p[2] < 0.35 * h and n[1] > 0.4]
    cheek = [uv for p, n, uv in zip(P, N, UV) if 1.2 * h < abs(p[0]) < 1.6 * h and abs(p[2] - lz) < 0.4 * h and n[1] > 0.2]
    sheet = _add_image(av, "boca_desenhos", _mouth_png(_sample(av, mat, cheek), _sample(av, mat, lips)))
    size = 1.30 * h                       # meio lado do quadrado do desenho
    lz -= 0.08 * h
    near = [p for p in P if p[1] > ly - 3 and abs(p[2] - lz) < 2 * size]
    for k, v in enumerate(VOWELS):
        dm = gltf.Material(name=f"boca_{v}", base_texture=sheet, alpha_mode="BLEND")
        rows = []
        for j in range(9):
            fz = 1 - 2 * j / 8
            row = []
            for i in range(9):
                fx = -1 + 2 * i / 8
                x, z = lx + fx * size, lz + fz * size
                s = _skin_front(near, x, z)
                y = (s if s is not None else ly - 0.5 * h * fx * fx) + 0.06
                # +x do jogo fica à esquerda de quem olha de frente
                row.append(((x, y, z), ((k + 0.5 - 0.5 * fx) / 5, 0.5 - 0.5 * fz)))
            rows.append(row)
        out.append((dm, _grid(rows), HEAD, True))
    return out


# ---- arquivo do plugin -----------------------------------------------------------------------------------------------

def document(name: str, rig: Rig, sk: Skeleton, shapes: list[tuple[str, list[str]]]) -> dict:
    """``shapes``: (nome da forma, ossos dela na ordem do .nif), só as que têm os ossos da boca."""
    inv = sk.world[HEAD].inverse()
    Rh = sk.world[HEAD].R
    toh = lambda d: tuple(sum(Rh[3 * r + c] * d[r] for r in range(3)) for c in range(3))    # direção: mundo → cabeça
    piv = inv.apply(rig.pivot)
    h = rig.half
    axis = toh((1.0, 0.0, 0.0))
    if max(abs(abs(a) - round(abs(a))) for a in axis) > 0.02:
        raise ValueError("boca: o osso da cabeça não está alinhado com os eixos (as poses são em graus nos eixos dele)")
    poses = {}
    for s, (deg, lb, lc, ct) in SHAPES.items():
        turn = [round(-deg * a, 4) + 0.0 for a in axis]      # descer o queixo = girar em -X
        # canto e lábio de baixo acompanham a mandíbula: o canto pela metade
        r = math.radians(deg)
        arm = V.sub(rig.corner, rig.pivot)
        fall = -0.45 * arm[1] * math.sin(r)
        row = lambda rot, d: [*rot, *(round(x, 4) + 0.0 for x in toh(d))]
        poses[s] = [
            row(turn, (0, 0, 0)),
            row(turn, (0, lb[0] * h, lb[1] * h)),
            row((0.0, 0.0, 0.0), (0, lc[0] * h, lc[1] * h)),
            row((0.0, 0.0, 0.0), (ct[0] * h, ct[1] * h, ct[2] * h + fall)),
            row((0.0, 0.0, 0.0), (-ct[0] * h, ct[1] * h, ct[2] * h + fall)),
        ]
    return {
        "versao": 1, "avatar": name, "osso": HEAD,
        "ossos": [{"nome": b, "pivo": [round(x, 4) for x in piv]} for b in BONES],
        "poses": poses,
        "formas": [{"nome": n, "ossos": [bones.index(p) for p in PSEUDO]} for n, bones in shapes],
        "desenhos": {v: f"boca_{v}" for v in VOWELS},
    }


def local(doc: dict, weight: dict[str, float], bone: int) -> V.Xf:
    """Transformação local do osso (filho da cabeça) para uma mistura de formatos: a mesma conta do plugin."""
    row = [sum(doc["poses"][s][bone][i] * w for s, w in weight.items()) for i in range(6)]
    X, Y, Z = (1.0, 0.0, 0.0), (0.0, 1.0, 0.0), (0.0, 0.0, 1.0)
    R = V.mmul(V.axis_angle(Z, math.radians(row[2])),
               V.mmul(V.axis_angle(Y, math.radians(row[1])), V.axis_angle(X, math.radians(row[0]))))
    p = tuple(doc["ossos"][bone]["pivo"])
    return V.Xf(R, V.add(V.sub(p, V.mvec(R, p)), tuple(row[3:])), 1.0)
