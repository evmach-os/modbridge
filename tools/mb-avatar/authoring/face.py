"""Rosto a partir de uma referência de frente: a malha vai para as proporções dela e a pele é projetada no rosto.

``PONTOS``: pares (malha, referência). Na malha, em milímetros a partir da altura dos olhos (x para o lado, z para cima); na
referência, em pixels a partir do meio do rosto (x) e na altura da imagem (y). Só um lado: o outro é o espelho.
"""

from __future__ import annotations

from pathlib import Path

import bpy
import numpy as np
from mathutils import Vector

ROSTOS = Path(__file__).resolve().parent / "rostos"

# (x, z na malha em mm) -> (x a partir do meio, y na referência em px)
PONTOS = {
    "canto_interno": ((17.5, -1.0), (62.5, 563)), "canto_externo": ((40.5, -1.5), (162, 543)),
    "palpebra_cima": ((28.5, 3.8), (113, 526)), "palpebra_baixo": ((28.5, -5.0), (113, 565)),
    "palpebra_cima_dentro": ((22.0, 2.4), (87, 538)), "palpebra_cima_fora": ((36.0, 3.2), (142, 528)),
    "palpebra_baixo_dentro": ((22.0, -3.6), (87, 565)), "palpebra_baixo_fora": ((36.0, -4.0), (142, 558)),
    "nariz_asa": ((14.5, -36.0), (56, 690)), "nariz_ponta": ((0.0, -29.0), (0, 672)), "nariz_base": ((0.0, -44.0), (0, 716)),
    "labio_cima": ((0.0, -52.5), (0, 760)), "arco": ((5.5, -51.5), (17, 754)), "labio_meio": ((0.0, -61.0), (0, 779)),
    "labio_baixo": ((0.0, -72.0), (0, 818)), "labio_baixo_lado": ((11.0, -69.5), (42, 807)), "canto_boca": ((21.5, -62.0), (88, 760)),
    "queixo": ((0.0, -96.0), (0, 893)), "testa": ((0.0, 50.0), (0, 330)), "testa_lado": ((30.0, 45.0), (115, 350)),
    "macas": ((45.0, -25.0), (165, 640)), "nasal": ((6.0, 0.0), (24, 548)), "sobrancelha": ((28.0, 17.0), (110, 478)),
}
# contorno do rosto (o de lado, não o da frente): x, z na malha -> referência
CONTORNO = [((71.0, 0.0), (224, 545)), ((67.0, -30.0), (219, 660)), ((62.0, -57.0), (192, 750)), ((57.5, -65.0), (172, 787)),
            ((51.0, -75.0), (147, 822)), ((45.0, -85.0), (112, 860)), ((28.0, -96.0), (62, 893)), ((0.0, -100.5), (0, 909))]

# a linha entre os lábios depois do ajuste (px da referência: x a partir do meio, z a partir dos olhos), medida na malha
BOCA_X = (0, 30.5, 45.8, 57.3, 64.9, 72.5, 80.2, 88)
BOCA_Z = (-234.7, -229.0, -225.2, -222.3, -221.4, -219.8, -219.5, -219.5)


def _sm(t):
    t = np.clip(t, 0.0, 1.0)
    return t * t * (3 - 2 * t)


