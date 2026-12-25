"""Prévia em PNG de um .nif gerado (conferência visual sem o jogo).

Relê o .nif com o leitor próprio, faz o skinning na CPU com os pesos e os
vínculos gravados (posições e normais) e rasteriza com z-buffer, normal e UV
interpoladas por pixel (sombreamento suave, textura difusa amostrada por
pixel). Três painéis:
  1. frente em repouso (com as juntas do esqueleto vanilla, opcional);
  2. lado em repouso;
  3. frente numa pose de teste (braços erguidos, pulso esquerdo dobrado,
     joelho dobrado, cabeça virada), que só sai certa se os pesos e os vínculos estiverem certos.
As normais desenhadas são as gravadas no .nif: se o arquivo tivesse normais
facetadas, a prévia mostraria. Não substitui a verificação no jogo.
"""

from __future__ import annotations

import math
import struct
from pathlib import Path

from . import nif, textures
from . import vmath as V
from .skeleton import Skeleton

TEST_POSE = {   # osso → (eixo no espaço de mundo, graus)
    "NPC L UpperArm [LUar]": ((0.0, 1.0, 0.0), 70.0),
    "NPC R UpperArm [RUar]": ((0.0, 1.0, 0.0), -35.0),
    "NPC R Forearm [RLar]": ((1.0, 0.0, 0.0), 60.0),
    "NPC L Calf [LClf]": ((1.0, 0.0, 0.0), -60.0),
    "NPC R Thigh [RThg]": ((1.0, 0.0, 0.0), 40.0),
    "NPC Head [Head]": ((0.0, 0.0, 1.0), 35.0),
    "NPC L Hand [LHnd]": ((0.0, 1.0, 0.0), 35.0),        # pulso esquerdo dobrado
    "NPC L ForearmTwist2 [LLt2]": ((0.0, 0.0, 1.0), 0.0),
}


ARMS_OPEN = {   # braços na horizontal (abertos)
    "NPC L UpperArm [LUar]": ((0.0, 1.0, 0.0), 58.0),
    "NPC R UpperArm [RUar]": ((0.0, 1.0, 0.0), -58.0),
}
ARMS_UP = {     # braços erguidos acima da cabeça
    "NPC L UpperArm [LUar]": ((0.0, 1.0, 0.0), 135.0),
    "NPC R UpperArm [RUar]": ((0.0, 1.0, 0.0), -135.0),
    "NPC L Forearm [LLar]": ((0.0, 1.0, 0.0), 15.0),
    "NPC R Forearm [RLar]": ((0.0, 1.0, 0.0), -15.0),
}


# Poses do jogo, reproduzidas à mão (as animações .hkx da instalação não são lidas):
# eixo X positivo leva a coxa para a frente e o tronco para trás; Y positivo abre a
# perna esquerda (-X) para fora.
_X, _Y = (1.0, 0.0, 0.0), (0.0, 1.0, 0.0)
GAME_POSES = {
    "espera (combate)": {   # como no print: coxas abertas e à frente, joelhos dobrados
        "NPC L Thigh [LThg]": [(_Y, 18.0), (_X, 32.0)], "NPC R Thigh [RThg]": [(_Y, -18.0), (_X, 18.0)],
        "NPC L Calf [LClf]": (_X, -42.0), "NPC R Calf [RClf]": (_X, -32.0), "NPC Spine [Spn0]": (_X, -8.0),
    },
    "andar": {
        "NPC L Thigh [LThg]": (_X, 25.0), "NPC R Thigh [RThg]": (_X, -15.0),
        "NPC L Calf [LClf]": (_X, -12.0), "NPC R Calf [RClf]": (_X, -30.0),
    },
    "passada larga": {
        "NPC L Thigh [LThg]": (_X, 45.0), "NPC R Thigh [RThg]": (_X, -30.0),
        "NPC L Calf [LClf]": (_X, -20.0), "NPC R Calf [RClf]": (_X, -35.0),
    },
    "correr": {
        "NPC L Thigh [LThg]": (_X, 65.0), "NPC R Thigh [RThg]": (_X, -30.0),
        "NPC L Calf [LClf]": (_X, -90.0), "NPC R Calf [RClf]": (_X, -50.0), "NPC Spine [Spn0]": (_X, -12.0),
    },
    "sentar": {
        "NPC L Thigh [LThg]": [(_Y, 10.0), (_X, 85.0)], "NPC R Thigh [RThg]": [(_Y, -10.0), (_X, 85.0)],
        "NPC L Calf [LClf]": (_X, -85.0), "NPC R Calf [RClf]": (_X, -85.0),
    },
}


def _smooth(t: float) -> float:
    t = min(1.0, max(0.0, t))
    return t * t * (3 - 2 * t)


