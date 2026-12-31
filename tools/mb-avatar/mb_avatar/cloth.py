"""Saias e abas nos ossos de saia vanilla e arquivo de física do avatar.

O esqueleto vanilla (feminino e masculino) tem quatro cadeias de três ossos,
filhas da pelve: SkirtFBone01..03 (frente), SkirtBBone (costas), SkirtLBone
(lado esquerdo, -X) e SkirtRBone (+X). As roupas vanilla usam essas cadeias
pouco (5–30% na barra) e deixam a coxa carregar o tecido.

Pesos (espaço do Skyrim, unidades do jogo, depois do ajuste):
- parte justa (do cós até um pouco abaixo do quadril): os pesos da PELE mais
  próxima (pelve + coxas, iguais aos do corpo), com a divisão entre as pernas
  suavizada no meio. O tecido gira com a perna e não pode ser atravessado ali;
  a física não mexe nessa parte;
- parte solta (embaixo): cadeia 01→02→03 (o osso da altura do vértice, com
  transição suave nas juntas) + coxa;
- em volta do corpo, mistura das colunas vizinhas pelo ângulo (frente F,
  esquerda L, costas B, direita R); colunas ausentes (abas abertas na frente)
  ficam com a coluna do mesmo lado;
- coxa por baixo, crescendo para baixo, mais na frente e nos lados do que nas
  costas, dividida entre as pernas por uma transição suave no meio: sem física
  (ossos de saia parados em relação à pelve), a coxa ainda carrega boa parte
  do tecido e não o atravessa.

O arquivo ``<nome>.physics.json`` (formato v1) descreve as cadeias, a rigidez,
o amortecimento, o limite de ângulo e as cápsulas de colisão (coxas,
panturrilhas e pelve) medidas na malha, para a física do plugin. A mesma
simulação (quase estática) é usada na prévia.
"""

from __future__ import annotations

import math

from . import vmath as V
from .skeleton import Skeleton

PELVIS = "NPC Pelvis [Pelv]"
CHAINS = {c: [f"Skirt{c}Bone0{i}" for i in (1, 2, 3)] for c in "FBLR"}
CHAIN_NAMES = {"F": "saia_frente", "B": "saia_costas", "L": "saia_esq", "R": "saia_dir"}
COL_ANGLE = {"F": 0.0, "L": 90.0, "B": 180.0, "R": -90.0}   # graus; 0 = frente (+Y), 90 = esquerda (-X)
THIGH = {"L": "NPC L Thigh [LThg]", "R": "NPC R Thigh [RThg]"}
CALF = {"L": "NPC L Calf [LClf]", "R": "NPC R Calf [RClf]"}
FOOT = {"L": "NPC L Foot [Lft ]", "R": "NPC R Foot [Rft ]"}


def _smooth(t: float) -> float:
    t = min(1.0, max(0.0, t))
    return t * t * (3 - 2 * t)


def angle_of(p: V.Vec, c: V.Vec) -> float:
    """Ângulo em graus em volta do eixo vertical: 0 frente, +90 esquerda (-X), ±180 costas."""
    return math.degrees(math.atan2(-(p[0] - c[0]), p[1] - c[1]))


def _col_mix(theta: float, x: float, cols: str) -> list[tuple[str, float]]:
    """Mistura das colunas presentes pelo ângulo (interpolação suave entre as vizinhas)."""
    order = sorted(cols, key=lambda c: COL_ANGLE[c] % 360)
    a = theta % 360
    if "F" not in cols and (a < 90 or a > 270):
        # abertura na frente: cada lado fica com a coluna do seu lado até a frente
        side = "L" if x < 0 else "R"
        if side in cols:
            return [(side, 1.0)]
    best = None
    for i, c0 in enumerate(order):
        c1 = order[(i + 1) % len(order)]
        a0, a1 = COL_ANGLE[c0] % 360, COL_ANGLE[c1] % 360
        span = (a1 - a0) % 360 or 360
        d = (a - a0) % 360
        if d <= span:
            if "F" not in cols and {c0, c1} == {"L", "R"}:
                continue
            t = _smooth(d / span)
            best = [(c0, 1 - t), (c1, t)]
            break
    return best or [(order[0], 1.0)]