class Fit:
    """Deformação suave (função de base radial, com parte afim) definida pelos pontos."""

    def __init__(self, h, eye: Vector, opts: dict):
        self.meio, self.olho_y, self.s = opts["meio"], opts["olho_y"], opts["escala"]     # px, px, m por px
        self.eye_z = eye.z
        W = np.array([h.matrix_world @ v.co for v in h.data.vertices])
        N = np.array([v.normal for v in h.data.vertices])
        frente = (N[:, 1] < 0.35) & (W[:, 1] < eye.y + 0.05)
        src, dst = [], []

        def add(p, q):
            src.append(p)
            dst.append(q)
            if abs(p[0]) > 1e-5:
                src.append(p * (-1, 1, 1))
                dst.append(q * (-1, 1, 1))
        alvo = lambda r: (r[0] * self.s, self.eye_z + (self.olho_y - r[1]) * self.s)
        fundo = opts.get("fundo", {})
        for nome, (m, r) in PONTOS.items():
            x, z = m[0] / 1000, self.eye_z + m[1] / 1000
            d = (W[:, 0] - x) ** 2 + (W[:, 2] - z) ** 2
            perto = np.where(frente & (d < 0.004 ** 2))[0]
            y = W[perto, 1].min() if len(perto) else W[np.where(frente, d, 9).argmin(), 1]
            ax, az = alvo(r)
            add(np.array([x, y, z]), np.array([ax, y + fundo.get(nome, 0.0) / 1000, az]))
        for m, r in CONTORNO:
            x, z = m[0] / 1000, self.eye_z + m[1] / 1000
            d = (W[:, 0] - x) ** 2 + (W[:, 2] - z) ** 2 + np.where(W[:, 1] < 0.03, 0, 9)
            y = W[d.argmin(), 1]
            ax, az = alvo(r)
            add(np.array([x, y, z]), np.array([ax, y, az]))
        k = opts.get("cranio", 0.94)                      # o crânio e as orelhas acompanham o rosto mais fino
        for x, y, z in ((0.0, 0.09, 0.03), (0.072, 0.03, 0.05), (0.05, 0.02, 0.105), (0.0, 0.0, 0.125), (0.0, -0.09, 0.085),
                        (0.078, 0.0, -0.02), (0.05, 0.07, -0.02)):
            p = np.array([x, eye.y + 0.1 + y, self.eye_z + z])
            add(p, np.array([x * k, p[1], p[2]]))
        for x, y in ((0.0, -0.045), (0.05, 0.0), (0.0, 0.055)):     # o pescoço fica parado
            p = np.array([x, eye.y + 0.12 + y, self.eye_z - 0.155])
            add(p, p.copy())
        self.src, D = np.array(src), np.array(dst) - np.array(src)
        n = len(src)
        K = np.linalg.norm(self.src[:, None] - self.src[None], axis=2) + np.eye(n) * 2e-4
        Q = np.hstack([np.ones((n, 1)), self.src])
        A = np.block([[K, Q], [Q.T, np.zeros((4, 4))]])
        self.w = np.linalg.solve(A, np.vstack([D, np.zeros((4, 3))]))

    def __call__(self, P: np.ndarray) -> np.ndarray:
        P = np.asarray(P, float)
        K = np.linalg.norm(P[:, None] - self.src[None], axis=2)
        d = K @ self.w[:-4] + np.hstack([np.ones((len(P), 1)), P]) @ self.w[-4:]
        return P + d * _sm((P[:, 2] - (self.eye_z - 0.165)) / 0.045)[:, None]


def _eyes(obj):
    mw = obj.matrix_world
    P = np.array([mw @ v.co for v in obj.data.vertices])
    return P, P[:, 0] > 0


def _esfera(p):
    """Centro e raio da esfera do olho (a malha é só a calota da frente: a caixa não serve)."""
    x = np.linalg.lstsq(np.hstack([2 * p, np.ones((len(p), 1))]), (p ** 2).sum(1), rcond=None)[0]
    return x[:3], float(np.sqrt(x[3] + (x[:3] ** 2).sum()))