def motion_timeline(dt: float = 1.0 / 60.0):
    """Movimento para a prévia da física: ~2,4 s andando, ~1,6 s correndo, parada com virada rápida de
    120° em 0,35 s e um tempo parado. Devolve, por quadro, (tempo, pose, giro em graus, deslocamento
    à frente em unidades). Passadas desenhadas à mão (não lidas dos .hkx do jogo)."""
    out = []
    phase = 0.0
    pos = 0.0
    T = 5.2
    for k in range(int(T / dt)):
        t = k * dt
        run = _smooth((t - 2.2) / 0.4) * (1 - _smooth((t - 4.0) / 0.25))
        walk = _smooth(t / 0.3) * (1 - _smooth((t - 4.0) / 0.25))
        speed = walk * (110.0 + 220.0 * run)                 # andar ~110 u/s, correr ~330 u/s
        period = 1.0 - 0.3 * run
        amp, bend, lean = walk * (25.0 + 25.0 * run), walk * (22.0 + 50.0 * run), -10.0 * run
        phase += 2 * math.pi * dt / period
        pos += speed * dt
        yaw = 120.0 * _smooth((t - 4.0) / 0.35)
        sn, cs = math.sin(phase), math.cos(phase)
        pose = {"NPC L Thigh [LThg]": (_X, amp * sn), "NPC R Thigh [RThg]": (_X, -amp * sn),
                "NPC L Calf [LClf]": (_X, -6.0 - bend * max(0.0, cs)),
                "NPC R Calf [RClf]": (_X, -6.0 - bend * max(0.0, -cs))}
        if lean:
            pose["NPC Spine [Spn0]"] = (_X, lean)
        out.append((t, pose, yaw, pos))
    return out


def _place(world: dict[str, V.Xf], pivot: V.Vec, yaw: float, fwd: float) -> dict[str, V.Xf]:
    """Gira o corpo inteiro ``yaw`` graus em volta do eixo vertical pela pelve e o leva ``fwd`` à frente
    (na direção já girada)."""
    R = V.axis_angle((0.0, 0.0, 1.0), math.radians(yaw))
    head = V.mvec(R, (0.0, 1.0, 0.0))
    t = V.add(V.sub(pivot, V.mvec(R, pivot)), V.scale(head, fwd))
    G = V.Xf(R, t, 1.0)
    return {b: G * X for b, X in world.items()}


def posed_world(sk: Skeleton, pose: dict) -> dict[str, V.Xf]:
    """Aplica rotações (em torno da junta, eixo de mundo) e propaga aos filhos."""
    out: dict[str, V.Xf] = {}
    for name in sk.order:
        par = sk.parent.get(name)
        W = sk.world[name]
        if par is not None and par in out:
            local = sk.world[par].inverse() * W
            W = out[par] * local
        if name in pose:
            rots = pose[name] if isinstance(pose[name], list) else [pose[name]]
            for axis, deg in rots:      # em ordem, eixos de mundo
                R = V.axis_angle(axis, math.radians(deg))
                W = V.Xf(V.mmul(R, W.R), W.t, W.s)
        out[name] = W
    return out