def _skin_tight(p: V.Vec, w0) -> dict[str, float]:
    """Pesos da pele por baixo, com a divisão esquerda/direita das coxas suavizada perto do meio
    (entre as pernas a pele muda de coxa de um vértice para o outro e o tecido rasgava)."""
    comb = {b: x for b, x in (w0 or [])}
    tl, tr = comb.get(THIGH["L"], 0.0), comb.get(THIGH["R"], 0.0)
    T = tl + tr
    if T > 1e-6:
        m = math.exp(-(p[0] / 4.0) ** 2)                 # ~4 unidades em volta do meio
        sig = 1.0 / (1.0 + math.exp(p[0] / 2.0))         # esquerda = -X
        sL = m * sig + (1 - m) * tl / T
        comb[THIGH["L"]], comb[THIGH["R"]] = T * sL, T * (1 - sL)
    return comb


def skirt_weights(P: list[V.Vec], W: list[list[tuple[str, float]]], sk: Skeleton, cols: str = "FBLR",
                  thigh_front: float = 0.72, thigh_back: float = 0.45, chain_max: float = 0.9,
                  top_band: float = 5.0, tris=None, smooth: int = 8, tight: float = 0.3,
                  tight_band: float = 0.35, mid_band: float = 0.0, thigh_side: float = 1.0) -> list[list[tuple[str, float]]]:
    """Pesos da saia/abas: parte justa com os pesos da pele; parte solta nas cadeias de saia + coxa.

    ``W``: pesos da pele mais próxima (do corpo por baixo). Até ``tight`` × (quadril→joelho) abaixo
    do quadril a peça usa esses pesos (suavizados entre as pernas); numa faixa de ``tight_band`` ×
    (quadril→joelho) passa para os pesos da parte solta. ``mid_band``: largura, a partir do meio, em que a
    coxa dá lugar à física (0 = não dá; a transição entre as coxas fica no próprio tecido). ``thigh_side``: o mesmo nos lados.
    """
    pel = sk.pos(PELVIS)
    zj = {c: [sk.pos(b)[2] for b in CHAINS[c]] for c in cols}
    hip_z = sk.pos(THIGH["L"])[2]
    knee_z = sk.pos(CALF["L"])[2]
    top = max(p[2] for p in P)
    out = []
    for p, w0 in zip(P, W):
        theta = angle_of(p, pel)
        mix = _col_mix(theta, p[0], cols)
        # cadeia: bone por altura (média das colunas misturadas)
        bones: dict[str, float] = {}
        for c, cw in mix:
            j1, j2, j3 = zj[c]
            # 01 entre j1 e j2, 02 entre j2 e j3, 03 abaixo; transição de ±3 unidades nas juntas
            t12 = _smooth((j2 + 3 - p[2]) / 6)
            t23 = _smooth((j3 + 3 - p[2]) / 6)
            for b, x in ((CHAINS[c][0], 1 - t12), (CHAINS[c][1], t12 * (1 - t23)), (CHAINS[c][2], t23)):
                if x > 1e-4:
                    bones[b] = bones.get(b, 0.0) + cw * x
        # quanto a cadeia carrega (0 no cós → chain_max embaixo)
        j1 = sum(zj[c][0] * cw for c, cw in mix)
        K = chain_max * _smooth((j1 + 2 - p[2]) / 12)
        # coxa: cresce do quadril até ~meia coxa, mais na frente/lados que nas costas
        a = abs(((theta + 180) % 360) - 180)          # 0 frente … 180 costas
        tmax = thigh_front + (thigh_back - thigh_front) * _smooth((a - 90) / 90)
        # em cima de cada coxa ela leva o tecido. Entre as pernas (|x| pequeno) quem leva é a coluna simulada, que a coxa
        # que avança empurra: misturar as duas coxas ali punha o tecido na média delas, dentro da perna. Nos lados, a
        # coxa fica com ``thigh_side`` disso e o resto é da física.
        if mid_band > 0:
            tmax *= _smooth((abs(p[0]) - 0.5) / mid_band)
        tmax *= 1 - (1 - thigh_side) * _smooth((abs(p[0]) - 9) / 6)
        T = tmax * _smooth((hip_z + 3 - p[2]) / (0.35 * (hip_z - knee_z)))
        sL = 1.0 / (1.0 + math.exp(p[0] / 2.5))       # esquerda = -X; transição de ~5 unidades no meio
        z_t = hip_z - tight * (hip_z - knee_z)
        u = _smooth((z_t - p[2]) / max(tight_band * (hip_z - knee_z), 1e-3))
        u = min(u, _smooth((top - p[2]) / top_band))
        # perto do quadril, nunca menos coxa que a pele logo por baixo. SÓ ali (1 - u): valendo na saia toda, a coxa
        # ficava com ~100% do tecido e a física dos ossos de saia não aparecia na malha (a barra andava 0,02 u)
        tb = {b: x for b, x in (w0 or []) if b in (THIGH["L"], THIGH["R"])}
        tbs = sum(tb.values()) * (1 - u)
        if tbs > T:
            T = tbs
            sL = tb.get(THIGH["L"], 0.0) / sum(tb.values())
        comb: dict[str, float] = {}
        rest = 1.0 - T
        comb[THIGH["L"]] = T * sL
        comb[THIGH["R"]] = T * (1 - sL)
        for b, x in bones.items():
            comb[b] = comb.get(b, 0.0) + rest * K * x
        comb[PELVIS] = comb.get(PELVIS, 0.0) + rest * (1 - K)
        # parte justa: pesos da pele (o cós e o quadril giram com o corpo); a parte solta só embaixo
        if u < 1.0 and w0:
            skin = _skin_tight(p, w0)
            comb = {b: x * u for b, x in comb.items()}
            for b, x in skin.items():
                comb[b] = comb.get(b, 0.0) + x * (1 - u)
        out.append(comb)
    # alisa os pesos pela malha: os pesos da pele por baixo variam de um vértice para o vizinho
    # (vizinho mais próximo do corpo vanilla) e rasgavam o tecido nas poses
    if tris and smooth:
        nb: list[set] = [set() for _ in P]
        for a, b, c in tris:
            nb[a].update((b, c))
            nb[b].update((a, c))
            nb[c].update((a, b))
        groups: dict = {}
        for i, p in enumerate(P):     # vértices repetidos na costura de UV: mesmo peso
            groups.setdefault((round(p[0], 2), round(p[1], 2), round(p[2], 2)), []).append(i)
        groups = [g for g in groups.values() if len(g) > 1]
        for g in groups:
            u = set().union(*(nb[i] for i in g))
            for i in g:
                nb[i] = u - {i}
        for _ in range(smooth):
            new = []
            for i, ws in enumerate(out):
                if not nb[i]:
                    new.append(ws)
                    continue
                acc = {b: 0.5 * x for b, x in ws.items()}
                k = 0.5 / len(nb[i])
                for j in nb[i]:
                    for b, x in out[j].items():
                        acc[b] = acc.get(b, 0.0) + k * x
                new.append(acc)
            for g in groups:
                acc: dict = {}
                for i in g:
                    for b, x in new[i].items():
                        acc[b] = acc.get(b, 0.0) + x / len(g)
                for i in g:
                    new[i] = dict(acc)
            out = new
    res = []
    for comb in out:
        top4 = sorted(((b, x) for b, x in comb.items() if x > 1e-4), key=lambda kv: -kv[1])[:4]
        s = sum(x for _, x in top4) or 1.0
        res.append([(b, x / s) for b, x in top4])
    return res