def fit(h, parts: dict, opts: dict | None) -> None:
    """Leva cabeça, cílios e sobrancelhas às proporções da referência; os olhos andam inteiros (seguem esferas)."""
    if not opts:
        return
    P, esq = _eyes(parts["eyes"])
    cE = (P[esq].max(0) + P[esq].min(0)) / 2
    eye = Vector(cE)
    f = Fit(h, eye, opts)
    inv = h.matrix_world.inverted()
    W = np.array([h.matrix_world @ v.co for v in h.data.vertices])
    novo = f(W)
    # olhos: o centro vai para o da referência; o tamanho cresce um pouco com a abertura
    esc = opts.get("olho", 1.0)
    x_novo = opts["iris_x"] * f.s
    for lado, m in ((1, esq), (-1, ~esq)):
        c, raio0 = _esfera(P[m])
        raio = raio0 * esc
        q = np.array([lado * x_novo, c[1] + raio - raio0 + opts.get("olho_fundo", 0.0) / 1000, f.eye_z])
        # a pálpebra acompanha a curva do olho: cada ponto fica à mesma distância da esfera que tinha antes (as camadas de
        # dentro e de fora não se cruzam); longe do olho, o efeito some
        r3 = np.linalg.norm(W - c, axis=1)
        r0 = np.linalg.norm((W - c)[:, [0, 2]], axis=1)
        prox = np.where((r3 < raio0 * 1.7) & (W[:, 1] < c[1]))[0]
        alvo = raio + np.maximum(r3[prox] - raio0, 0.0002)
        rx = np.linalg.norm((novo[prox] - q)[:, [0, 2]], axis=1)
        y = q[1] - np.sqrt(np.maximum(alvo ** 2 - np.minimum(rx, 0.95 * alvo) ** 2, 0))
        peso = 1 - _sm((r3[prox] / raio0 - 1.12) / 0.5)
        novo[prox, 1] += (y - novo[prox, 1]) * peso
        P[m] = q + (P[m] - c) * esc
    o = parts["eyes"]
    io = o.matrix_world.inverted()
    for v, p in zip(o.data.vertices, P):
        v.co = io @ Vector(p)
    for v, p in zip(h.data.vertices, novo):
        v.co = inv @ Vector(p)
    h.data.update()
    for nome in ("eyebrows", "eyelashes"):
        o = parts.get(nome)
        if o is None:
            continue
        io = o.matrix_world.inverted()
        Q = f(np.array([o.matrix_world @ v.co for v in o.data.vertices]))
        for v, p in zip(o.data.vertices, Q):
            v.co = io @ Vector(p)
        o.data.update()
    _ref_attrs(h, f)
    _expressao(h, parts, f, opts)


def _expressao(h, parts: dict, f: Fit, opts: dict) -> None:
    """Olhar e boca relaxados, depois de a pele já estar presa à malha (a pintura acompanha). ``palpebra``: quanto a de cima
    desce (0 a 1); ``canto_boca``: quanto os cantos descem (mm); ``labios``: quanto o sulco entre os lábios fica raso."""
    P, esq = _eyes(parts["eyes"])
    objs = [h] + ([parts["eyelashes"]] if parts.get("eyelashes") else [])
    for o in objs:
        mw = o.matrix_world
        W = np.array([mw @ v.co for v in o.data.vertices])
        for m in (esq, ~esq):
            c, raio = _esfera(P[m])
            dx, dz = W[:, 0] - c[0], W[:, 2] - c[2]
            r3 = np.linalg.norm(W - c, axis=1)
            abre = 0.0115                                      # meia altura do olho aberto, com folga
            desce = np.where(dz > 0, _sm(dz / (0.35 * abre)) * (1 - _sm((dz - abre * 0.6) / 0.010)), 0.0)
            w = desce * (1 - _sm((np.abs(dx) - 0.007) / 0.009)) * (W[:, 1] < c[1])
            dz2 = dz - w * opts.get("palpebra", 0.0) * abre
            # gira em volta do olho: mantém a distância até o centro da esfera
            y2 = r3 ** 2 - dx ** 2 - dz2 ** 2
            muda = (w > 0) & (y2 > 0) & (r3 < raio * 2.2)
            W[muda, 1] = c[1] - np.sqrt(y2[muda])
            W[muda, 2] = c[2] + dz2[muda]
        if o is h:
            cx, cz = 88 * f.s, f.eye_z + (f.olho_y - 762) * f.s
            zl = f.eye_z + np.interp(np.abs(W[:, 0]) / f.s, BOCA_X, BOCA_Z) * f.s             # a linha da boca
            perto = (np.abs(W[:, 0]) < cx * 1.25) & (np.abs(W[:, 2] - zl) < 0.007) & (W[:, 1] < f.src[:, 1].min() + 0.035)
            for i in np.where(perto)[0]:
                viz = perto & (np.abs(W[:, 0] - W[i, 0]) < 0.003)
                frente = W[viz, 1].min()
                d = W[i, 1] - frente
                raso = opts.get("labios", 0.0) * np.exp(-((W[i, 2] - zl[i]) / 0.0035) ** 2) * (1 - _sm((d - 0.008) / 0.010))
                perto_y = frente + d * (1 - raso)
                W[i] = (W[i, 0], perto_y, W[i, 2]) if d < 0.018 else W[i]
            # os lábios se encostam com uma sobra (meio milímetro de fresta mostrava o vazio de dentro da boca)
            N = np.array([mw.to_3x3() @ v.normal for v in o.data.vertices])
            junto = perto * (1 - _sm((np.abs(W[:, 2] - zl) - 0.0012) / 0.0020)) * (1 - _sm((np.abs(W[:, 0]) - cx * 0.98) / 0.002))
            W[:, 2] -= junto * np.clip(-N[:, 2] / 0.4, -1, 1) * 0.0007
            g = np.exp(-(((np.abs(W[:, 0]) - cx) / 0.008) ** 2 + ((W[:, 2] - cz) / 0.007) ** 2)) * (W[:, 1] < f.src[:, 1].min() + 0.04)
            W[:, 2] -= g * opts.get("canto_boca", 0.0) / 1000
        inv = mw.inverted()
        for v, p in zip(o.data.vertices, W):
            v.co = inv @ Vector(p)
        o.data.update()
    if len(objs) > 1:                       # os cílios de baixo já vêm na pele: em dobro, pesavam o olhar
        import bmesh
        o = objs[1]
        bm = bmesh.new()
        bm.from_mesh(o.data)
        zc = f.eye_z - 0.0015
        bmesh.ops.delete(bm, geom=[fc for fc in bm.faces if (o.matrix_world @ fc.calc_center_median()).z < zc], context="FACES")
        bm.to_mesh(o.data)
        bm.free()