def _load_dds(path: Path, cache: dict):
    if path not in cache:
        if not path.is_file():
            cache[path] = None
        else:
            # B8G8R8A8 sem compressão (o que o mb-avatar grava), com a cadeia de mips
            d = path.read_bytes()
            if textures.read_dds_info(d)["formato"] != "bgra8":     # BC1/BC3/BC7: o Pillow decodifica
                d = textures.convert(d, 4096)
            h, w = struct.unpack_from("<II", d, 12)
            mips = max(1, struct.unpack_from("<I", d, 28)[0])
            levels, off = [], 128
            for _ in range(mips):
                n = w * h * 4
                if off + n > len(d):
                    break
                levels.append((w, h, d[off:off + n]))
                off += n
                w, h = max(1, w // 2), max(1, h // 2)
            cache[path] = levels
    return cache[path]


def _pick_mip(levels, P2, uvs, tris):
    """Mip com ~1 texel por pixel na tela (evita moiré em mechas finas)."""
    if not levels or not tris:
        return levels[0] if levels else None
    tw, th = levels[0][0], levels[0][1]
    scr = tex = 0.0
    for a, b, c in tris[:: max(1, len(tris) // 2000)]:
        (x0, y0), (x1, y1), (x2, y2) = P2[a], P2[b], P2[c]
        scr += abs((x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0))
        (u0, v0), (u1, v1), (u2, v2) = uvs[a], uvs[b], uvs[c]
        tex += abs((u1 - u0) * (v2 - v0) - (u2 - u0) * (v1 - v0)) * tw * th
    if scr <= 0:
        return levels[0]
    lvl = int(max(0.0, math.log2(max(1.0, tex / scr)) / 2))
    return levels[min(lvl, len(levels) - 1)]


def render(nif_path: Path, sk: Skeleton, out: Path | None = None, data_root: Path | None = None,
           panel_w: int = 800, panel_h: int = 1100, joints: bool = False, full: bool = False,
           torso: bool = False, game: bool = False, motion: bool = False, feet: bool = False,
           back_close: bool = False, mouth_close: bool = False) -> Path:
    """Frente, lado e pose de teste; com ``full``, mais uma linha: braços abertos,
    braços erguidos e close do rosto/cabelo (frente e três-quartos). Com ``torso``:
    só closes do tronco (frente, três-quartos e perfil), com textura e em cinza."""
    from PIL import Image, ImageDraw  # type: ignore
    n = nif.NifFile.parse(nif_path.read_bytes())
    if data_root is None:
        data_root = nif_path.parents[4]   # .../<raiz>/meshes/modbridge/avatar/<nome>/<nome>.nif
    cache: dict = {}
    posed = posed_world(sk, TEST_POSE)

    shapes = []
    nmaps: dict = {}          # id(vértices) → (mips do _n.dds, tangentes, bitangentes); só com back_close
    hidden: set = set()       # formas que nascem escondidas (desenhos de boca)
    lights: dict = {}         # painel → luz própria (back_close: luz lateral rasante)
    for _i, sh in n.of_type(nif.BSTriShape):
        inst = n.blocks[sh.skin]
        data = n.blocks[inst.data]
        part = n.blocks[inst.partition]
        names = [n.blocks[b].name for b in inst.bones]
        binds = [V.Xf(bd.transform.rotation, bd.transform.translation, bd.transform.scale) for bd in data.bones]
        shp = n.blocks[sh.shader]
        ts = n.blocks[shp.texture_set]
        tex = _load_dds(data_root / ts.textures[0].replace("\\", "/"), cache)
        alpha = None
        if sh.alpha >= 0:
            ap = n.blocks[sh.alpha]
            alpha = ap.threshold if ap.flags & 0x200 else 8
        tris = [t for p in part.partitions for t in p.triangles]
        shapes.append((names, binds, part.vertices, tris, tex, alpha, sh.name))
        if sh.flags & 1:
            hidden.add(sh.name)
        if back_close and len(ts.textures) > 1 and ts.textures[1]:
            # mapa normal + base tangente por vértice (repouso): "tangent" = dP/dv, "bitangent" = dP/du
            nmaps[id(part.vertices)] = (_load_dds(data_root / ts.textures[1].replace("\\", "/"), cache),
                                        [nif.unpack_normal(v.tangent) for v in part.vertices],
                                        [V.normalize((v.bitangent_x, (v.bitangent_y - 127.5) / 127.5,
                                                      (v.bitangent_z - 127.5) / 127.5)) for v in part.vertices])

    def skin(world: dict[str, V.Xf], lips: dict | None = None, show: str = ""):
        """``lips``: forma → {posição do osso: transformação local na cabeça}; ``show``: o desenho de boca à mostra."""
        res = []
        for names, binds, verts, tris, tex, alpha, _nm in shapes:
            if _nm in hidden and _nm != show:
                continue
            extra = (lips or {}).get(_nm, {})
            mats = [(world[nm] * extra[k] if k in extra else world[nm]) * b for k, (nm, b) in enumerate(zip(names, binds))]
            P, N = [], []
            for v in verts:
                p = (0.0, 0.0, 0.0)
                q = (0.0, 0.0, 0.0)
                nv = nif.unpack_normal(v.normal)
                for bi, w in zip(v.bones, v.weights):
                    if w > 0:
                        m = mats[bi]
                        p = V.add(p, V.scale(m.apply(v.pos), w))
                        q = V.add(q, V.scale(m.apply_dir(nv), w))
                P.append(p)
                N.append(V.normalize(q))
            res.append((P, N, verts, tris, tex, alpha))
        return res

    rest = skin(sk.world)
    pose = skin(posed)
    panels = [("frente (repouso)", rest, "front", None), ("lado (repouso)", rest, "side", None),
              ("pose de teste", pose, "front", None)]
    if game:
        import json
        from . import cloth
        ph = nif_path.with_suffix(".physics.json")
        doc = json.loads(ph.read_text(encoding="utf-8")) if ph.is_file() else None
        zr = (8.0, 100.0)
        panels = []
        for nm, pz in GAME_POSES.items():     # frente, lado e costas (com a física, se houver) + 3/4 sem física
            w = posed_world(sk, pz)
            g = skin(cloth.simulate(doc, sk.world, w)) if doc else skin(w)
            tag = "com física" if doc else "sem física"
            panels += [(f"{nm}, frente, {tag}", g, "front", zr), (f"{nm}, lado, {tag}", g, "side", zr),
                       (f"{nm}, costas, {tag}", g, "back", zr)]
            panels.append((f"{nm}, três-quartos, sem física", skin(w) if doc else g, "three", zr))
    elif motion:
        import json
        from . import cloth
        ph = nif_path.with_suffix(".physics.json")
        if not ph.is_file():
            raise SystemExit(f"sem {ph.name}: o avatar não tem peça com física")
        doc = json.loads(ph.read_text(encoding="utf-8"))
        pivot = sk.world[cloth.PELVIS].t
        tl = motion_timeline()
        sim_in = [_place(posed_world(sk, pz), pivot, yaw, fwd) for _t, pz, yaw, fwd in tl]
        sim_out, stats = cloth.simulate_motion(doc, sk.world, sim_in)
        print("física:", json.dumps(stats, ensure_ascii=False), flush=True)
        picks = (1.5, 1.75, 2.0, 2.25, 3.2, 3.38, 3.55, 4.1, 4.2, 4.3, 4.5, 5.0)
        zr = (8.0, 100.0)
        panels = []
        for tp in picks:
            k = min(range(len(tl)), key=lambda i: abs(tl[i][0] - tp))
            _t, pz, yaw, fwd = tl[k]
            # para mostrar: tira o deslocamento (o corpo fica no lugar), mantém o giro
            I = {"x": V.Xf((1.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 1.0), (0.0, 0.0, 0.0), 1.0)}
            D = _place(I, pivot, yaw, 0.0)["x"] * _place(I, pivot, yaw, fwd)["x"].inverse()
            w = {b: D * X for b, X in sim_out[k].items()}
            ref = {b: D * X for b, X in sim_in[k].items()}
            disp = max(V.length(V.sub(w[b].t, ref[b].t)) for ch in cloth.CHAINS.values() for b in ch[1:] if b in w)
            what = "andando" if tp < 2.4 else ("correndo" if tp < 4.0 else "virada rápida e parada")
            panels.append((f"{what}, t={tp:.2f}s, física: barra {disp:.1f} u do repouso", skin(w), "three", zr))
    elif back_close:      # costas de perto com o mapa normal e luz lateral (emendas de normal/UV aparecem)
        hz = sk.world["NPC Head [Head]"].t[2]
        zr = (hz - 45.0, hz + 2.0)
        panels = [("costas, luz da esquerda (mapa normal)", rest, "back", zr),
                  ("costas, luz da direita (mapa normal)", rest, "back", zr),
                  ("costas, luz de cima (mapa normal)", rest, "back", zr),
                  ("três-quartos de trás, luz lateral (mapa normal)", rest, "backthree", zr),
                  ("costas, luz da esquerda, sem mapa normal", list(rest), "back", zr),
                  ("costas, cinza, luz da esquerda", [(P, N, verts, tris, None, a) for P, N, verts, tris, _t, a in rest], "back", zr)]
        L, R, U = V.normalize((0.9, -0.2, 0.35)), V.normalize((-0.9, -0.2, 0.35)), V.normalize((0.1, -0.35, 0.95))
        lights = {0: L, 1: R, 2: U, 3: L, 4: L, 5: L}
    elif mouth_close:     # a boca em cada formato, como o plugin a move; e os desenhos do plano B
        import json
        from . import mouth
        doc = json.loads(nif_path.with_suffix(".mouth.json").read_text(encoding="utf-8"))
        zm = (sk.world[mouth.HEAD].apply(tuple(doc["ossos"][0]["pivo"])))[2] - 2.0
        zr = (zm - 4.5, zm + 5.5)
        panels = [("fechada", rest, "front", zr)]
        for s, w in (("neutro", 1.0), ("A", 1.0), ("E", 1.0), ("I", 1.0), ("O", 1.0), ("U", 1.0), ("A", 0.4)):
            lips = {f["nome"]: {i: mouth.local(doc, {s: w}, b) for b, i in enumerate(f["ossos"])} for f in doc["formas"]}
            g = skin(sk.world, lips)
            panels.append((f"{s} {w:.0%}", g, "front", zr))
            if s in "AO" and w == 1.0:
                panels += [(f"{s}, três-quartos", g, "three", zr), (f"{s}, lado", g, "side", zr)]
        panels += [(f"desenho {v}", skin(sk.world, None, f"boca_{v}"), "front", zr) for v in mouth.VOWELS]
    elif feet:            # closes dos pés/calçado (frente, três-quartos, perfil; textura e cinza)
        zr = (-3.0, 30.0)
        grey = [(P, N, verts, tris, None, alpha) for P, N, verts, tris, _t, alpha in rest]
        panels = [("pés frente", rest, "front", zr), ("pés três-quartos", rest, "three", zr),
                  ("pés perfil", rest, "side", zr),
                  ("pés frente (cinza)", grey, "front", zr), ("pés três-quartos (cinza)", grey, "three", zr),
                  ("pés perfil (cinza)", grey, "side", zr)]
    elif torso:
        hz = sk.world["NPC Head [Head]"].t[2]
        zr = (hz - 52.0, hz + 6.0)
        grey = [(P, N, verts, tris, None, alpha) for P, N, verts, tris, _t, alpha in rest]
        panels = [("tronco frente", rest, "front", zr), ("tronco três-quartos", rest, "three", zr),
                  ("tronco perfil", rest, "side", zr),
                  ("tronco frente (cinza)", grey, "front", zr), ("tronco três-quartos (cinza)", grey, "three", zr),
                  ("tronco perfil (cinza)", grey, "side", zr)]
    elif full:
        hz = sk.world["NPC Head [Head]"].t[2]
        panels += [("braços abertos", skin(posed_world(sk, ARMS_OPEN)), "front", None),
                   ("braços erguidos", skin(posed_world(sk, ARMS_UP)), "front", (-4.0, 165.0)),
                   ("rosto e cabelo", rest, "front", (hz - 16.0, hz + 16.0)),
                   ("rosto (três-quartos)", rest, "three", (hz - 16.0, hz + 16.0)),
                   ("costas", rest, "back", None)]
    W, H = panel_w, panel_h
    if mouth_close:
        W = H = 420
    cols = 3 if not (full or game or motion or mouth_close) else 4
    rows = (len(panels) + cols - 1) // cols
    img = Image.new("RGB", (W * cols, (H + 28) * rows), (34, 38, 46))
    light0 = V.normalize((0.35, 0.75, 0.55))
    fill = V.normalize((-0.6, 0.3, 0.2))

    for k, (title, geo, view, zr) in enumerate(panels):
        use_nm = back_close and k < 4
        rot = None
        if view == "backthree":
            rot, view = math.radians(180 - 35), "front"
        elif view == "back" and back_close:
            rot, view = math.pi, "front"
        tb: dict = {}
        if rot is not None:     # gira em Z (com as tangentes, para o mapa normal)
            ca, sa = math.cos(rot), math.sin(rot)
            R2 = lambda q, ca=ca, sa=sa: (q[0] * ca - q[1] * sa, q[0] * sa + q[1] * ca, q[2])
            geo = [([R2(p) for p in P], [R2(q) for q in N], verts, *rest_) for P, N, verts, *rest_ in geo]
            if use_nm:
                for _P, _N, verts, *_r in geo:
                    if id(verts) in nmaps:
                        lv, Tg, Bg = nmaps[id(verts)]
                        tb[id(verts)] = (lv, [R2(q) for q in Tg], [R2(q) for q in Bg])
        light = lights.get(k, light0)
        # Enquadramento: altura -4..140 unidades (corpo) ou a faixa pedida (close)
        zmin, zmax = zr if zr else (-4.0, 140.0)
        sc = (H - 20) / (zmax - zmin)
        if view == "three":     # gira 35° em Z para a vista de três-quartos
            ca, sa = math.cos(math.radians(35)), math.sin(math.radians(35))
            geo = [([(p[0] * ca - p[1] * sa, p[0] * sa + p[1] * ca, p[2]) for p in P],
                    [(q[0] * ca - q[1] * sa, q[0] * sa + q[1] * ca, q[2]) for q in N], *rest_)
                   for P, N, *rest_ in geo]
            view = "front"
        if view == "back":      # gira 180° em Z
            geo = [([(-p[0], -p[1], p[2]) for p in P], [(-q[0], -q[1], q[2]) for q in N], *rest_)
                   for P, N, *rest_ in geo]
            view = "front"
        zbuf = [-1e30] * (W * H)
        col = bytearray(bytes((34, 38, 46)) * (W * H))
        # Horizontal: frente → -X, lado → +Y; enquadra tudo na largura do painel.
        hx = (lambda p: -p[0]) if view == "front" else (lambda p: p[1])
        xs = [hx(p) for P, *_ in geo for p in P if zmin <= p[2] <= zmax]
        xmin, xmax = min(xs), max(xs)
        s_k = min(sc, (W - 30) / max(xmax - xmin, 1e-6))
        cx = (xmin + xmax) / 2 if (xmax - xmin) * sc > W - 30 else 0.0
        if view == "front":   # câmera em +Y olhando para -Y; direita da tela = -X
            def proj(p, s_k=s_k, cx=cx): return (W / 2 + (-p[0] - cx) * s_k, H - 10 - (p[2] - zmin) * s_k, p[1])
            vdir = (0.0, 1.0, 0.0)
        else:                 # câmera em +X; direita da tela = +Y (frente do avatar)
            def proj(p, s_k=s_k, cx=cx): return (W / 2 + (p[1] - cx) * s_k, H - 10 - (p[2] - zmin) * s_k, p[0])
            vdir = (1.0, 0.0, 0.0)
        for P, N, verts, tris, levels, alpha in geo:
            S = [proj(p) for p in P]
            tex = _pick_mip(levels, [(q[0], q[1]) for q in S], [v.uv for v in verts], tris)
            nm = tb.get(id(verts))
            ntex = _pick_mip(nm[0], [(q[0], q[1]) for q in S], [v.uv for v in verts], tris) if nm else None
            Tg, Bg = (nm[1], nm[2]) if nm else (None, None)
            for a, b, c in tris:
                x0, y0, z0 = S[a]
                x1, y1, z1 = S[b]
                x2, y2, z2 = S[c]
                area = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0)
                if abs(area) < 1e-9:
                    continue
                minx = max(0, int(min(x0, x1, x2)))
                maxx = min(W - 1, int(max(x0, x1, x2)) + 1)
                miny = max(0, int(min(y0, y1, y2)))
                maxy = min(H - 1, int(max(y0, y1, y2)) + 1)
                if minx > maxx or miny > maxy:
                    continue
                inv = 1.0 / area
                na, nb, nc = N[a], N[b], N[c]
                # face de trás (material de dois lados): decidida pela face (geometria), não pela normal
                # interpolada por pixel; perto da silhueta a interpolada troca de sinal e acendia o verso
                # em manchas (pretas/brilhantes) no tecido visto de lado
                pa, pb, pc = P[a], P[b], P[c]
                e1 = (pb[0] - pa[0], pb[1] - pa[1], pb[2] - pa[2])
                e2 = (pc[0] - pa[0], pc[1] - pa[1], pc[2] - pa[2])
                fn = (e1[1] * e2[2] - e1[2] * e2[1], e1[2] * e2[0] - e1[0] * e2[2], e1[0] * e2[1] - e1[1] * e2[0])
                sn = sum(fn[i] * (na[i] + nb[i] + nc[i]) for i in range(3))
                back = (fn[0] * vdir[0] + fn[1] * vdir[1] + fn[2] * vdir[2]) * (1 if sn >= 0 else -1) < 0
                ua, ub, uc = verts[a].uv, verts[b].uv, verts[c].uv
                for py in range(miny, maxy + 1):
                    fy = py + 0.5
                    row = py * W
                    for px in range(minx, maxx + 1):
                        fx = px + 0.5
                        w0 = ((x1 - fx) * (y2 - fy) - (x2 - fx) * (y1 - fy)) * inv
                        w1 = ((x2 - fx) * (y0 - fy) - (x0 - fx) * (y2 - fy)) * inv
                        w2 = 1.0 - w0 - w1
                        if w0 < 0 or w1 < 0 or w2 < 0:
                            continue
                        z = w0 * z0 + w1 * z1 + w2 * z2
                        idx = row + px
                        if z <= zbuf[idx]:
                            continue
                        if tex is not None:
                            tw, th, tpx = tex
                            u = w0 * ua[0] + w1 * ub[0] + w2 * uc[0]
                            v = w0 * ua[1] + w1 * ub[1] + w2 * uc[1]
                            o = ((int((v % 1.0) * th) % th) * tw + int((u % 1.0) * tw) % tw) * 4
                            if alpha is not None and tpx[o + 3] < alpha:
                                continue
                            r, g, bl = tpx[o + 2], tpx[o + 1], tpx[o]
                        else:
                            r, g, bl = 200, 200, 200
                        nx = w0 * na[0] + w1 * nb[0] + w2 * nc[0]
                        ny = w0 * na[1] + w1 * nb[1] + w2 * nc[1]
                        nz = w0 * na[2] + w1 * nb[2] + w2 * nc[2]
                        ln = math.sqrt(nx * nx + ny * ny + nz * nz) or 1.0
                        nx, ny, nz = nx / ln, ny / ln, nz / ln
                        if ntex is not None and tex is not None:
                            nw, nh, npx = ntex
                            on = ((int((v % 1.0) * nh) % nh) * nw + int((u % 1.0) * nw) % nw) * 4
                            tx, ty, tz = npx[on + 2] / 127.5 - 1.0, npx[on + 1] / 127.5 - 1.0, npx[on] / 127.5 - 1.0
                            ta, tb_, tc = Tg[a], Tg[b], Tg[c]
                            ba, bb, bc = Bg[a], Bg[b], Bg[c]
                            nn = (nx, ny, nz)
                            q = [(w0 * ba[i] + w1 * bb[i] + w2 * bc[i]) * tx + (w0 * ta[i] + w1 * tb_[i] + w2 * tc[i]) * ty
                                 + nn[i] * tz for i in range(3)]
                            ln = math.sqrt(q[0] * q[0] + q[1] * q[1] + q[2] * q[2]) or 1.0
                            nx, ny, nz = q[0] / ln, q[1] / ln, q[2] / ln
                        if back:
                            nx, ny, nz = -nx, -ny, -nz
                        d1 = nx * light[0] + ny * light[1] + nz * light[2]
                        d2 = nx * fill[0] + ny * fill[1] + nz * fill[2]
                        sh = 0.28 + 0.62 * (d1 if d1 > 0 else 0.0) + 0.18 * (d2 if d2 > 0 else 0.0)
                        zbuf[idx] = z
                        o3 = idx * 3
                        col[o3] = min(255, int(r * sh))
                        col[o3 + 1] = min(255, int(g * sh))
                        col[o3 + 2] = min(255, int(bl * sh))
        panel = Image.frombytes("RGB", (W, H), bytes(col))
        if joints and k == 0:
            dr = ImageDraw.Draw(panel)
            for name in sk.order:
                if name.startswith("NPC ") and "[" in name:
                    x, y, _ = proj(sk.world[name].t)
                    dr.ellipse((x - 2, y - 2, x + 2, y + 2), fill=(230, 40, 40))
        ox, oy = (k % cols) * W, (k // cols) * (H + 28)
        img.paste(panel, (ox, oy))
        ImageDraw.Draw(img).text((ox + 10, oy + H + 8), title, fill=(230, 230, 230))
    out = out or nif_path.with_suffix(".preview.png")
    img.save(out)
    return out


# ---------------------------------------------------------------------------
# Medidas do corpo (conferência de proporções, sem o jogo)
# ---------------------------------------------------------------------------
def _hull_perimeter(pts) -> float:
    pts = sorted(set(pts))
    if len(pts) < 3:
        return 0.0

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
    h = lo[:-1] + up[:-1]
    return sum(math.dist(h[i], h[(i + 1) % len(h)]) for i in range(len(h)))


def measure(nif_path: Path, sk: Skeleton, only: str | None = None) -> dict:
    """Medidas em repouso (unidades do jogo) a partir do .nif gerado: largura dos
    ombros, largura/profundidade do tórax, circunferências (convexas) de pescoço,
    busto, cintura e quadril. Braços e mãos ficam de fora das seções do tronco.
    ``only``: trecho do nome das formas a usar (ex.: "skin" = só o corpo)."""
    n = nif.NifFile.parse(nif_path.read_bytes())
    pts = []      # (x, y, z, osso dominante)
    for _i, sh in n.of_type(nif.BSTriShape):
        if only and only not in sh.name:
            continue
        if "hair" in sh.name or "eye" in sh.name:
            continue
        inst = n.blocks[sh.skin]
        data = n.blocks[inst.data]
        part = n.blocks[inst.partition]
        names = [n.blocks[b].name for b in inst.bones]
        mats = [sk.world[nm] * V.Xf(bd.transform.rotation, bd.transform.translation, bd.transform.scale)
                for nm, bd in zip(names, data.bones)]
        for v in part.vertices:
            p = (0.0, 0.0, 0.0)
            best, bw = "", -1.0
            for bi, w in zip(v.bones, v.weights):
                if w > 0:
                    p = V.add(p, V.scale(mats[bi].apply(v.pos), w))
                    if w > bw:
                        best, bw = names[bi], w
            pts.append((p[0], p[1], p[2], best))
    W = sk.world
    Z = {"neck": W["NPC Neck [Neck]"].t[2], "sh": (W["NPC L UpperArm [LUar]"].t[2] + W["NPC R UpperArm [RUar]"].t[2]) / 2,
         "chest": W["NPC Spine2 [Spn2]"].t[2], "pel": W["NPC Pelvis [Pelv]"].t[2], "sp1": W["NPC Spine1 [Spn1]"].t[2]}
    return measure_points(pts, Z)


def measure_glb(glb: Path, sk: Skeleton, exclude: tuple = ("hair", "eye")) -> dict:
    """As mesmas medidas no glTF ANTES do ajuste ao esqueleto (só eixos e escala pela
    altura do pescoço, como o fit), com as juntas do próprio modelo."""
    from . import fit as F, gltf, rig
    av = gltf.load(glb)
    A, _ = F._axes(av)
    H = av.humanoid
    node_h = F.humanoid_of_nodes(av)
    conv = lambda p: V.mvec(A, p)
    ground = min(conv(p)[2] for pr in av.primitives for p in pr.positions)
    neck_h = "neck" if "neck" in H else "head"
    g = sk.pos(rig.HUMANOID_TO_SKYRIM[neck_h])[2] / (conv(av.node_world[H[neck_h]].t)[2] - ground)
    zj = lambda h: (conv(av.node_world[H[h]].t)[2] - ground) * g
    pts = []
    for pr in av.primitives:
        mname = av.materials[pr.material].name if pr.material is not None else ""
        if any(k in mname.lower() for k in exclude):
            continue
        for p, ws in zip(pr.positions, pr.weights):
            c = conv(p)
            best = node_h[max(ws, key=lambda x: x[1])[0]] if ws else ""
            pts.append((c[0] * g, c[1] * g, (c[2] - ground) * g, best))
    Z = {"neck": zj("neck"), "sh": (zj("leftUpperArm") + zj("rightUpperArm")) / 2, "chest": zj("upperChest"),
         "pel": zj("hips"), "sp1": zj("chest")}
    return measure_points(pts, Z)


def measure_points(pts, Z) -> dict:
    """``pts``: (x, y, z, osso dominante) em unidades do jogo, +Y frente; ``Z``: alturas das juntas
    (neck, sh = ombros, chest = Spine2/upperChest, pel = pelve, sp1 = Spine1/chest)."""
    z_neck = Z["neck"] + 1.5
    z_sh = Z["sh"]
    z_chest = Z["chest"]
    arm = ("arm", "hand", "finger", "thumb", "index", "middle", "ring", "pinky", "little")
    pts = [(x, y, z, b.lower()) for x, y, z, b in pts]

    def sl(z, band=0.8, excl=arm, keep=None):
        out = [(x, y) for x, y, zz, bn in pts if abs(zz - z) < band
               and not any(k in bn for k in excl) and (keep is None or any(k in bn for k in keep))]
        return out

    def width(s):
        return (max(x for x, _ in s) - min(x for x, _ in s)) if s else 0.0

    def depth(s):
        return (max(y for _, y in s) - min(y for _, y in s)) if s else 0.0

    res = {}
    res["altura"] = max(p[2] for p in pts) - min(p[2] for p in pts)
    sh_pts = [(x, y) for x, y, zz, bn in pts if abs(zz - z_sh) < 2.0 and "hand" not in bn
              and "forearm" not in bn and "lowerarm" not in bn]
    res["largura_ombros"] = width(sh_pts)
    ch = sl(z_chest, 1.0)
    res["torax_largura"] = width(ch)
    res["torax_profundidade"] = depth(ch)
    neck = sl(z_neck, 0.6, excl=arm + ("head",))
    res["pescoco_circ"] = _hull_perimeter(neck)
    # busto: seção mais funda (frente) entre o peito e a cintura
    zs = [z_chest - 6 + 0.5 * k for k in range(18)]
    bust = max(zs, key=lambda z: depth(sl(z)))
    res["busto_circ"] = _hull_perimeter(sl(bust))
    res["busto_z"] = bust
    z_pel, z_sp1 = Z["pel"], Z["sp1"]
    zw = [z_pel + 6 + 0.5 * k for k in range(int((z_sp1 + 2 - z_pel - 6) / 0.5))]
    waist = min(zw, key=lambda z: width(sl(z)) or 1e9)
    res["cintura_circ"] = _hull_perimeter(sl(waist))
    res["cintura_z"] = waist
    hip = z_pel - 6.0    # altura fixa (as mãos e as coxas confundem a busca da seção mais larga)
    res["quadril_circ"] = _hull_perimeter(sl(hip))
    res["quadril_z"] = hip
    # forma do busto: projeção do ápice sobre o esterno e queda a 3 unidades do ápice (média de 8
    # direções). Cone: queda grande perto da ponta; redondo: topo largo, queda pequena.
    front = [(x, y, z) for x, y, z, bn in pts if abs(z - bust) < 7 and not any(k in bn for k in arm)]
    qs, prs = [], []
    for sgn in (-1, 1):
        side = [q for q in front if q[0] * sgn > 2.0]
        if not side:
            continue
        ax, ay, az = max(side, key=lambda q: q[1])
        ring = [0.0] * 8
        seen = [False] * 8
        for x, y, z in side:
            d = math.hypot(x - ax, z - az)
            if 2.5 <= d <= 3.5:
                k = int(((math.atan2(z - az, x - ax) + math.pi) / (2 * math.pi)) * 8) % 8
                if not seen[k] or y > ring[k]:
                    ring[k], seen[k] = y, True
        vals = [r for r, ok in zip(ring, seen) if ok]
        if vals:
            qs.append(ay - sum(vals) / len(vals))
        st = [y for x, y, z in front if abs(x) < 1.0 and abs(z - az) < 0.8]
        if st:
            prs.append(ay - max(st))
    res["busto_queda_3u"] = sum(qs) / len(qs) if qs else 0.0
    res["busto_projecao"] = sum(prs) / len(prs) if prs else 0.0
    return {k: round(v, 2) for k, v in res.items()}


# ---------------------------------------------------------------------------
# Interseção pele × tecido (conferência sem imagem)
# ---------------------------------------------------------------------------
def intersections(nif_path: Path, sk: Skeleton, depth: float = 0.25, with_physics: bool = True) -> dict:
    """Para cada pose (repouso + poses do jogo): % dos vértices de cada peça que ficam
    por DENTRO da pele mais próxima (mais de ``depth`` unidades abaixo da superfície,
    pela normal) = pele atravessando o tecido. A pele são as formas ``skin``."""
    import json
    from . import cloth
    n = nif.NifFile.parse(nif_path.read_bytes())
    shapes = []
    for _i, sh in n.of_type(nif.BSTriShape):
        if "hair" in sh.name or "eye" in sh.name:
            continue
        inst = n.blocks[sh.skin]
        data = n.blocks[inst.data]
        part = n.blocks[inst.partition]
        names = [n.blocks[b].name for b in inst.bones]
        binds = [V.Xf(bd.transform.rotation, bd.transform.translation, bd.transform.scale) for bd in data.bones]
        shapes.append((sh.name, names, binds, part.vertices))
    ph = nif_path.with_suffix(".physics.json")
    doc = json.loads(ph.read_text(encoding="utf-8")) if ph.is_file() else None

    def skin_all(world):
        out = {}
        for nm, names, binds, verts in shapes:
            mats = [world[b] * x for b, x in zip(names, binds)]
            P, N = [], []
            for v in verts:
                p = q = (0.0, 0.0, 0.0)
                nv = nif.unpack_normal(v.normal)
                for bi, w in zip(v.bones, v.weights):
                    if w > 0:
                        p = V.add(p, V.scale(mats[bi].apply(v.pos), w))
                        q = V.add(q, V.scale(mats[bi].apply_dir(nv), w))
                P.append(p)
                N.append(V.normalize(q))
            out[nm] = (P, N)
        return out

    poses = {"repouso": sk.world}
    for nm, pz in GAME_POSES.items():
        w = posed_world(sk, pz)
        poses[nm] = cloth.simulate(doc, sk.world, w) if (doc and with_physics) else w
    res = {}
    for pn, world in poses.items():
        geo = skin_all(world)
        SP, SN = geo.get("skin", ([], []))
        cell = 2.0
        grid: dict = {}
        for i, p in enumerate(SP):
            grid.setdefault((int(p[0] // cell), int(p[1] // cell), int(p[2] // cell)), []).append(i)
        row = {}
        for nm, (P, _N) in geo.items():
            if nm == "skin":
                continue
            bad = 0
            for p in P:
                k = (int(p[0] // cell), int(p[1] // cell), int(p[2] // cell))
                best, bd = -1, 1e9
                for dx in (-1, 0, 1):
                    for dy in (-1, 0, 1):
                        for dz in (-1, 0, 1):
                            for i in grid.get((k[0] + dx, k[1] + dy, k[2] + dz), ()):
                                q = SP[i]
                                d = (q[0] - p[0]) ** 2 + (q[1] - p[1]) ** 2 + (q[2] - p[2]) ** 2
                                if d < bd:
                                    best, bd = i, d
                if best >= 0 and V.dot(V.sub(p, SP[best]), SN[best]) < -depth:
                    bad += 1
            row[nm] = round(100.0 * bad / max(1, len(P)), 2)
        res[pn] = row
    return res