# ---------------------------------------------------------------------------
# Cápsulas e arquivo de física
# ---------------------------------------------------------------------------
def _seg_dist(p, a, b) -> float:
    ab = V.sub(b, a)
    t = max(0.0, min(1.0, V.dot(V.sub(p, a), ab) / max(V.dot(ab, ab), 1e-9)))
    return V.length(V.sub(p, V.add(a, V.scale(ab, t))))


def _pct(xs: list[float], q: float) -> float:
    if not xs:
        return 0.0
    xs = sorted(xs)
    return xs[min(len(xs) - 1, int(q * len(xs)))]


def capsules(points: list[tuple[V.Vec, str]], sk: Skeleton) -> list[dict]:
    """Cápsulas (osso, raio, extremos no espaço local do osso) medidas na malha.
    ``points``: (posição em repouso, osso dominante) da pele/roupa justa por baixo."""
    out = []

    def local(bone, p):
        return [round(x, 3) for x in sk.world[bone].inverse().apply(p)]

    for s in "LR":
        for bone, a, b in ((THIGH[s], sk.pos(THIGH[s]), sk.pos(CALF[s])), (CALF[s], sk.pos(CALF[s]), sk.pos(FOOT[s]))):
            ds = [_seg_dist(p, a, b) for p, d in points if d == bone]
            r = _pct(ds, 0.8)
            if r <= 0:
                continue
            # a cápsula da coxa começa um raio abaixo do quadril (o arredondado cobre a virilha)
            ab = V.normalize(V.sub(b, a))
            a2 = V.add(a, V.scale(ab, min(r * 0.5, 0.2 * V.length(V.sub(b, a)))))
            out.append({"osso": bone, "raio": round(r, 2), "a": local(bone, a2), "b": local(bone, b)})
    a, b = sk.pos(THIGH["L"]), sk.pos(THIGH["R"])
    ds = [_seg_dist(p, a, b) for p, d in points if d == PELVIS and abs(p[2] - a[2]) < 6]
    r = _pct(ds, 0.6)
    if r > 0:
        out.append({"osso": PELVIS, "raio": round(r, 2), "a": local(PELVIS, a), "b": local(PELVIS, b)})
    return out