def _ref_attrs(h, f: Fit) -> None:
    """Por vértice: onde ele cai na referência (lado direito dela, espelhado) e quanto a projeção vale ali."""
    import garments
    W = np.array([h.matrix_world @ v.co for v in h.data.vertices])
    N = np.array([(h.matrix_world.to_3x3() @ v.normal) for v in h.data.vertices])
    ax = np.abs(W[:, 0]) / f.s
    py = f.olho_y - (W[:, 2] - f.eye_z) / f.s
    # borda suave: pelo contorno do rosto em cada altura, pela testa e pelo ângulo da pele
    ys = np.array([330, 430, 545, 660, 750, 787, 822, 860, 893, 909])
    xs = np.array([105, 178, 214, 214, 188, 168, 142, 108, 62, 22])
    lim = np.interp(py, ys, xs)
    w = _sm((lim - ax) / 36.0) * _sm((py - 318) / 30.0) * _sm((903 - py) / 22.0) * np.maximum(_sm((-N[:, 1] - 0.08) / 0.35), _sm((lim * 0.62 - ax) / 25.0) * _sm((0.35 - N[:, 1]) / 0.3))
    # nos lábios a pintura vale até dentro do sulco (a pele de baixo ali é o escuro de dentro da boca)
    w = np.maximum(w, _sm((112 - ax) / 14.0) * _sm((py - 742) / 8.0) * _sm((832 - py) / 8.0) * (W[:, 1] < f.src[:, 1].min() + 0.036))
    w = np.maximum(w, _sm((40 - ax) / 14.0) * _sm((py - 718) / 8.0) * _sm((770 - py) / 8.0) * (W[:, 1] < f.src[:, 1].min() + 0.03))   # e no filtro
    w[W[:, 1] > f.src[:, 1].max()] = 0
    garments.set_attr(h, "ref_u", (f.meio + ax) / 1024.0)
    garments.set_attr(h, "ref_v", 1.0 - py / 1280.0)
    garments.set_attr(h, "ref_w", w)


def iris(img, cor=(0.40, 0.47, 0.53), tamanho: float = 0.97, pupila: float = 0.36):
    """Olho do MakeHuman com a íris no tom pedido: borda escura, pupila maior e um brilho; o branco do olho fica mais limpo."""
    w, hh = img.size
    a = np.empty(w * hh * 4, np.float32)
    img.pixels.foreach_get(a)
    a = a.reshape(hh, w, 4)[::-1].copy()
    yy, xx = np.mgrid[0:hh, 0:w]
    xx, yy = (xx + 0.5) / w, (yy + 0.5) / hh
    fora = a[..., :3].copy()
    claro = np.array([0.86, 0.83, 0.81])
    fora = fora * 0.35 + claro * (0.45 + 0.55 * fora.mean(-1, keepdims=True) / 0.72) * 0.65
    sai = fora
    for cx, cy in ((0.7045, 0.2960), (0.2935, 0.7025)):
        dx, dy = xx - cx, yy - cy
        r = np.hypot(dx, dy) / (0.1155 * tamanho)
        sx = np.clip(((cx + dx / tamanho) * w).astype(int), 0, w - 1)
        sy = np.clip(((cy + dy / tamanho) * hh).astype(int), 0, hh - 1)
        fio = a[sy, sx, :3].mean(-1)
        fio = np.clip((fio - 0.25) / 0.5, 0, 1)
        c = np.array(cor) * (0.62 + 0.75 * fio)[..., None]
        c = c * (1 - 0.72 * _sm((r - 0.72) / 0.26))[..., None]                  # borda escura
        c = c * (1 - 0.35 * _sm((-dy / (0.1155 * tamanho) - 0.1) / 0.8))[..., None]  # sombra da pálpebra
        c = c * _sm((r - pupila + 0.04) / 0.08)[..., None] + 0.012
        b = 1 - _sm((np.hypot(dx / (0.1155 * tamanho) - 0.26, dy / (0.1155 * tamanho) + 0.36) - 0.07) / 0.09)
        c = c * (1 - b[..., None]) + 0.92 * b[..., None]
        m = (1 - _sm((r - 0.96) / 0.09))[..., None]
        sai = sai * (1 - m) + c * m
    a[..., :3] = np.clip(sai, 0, 1)
    a[..., 3] = 1
    import garments
    return garments._image("olhos_" + img.name, a)


def reference(opts: dict):
    return bpy.data.images.load(str(ROSTOS / opts["imagem"]), check_existing=True)


def tone(h, skin_img, ref_img, opts: dict) -> tuple[tuple, tuple]:
    """Ganho por canal (linear) que leva a pele do corpo ao tom do rosto, e a cor média dela, medidos na faixa onde os dois se encontram."""
    def px(img):
        w, hh = img.size
        a = np.empty(w * hh * 4, np.float32)
        img.pixels.foreach_get(a)
        return a.reshape(hh, w, 4)[..., :3]
    lin = lambda c: np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4)
    n = len(h.data.vertices)
    ru, rv, rw = (np.empty(n, np.float32) for _ in range(3))
    for nome, a in (("ref_u", ru), ("ref_v", rv), ("ref_w", rw)):
        h.data.attributes[nome].data.foreach_get("value", a)
    uv = np.zeros((n, 2))
    lay = h.data.uv_layers.active.data
    for lp, d in zip(h.data.loops, lay):
        uv[lp.vertex_index] = d.uv
    # só a lateral lisa do rosto (sem boca, olhos e narinas)
    px_x = ru * ref_img.size[0] - opts["meio"]
    m = (rw > 0.05) & (rw < 0.9) & (px_x > 105) & (rv > 1 - 800 / 1280) & (rv < 1 - 600 / 1280)
    S, R = px(skin_img), px(ref_img)
    pega = lambda A, u, v: A[np.clip((v * A.shape[0]).astype(int), 0, A.shape[0] - 1), np.clip((u * A.shape[1]).astype(int), 0, A.shape[1] - 1)]
    pele = np.median(lin(pega(S, uv[m, 0], uv[m, 1])), 0)
    g = np.median(lin(pega(R, ru[m], rv[m])), 0) / np.maximum(pele, 1e-4)
    return tuple(map(float, g)), tuple(map(float, pele))