CAPSULE_BONES = {PELVIS, *THIGH.values(), *CALF.values()}
WEIGHTS = {   # parâmetros de skirt_weights por tipo de peça
    # (r7) medido na malha da Lucy andando, correndo e virando: a barra se move ~3 unidades em média (r6: 0,03, a física
    # não aparecia) e a perna atravessa ~2,2% dos pontos (1,6% com o tecido colado nela)
    "saia": {"thigh_front": 0.7, "thigh_back": 0.55, "chain_max": 1.0, "mid_band": 8.0, "thigh_side": 0.5},
    "abas": {"thigh_front": 0.6, "thigh_back": 0.92, "chain_max": 1.0, "tight": 0.2, "mid_band": 2.0, "thigh_side": 0.5},
}

PRESETS = {   # (rigidez, amortecimento, gravidade, ângulo máximo, raio do tecido), por cadeia
    # Frações por passo de 1/60 s, no solver do plugin (ClothSolver.h). Testado lá (ponta andando /
    # correndo): 0,30–0,35 → 0,9–3 / 1,8–6,8 u (quase parada); 0,06 → 5–8 / 9–17 u; 0,02 → 10–15 /
    # 10–25 u e leva 3–4 s para assentar (exagera numa saia curta). Amortecimento ≥ 0,08.
    # raio: espessura do tecido; column_radius soma o quanto a malha fica para dentro do osso de cada coluna.
    "saia": (0.07, 0.12, 1.0, 30.0, 1.5),
    "abas": (0.06, 0.12, 1.0, 35.0, 3.0),
}


def column_radius(P: list[V.Vec], sk: Skeleton, cols: str, base: float) -> dict[str, float]:
    """Raio de colisão de cada coluna: ``base`` (espessura) + quanto o tecido fica para DENTRO do osso dela. O osso de
    saia vanilla das costas fica 6 unidades atrás de uma saia justa: com o raio só da espessura, a perna já estava do
    lado de fora do tecido quando encostava no osso."""
    pel = sk.pos(PELVIS)
    out = {}
    for c in cols:
        dirn = (-math.sin(math.radians(COL_ANGLE[c])), math.cos(math.radians(COL_ANGLE[c])))
        b2, b3 = sk.pos(CHAINS[c][1]), sk.pos(CHAINS[c][2])
        rad = lambda p: (p[0] - pel[0]) * dirn[0] + (p[1] - pel[1]) * dirn[1]
        near = [rad(p) for p in P if p[2] < b2[2] and abs(((angle_of(p, pel) - COL_ANGLE[c] + 180) % 360) - 180) < 15]
        gap = (rad(b2) + rad(b3)) / 2 - _pct(near, 0.5) if near else 0.0
        out[c] = round(base + min(max(gap, 0.0), 8.0), 2)
    return out


def physics_doc(name: str, sex: str, cols: str, kind: str, caps: list[dict], radius: dict[str, float] | None = None) -> dict:
    k, d, g, amax, r = PRESETS.get(kind, PRESETS["saia"])
    chains = [{"nome": CHAIN_NAMES[c], "raiz": PELVIS, "ossos": CHAINS[c], "rigidez": k, "amortecimento": d,
               "gravidade": g, "angulo_max_graus": amax, "raio": (radius or {}).get(c, r)} for c in "FBLR" if c in cols]
    ring = [c for c in ("F", "L", "B", "R") if c in cols]
    elos = []
    for i, c in enumerate(ring):
        n = ring[(i + 1) % len(ring)]
        if n == c or {c, n} == {"L", "R"}:     # sem elo atravessando a abertura da frente
            continue
        elos.append({"a": CHAIN_NAMES[c], "b": CHAIN_NAMES[n], "rigidez": 0.3})
    return {"versao": 1, "avatar": name, "esqueleto": sex, "unidades": "jogo", "cadeias": chains,
            "elos": elos, "capsulas": caps}


# ---------------------------------------------------------------------------
# Simulação (prévia): as mesmas cadeias, parâmetros e cápsulas do arquivo de física
# ---------------------------------------------------------------------------
PANEL_T = (0.25, 0.5, 0.75)
EXIT_STEPS = 8
HARD_CONE = 10.0     # graus além de angulo_max_graus que a colisão ainda pode abrir
MAX_STRETCH = 1.15   # quanto a colisão pode esticar um segmento
LATERAL = 4.0       # quanto uma coluna pode deslizar de lado, em unidades (o anel de tecido segura)
GRAVITY = 686.0     # 9,8 m/s² em unidades do jogo (1 unidade ≈ 1,43 cm)


def _collide(p: V.Vec, radius: float, caps) -> V.Vec:
    """Empurra ``p`` para fora das cápsulas (``solver::Collide`` do plugin)."""
    for a, e, r in caps:
        ab = V.sub(e, a)
        t = max(0.0, min(1.0, V.dot(V.sub(p, a), ab) / V.dot(ab, ab))) if V.dot(ab, ab) > 1e-6 else 0.0
        q = V.add(a, V.scale(ab, t))
        dd = V.sub(p, q)
        mn = r + radius
        ln = V.length(dd)
        if ln < mn:
            p = V.add(q, V.scale(dd, mn / ln) if ln > 1e-4 else (0.0, 0.0, -mn))
    return p


def _exit(p: V.Vec, u: V.Vec, radius: float, caps) -> V.Vec:
    """Tira ``p`` das cápsulas andando só na direção ``u`` (para fora do corpo): a saia passa POR CIMA da perna. Pela
    direção mais curta (``_collide``) a coluna da frente escorregava de lado e caía no vão entre as pernas."""
    for _ in range(EXIT_STEPS):
        worst, dirn = 1e-3, 1.0
        for a, e, r in caps:
            ab = V.sub(e, a)
            t = max(0.0, min(1.0, V.dot(V.sub(p, a), ab) / V.dot(ab, ab))) if V.dot(ab, ab) > 1e-6 else 0.0
            dd = V.sub(p, V.add(a, V.scale(ab, t)))
            ln = V.length(dd)
            if r + radius - ln > worst:
                worst = r + radius - ln
                dirn = V.dot(dd, u) / ln if ln > 1e-4 else 0.0
        if worst <= 1e-3:
            break
        p = V.add(p, V.scale(u, worst / max(dirn, 0.35)))
    return p


def simulate_motion(doc: dict, rest: dict[str, V.Xf], frames: list[dict[str, V.Xf]],
                    dt: float = 1.0 / 60.0) -> tuple[list[dict[str, V.Xf]], dict]:
    """Física das cadeias de saia passo a passo, na MESMA ordem do solver do plugin
    (modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/plugin/src/ClothSolver.h, passo de 1/60 s), sobre uma sequência de poses do corpo
    (mundo de cada osso por quadro, já com deslocamento e giro):

    1. por cadeia, da raiz para a ponta (a partícula 0 segue o osso): inércia (Verlet, velocidade ×
       (1 − amortecimento)) + gravidade, e a rigidez puxa a fração ``rigidez`` do caminho até o repouso;
    2. cone: a direção de cada segmento fica a até ``angulo_max_graus`` da de repouso; comprimento fixo;
    3. elos entre cadeias vizinhas e o comprimento de novo;
    4. por último a colisão com as cápsulas, em 2 passadas; o empurrão vai também para a posição
       anterior (não vira velocidade). Antes das partículas, o PANO entre as colunas ligadas
       (``PANEL_T`` pontos por vão, no arco do repouso): a coxa que avança passa bem no meio de
       duas colunas e, sem isso, saía pela saia sem encostar em nenhuma partícula.

    Devolve o mundo por quadro (ossos de saia ajustados) e estatísticas: maior deslocamento da ponta em
    relação ao repouso e maior penetração restante numa cápsula (0 = nenhuma)."""
    chains = []
    for ch in doc["cadeias"]:
        bs = ch["ossos"]
        R = [rest[b].t for b in bs]
        R.append(V.add(R[-1], V.sub(R[-1], R[-2])))            # ponta: o último osso prolongado
        chains.append({"nome": ch["nome"], "ossos": bs, "R": R,
                       "L": [0.0] + [V.length(V.sub(R[i], R[i - 1])) for i in range(1, len(R))],
                       "k": ch.get("rigidez", 0.35), "d": ch.get("amortecimento", 0.25),
                       "a": math.radians(ch.get("angulo_max_graus", 60.0)), "g": ch.get("gravidade", 1.0),
                       "r": ch.get("raio", 1.5), "p": None, "prev": None})
    idx = {c["nome"]: i for i, c in enumerate(chains)}
    links = [(idx[e["a"]], idx[e["b"]], e.get("rigidez", 0.3)) for e in doc.get("elos", [])
             if e["a"] in idx and e["b"] in idx]
    pel_r = rest[PELVIS]
    out_frames = []
    stats = {"ponta_max": 0.0, "penetracao_max": 0.0}
    for posed in frames:
        to_posed = posed[PELVIS] * pel_r.inverse()
        caps = []
        for c in doc["capsulas"]:
            X = posed[c["osso"]]
            caps.append((X.apply(tuple(c["a"])), X.apply(tuple(c["b"])), c["raio"]))
        rests = [[to_posed.apply(q) for q in c["R"]] for c in chains]
        for c, rs in zip(chains, rests):
            if c["p"] is None:                    # começa no repouso, parada
                c["p"], c["prev"] = list(rs), list(rs)
            p, prev = c["p"], c["prev"]
            grav = -GRAVITY * c["g"] * dt * dt
            p[0] = prev[0] = rs[0]
            for i in range(1, len(p)):
                v = V.scale(V.sub(p[i], prev[i]), 1.0 - c["d"])
                prev[i] = p[i]
                q = V.add(p[i], v)
                q = (q[0], q[1], q[2] + grav)
                p[i] = V.add(q, V.scale(V.sub(rs[i], q), c["k"]))
            mc, ms = math.cos(c["a"]), math.sin(c["a"])
            for i in range(1, len(p)):
                rd = V.normalize(V.sub(rs[i], rs[i - 1]))
                d = V.normalize(V.sub(p[i], p[i - 1]))
                if V.dot(d, rd) < mc:
                    axis = V.normalize(V.sub(d, V.scale(rd, V.dot(d, rd))))
                    d = V.normalize(V.add(V.scale(rd, mc), V.scale(axis, ms)))
                p[i] = V.add(p[i - 1], V.scale(d, c["L"][i]))
        nr = min(len(rs) for rs in rests)
        mid = [V.scale((sum(rs[i][0] for rs in rests), sum(rs[i][1] for rs in rests), sum(rs[i][2] for rs in rests)), 1 / len(rests))
               for i in range(nr)]
        for ia, ib, k in links:
            A, B = chains[ia]["p"], chains[ib]["p"]
            for i in range(1, min(len(A), len(B))):
                rd = V.length(V.sub(rests[ia][i], rests[ib][i]))
                d = V.sub(B[i], A[i])
                cur = V.length(d)
                if cur < 1e-4:
                    continue
                corr = V.scale(d, (cur - rd) / cur * 0.5 * k)
                A[i] = V.add(A[i], corr)
                B[i] = V.sub(B[i], corr)
        if links:
            for c in chains:
                p = c["p"]
                for i in range(1, len(p)):
                    p[i] = V.add(p[i - 1], V.scale(V.normalize(V.sub(p[i], p[i - 1])), c["L"][i]))
        for c, rs in zip(chains, rests):          # deslize lateral: limitado (sem virar velocidade)
            for i in range(1, nr):
                u = V.normalize(V.sub(rs[i], mid[i]))
                s = V.normalize(V.cross(V.normalize(V.sub(rs[i], rs[i - 1])), u))
                x = V.dot(V.sub(c["p"][i], rs[i]), s)
                fix = V.scale(s, max(-LATERAL, min(LATERAL, x)) - x)
                c["p"][i], c["prev"][i] = V.add(c["p"][i], fix), V.add(c["prev"][i], fix)
        for ia, ib, _k in links:
            A, B = chains[ia], chains[ib]
            for i in range(1, min(len(A["p"]), len(B["p"]))):
                ra, rb = rests[ia][i], rests[ib][i]
                da, db = V.sub(ra, mid[i]), V.sub(rb, mid[i])
                for t in PANEL_T:
                    chord = V.add(V.scale(da, 1 - t), V.scale(db, t))
                    rad = V.length(da) * (1 - t) + V.length(db) * t
                    ln = V.length(chord)
                    off = V.scale(chord, rad / ln - 1) if ln > 1e-3 else (0.0, 0.0, 0.0)
                    q = V.add(V.add(V.scale(A["p"][i], 1 - t), V.scale(B["p"][i], t)), off)
                    push = V.sub(_exit(q, V.normalize(chord), 0.5 * (A["r"] + B["r"]), caps), q)
                    if push == (0.0, 0.0, 0.0):
                        continue
                    n = (1 - t) * (1 - t) + t * t
                    # cada coluna sai na SUA direção para fora: levada pela diagonal, ela escorregava de lado
                    amount = V.length(push)
                    for c, w, out_dir in ((A, (1 - t) / n, V.normalize(da)), (B, t / n, V.normalize(db))):
                        mv = V.scale(out_dir, amount * w)
                        c["p"][i], c["prev"][i] = V.add(c["p"][i], mv), V.add(c["prev"][i], mv)
        for c, rs in zip(chains, rests):
            p, prev = c["p"], c["prev"]
            for i in range(1, len(p)):
                if i < nr:
                    start = p[i]
                    p[i] = _exit(p[i], V.normalize(V.sub(rs[i], mid[i])), c["r"], caps)
                    prev[i] = V.add(prev[i], V.sub(p[i], start))
                for _ in range(2):
                    start = p[i]
                    p[i] = _collide(p[i], c["r"], caps)
                    prev[i] = V.add(prev[i], V.sub(p[i], start))
        # teto rígido: nem a colisão levanta a barra além do cone (+ HARD_CONE); em cima da coxa quem cobre são os pesos dela
        for c, rs in zip(chains, rests):
            p, prev = c["p"], c["prev"]
            hard = c["a"] + math.radians(HARD_CONE)
            for i in range(1, len(p)):
                start = p[i]
                rd, d = V.normalize(V.sub(rs[i], rs[i - 1])), V.normalize(V.sub(p[i], p[i - 1]))
                if V.dot(d, rd) < math.cos(hard):
                    axis = V.normalize(V.sub(d, V.scale(rd, V.dot(d, rd))))
                    d = V.normalize(V.add(V.scale(rd, math.cos(hard)), V.scale(axis, math.sin(hard))))
                    p[i] = V.add(p[i - 1], V.scale(d, c["L"][i]))
                elif V.length(V.sub(p[i], p[i - 1])) > MAX_STRETCH * c["L"][i]:
                    p[i] = V.add(p[i - 1], V.scale(d, MAX_STRETCH * c["L"][i]))
                else:
                    continue
                prev[i] = V.add(prev[i], V.sub(p[i], start))
        out = dict(posed)
        for c, rs in zip(chains, rests):
            p = c["p"]
            at = rs[0]          # como no plugin: o osso só gira, o comprimento é o do repouso
            for i, b in enumerate(c["ossos"]):
                Rm = V.rotation_between(V.normalize(V.sub(rs[i + 1], rs[i])), V.normalize(V.sub(p[i + 1], p[i])))
                step = V.mvec(Rm, V.sub(rs[i + 1], rs[i]))
                base = to_posed * rest[b]
                out[b] = V.Xf(V.mmul(Rm, base.R), at, base.s)
                at = V.add(at, step)
            stats["ponta_max"] = max(stats["ponta_max"], V.length(V.sub(p[-1], rs[-1])))
            for q in p[1:]:
                for a, e, r in caps:
                    stats["penetracao_max"] = max(stats["penetracao_max"], r + c["r"] - _seg_dist(q, a, e))
        out_frames.append(out)
    return out_frames, {k: round(v, 2) for k, v in stats.items()}


def simulate(doc: dict, rest: dict[str, V.Xf], posed: dict[str, V.Xf], seconds: float = 2.0) -> dict[str, V.Xf]:
    """Pose parada: a mesma física até assentar (``seconds``)."""
    frames, _ = simulate_motion(doc, rest, [posed] * int(seconds * 60))
    return frames[-1]
