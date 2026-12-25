"""Ajuste do avatar ao esqueleto vanilla.

1. Eixos e unidades: glTF (metros, +Y em cima, VRM 1.0 olhando para +Z) →
   Skyrim (unidades do jogo, +Z em cima, olhando para +Y, esquerda em -X).
2. Escala global pela altura do pescoço.
3. Deformação por osso humanoide, misturada com os pesos do próprio avatar
   (LBS): membros giram para a direção do osso do Skyrim (T-pose do VRM →
   pose de referência do Skyrim, braços para baixo) e esticam ao longo do
   osso para as juntas caírem nas juntas do jogo; o tronco só é ajustado na
   vertical; a clavícula só translada.

Os ossos do jogo nunca mudam: só o avatar é deformado.
"""

from __future__ import annotations

import math
from dataclasses import dataclass, field

from . import rig
from . import vmath as V
from .gltf import Avatar
from .skeleton import Skeleton


@dataclass
class FitReport:
    scale: float = 0.0
    forward: str = ""
    bones: dict[str, dict] = field(default_factory=dict)
    warnings: list[str] = field(default_factory=list)
    excluded_triangles: int = 0


@dataclass
class FittedPrimitive:
    index: int
    positions: list[V.Vec]
    normals: list[V.Vec]
    humanoid_weights: list[list[tuple[str, float]]]   # por vértice: (osso humanoide, peso)
    triangles: list[tuple[int, int, int]] = field(default_factory=list)   # sem os excluídos


@dataclass
class BoneMap:
    """Leva um ponto do avatar para o esqueleto do Skyrim, para um osso.

    p → q + R·(d + (s−1)·clamp(d·u, 0, L)·u), com d = p − a. O esticamento ``s``
    ao longo do eixo ``u`` só vale dentro do comprimento ``L`` do osso; antes e
    depois do segmento é só translação (e rotação). Sem isso, pontos longe do
    osso (cabo pendurado, cabelo longo) eram empurrados para longe junto.
    """
    a: V.Vec
    q: V.Vec
    R: V.Mat = V.I3
    u: V.Vec = (0.0, 0.0, 1.0)
    s: float = 1.0
    L: float = 0.0
    T: V.Mat | None = None      # espessura em volta do osso (ver ``slim`` em fit)

    def apply(self, p: V.Vec) -> V.Vec:
        d = V.sub(p, self.a)
        if self.T is not None:
            d = V.mvec(self.T, d)
        if self.s != 1.0 and self.L > 0:
            t = max(0.0, min(self.L, V.dot(d, self.u)))
            d = V.add(d, V.scale(self.u, (self.s - 1.0) * t))
        return V.add(self.q, V.mvec(self.R, d))

    @property
    def M(self) -> V.Mat:
        """Parte linear dentro do segmento (para as normais)."""
        u, s = self.u, self.s
        S = tuple((1.0 if r == c else 0.0) + (s - 1.0) * u[r] * u[c] for r in range(3) for c in range(3))
        return V.mmul(self.R, S if self.T is None else V.mmul(S, self.T))


def _axes(avatar: Avatar) -> tuple[V.Mat, str]:
    """Matriz glTF→Skyrim. Detecta a frente pelos dedos do pé (ou pela versão VRM)."""
    h = avatar.humanoid
    fwd = None
    for s in ("left", "right"):
        if f"{s}Toes" in h and f"{s}Foot" in h:
            dz = avatar.node_world[h[f"{s}Toes"]].t[2] - avatar.node_world[h[f"{s}Foot"]].t[2]
            if abs(dz) > 1e-4:
                fwd = 1 if dz > 0 else -1
                break
    if fwd is None:
        fwd = -1 if avatar.vrm_version == "0" else 1
    if fwd > 0:   # olhando para +Z: esquerda do modelo em +X
        return (-1.0, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0, 1.0, 0.0), "+Z"
    return (1.0, 0.0, 0.0, 0.0, 0.0, -1.0, 0.0, 1.0, 0.0), "-Z"


def humanoid_of_nodes(avatar: Avatar) -> list[str]:
    """Para cada nó, o osso humanoide que ele acompanha.

    Sobe na hierarquia até um osso humanoide conhecido. Nós com restrição VRM
    (VRMC_node_constraint) seguem a restrição, não a hierarquia: ``rotation``
    copia a fonte; ``aim`` aponta para a fonte, então gira como o osso
    humanoide pai dela (ex.: mira no antebraço = braço); ``roll`` só torce em
    torno do próprio eixo e fica com o pai.
    """
    # Só ossos que o rig conhece; os outros (ex.: olhos) sobem até um conhecido.
    by_node = {n: h for h, n in avatar.humanoid.items() if h in rig.HUMANOID_PARENT}
    memo: dict[int, str] = {}

    def resolve(i: int | None, depth: int = 0) -> str:
        if i is None or depth > 64:
            return "hips"
        if i in memo:
            return memo[i]
        if i in by_node:
            h = by_node[i]
        elif i in avatar.constraints:
            kind, src = avatar.constraints[i]
            if kind == "rotation":
                h = resolve(src, depth + 1)
            elif kind == "aim":
                h = rig.HUMANOID_PARENT.get(resolve(src, depth + 1)) or resolve(avatar.node_parent[i], depth + 1)
            else:
                h = resolve(avatar.node_parent[i], depth + 1)
        else:
            h = resolve(avatar.node_parent[i], depth + 1)
        memo[i] = h
        return h

    return [resolve(i) for i in range(len(avatar.nodes_name))]


def _unfold(src, conv, g: float, ground: float, P: list[V.Vec], N: list[V.Vec], tris, passes: int = 6) -> dict[int, tuple]:
    """Desfaz as dobras que o ajuste cria (no próprio lugar).

    Devolve {vértice: (posição sem ajuste, quanto andou)}, para as camadas vizinhas andarem junto.

    O ombro anda alguns centímetros até a junta do jogo e o tronco não: onde os pesos trocam de um para o
    outro em poucos milímetros (ombro de casaco), a superfície dobra sobre si mesma e aparece o avesso.
    Em volta das faces viradas, o *deslocamento* (não a posição) é nivelado com o dos vizinhos: a transição
    fica mais larga e o relevo da peça se mantém.
    """
    key: dict[tuple, int] = {}
    ids = []
    for p in src:       # vértices repetidos nas costuras de UV andam juntos
        ids.append(key.setdefault((round(p[0], 5), round(p[1], 5), round(p[2], 5)), len(key)))
    n = len(key)
    A: list = [None] * n
    D: list = [None] * n
    for i, k in enumerate(ids):
        if A[k] is None:
            c = conv(src[i])
            A[k] = (c[0] * g, c[1] * g, (c[2] - ground) * g)
            D[k] = V.sub(P[i], A[k])
    T = [(ids[a], ids[b], ids[c]) for a, b, c in tris]
    T = [t for t in T if len(set(t)) == 3]
    nb: list[set[int]] = [set() for _ in range(n)]
    for t in T:
        for x in range(3):
            nb[t[x]].update((t[x - 1], t[x - 2]))

    def normal(t, X):
        return V.cross(V.sub(X[t[1]], X[t[0]]), V.sub(X[t[2]], X[t[0]]))

    def folded():
        Q = [V.add(a, d) for a, d in zip(A, D)]
        out = []
        for t in T:
            a, q = normal(t, A), normal(t, Q)
            if V.dot(a, q) < 0.2 * V.length(a) * V.length(q):
                out.append(t)
        return out

    bad = folded()
    D0 = list(D)
    touched: set[int] = set()
    for k in range(passes):
        if not bad:
            break
        zone = {v for t in bad for v in t}
        for _ in range(3 + k):
            zone |= {w for v in zone for w in nb[v]}
        touched |= zone
        for _ in range(12):
            new = {v: V.scale(tuple(sum(D[w][c] for w in nb[v]) for c in range(3)), 1.0 / len(nb[v])) for v in zone if nb[v]}
            for v, d in new.items():
                D[v] = d
        bad = folded()
    if not touched:
        return {}
    acc = {v: (0.0, 0.0, 0.0) for v in touched}
    Q = [V.add(a, d) for a, d in zip(A, D)]
    for t in T:
        if any(v in acc for v in t):
            m = normal(t, Q)
            for v in t:
                if v in acc:
                    acc[v] = V.add(acc[v], m)
    for i, k in enumerate(ids):
        if k in touched:
            P[i] = Q[k]
            if V.length(acc[k]) > 1e-9 and V.dot(N[i], acc[k]) < 0.5 * V.length(acc[k]):
                N[i] = V.normalize(acc[k])
    return {i: (A[k], V.sub(D[k], D0[k])) for i, k in enumerate(ids) if k in touched}


def _follow(prims, moved: list[dict], reach: float = 2.5) -> None:
    """Camadas por cima e por baixo (ombreira, gola, camisa) acompanham o que ``_unfold`` mexeu.

    ``prims``: (posições sem ajuste, posições ajustadas). O vértice que não foi mexido leva o deslocamento do ponto
    mexido mais próximo, diminuindo até ``reach`` unidades; sem isso, uma camada atravessava a outra."""
    grid: dict[tuple, list] = {}
    for m in moved:
        for a, d in m.values():
            if V.length(d) > 0.02:
                grid.setdefault(tuple(int(math.floor(x / reach)) for x in a), []).append((a, d))
    if not grid:
        return
    for (A, P), m in zip(prims, moved):
        for i, a in enumerate(A):
            if i in m:
                continue
            g0 = [int(math.floor(x / reach)) for x in a]
            best, bd = None, reach
            for ix in (-1, 0, 1):
                for iy in (-1, 0, 1):
                    for iz in (-1, 0, 1):
                        for q, d in grid.get((g0[0] + ix, g0[1] + iy, g0[2] + iz), ()):
                            r = V.length(V.sub(q, a))
                            if r < bd:
                                best, bd = d, r
            if best is not None:
                t = min(1.0, (reach - bd) / (0.6 * reach))
                P[i] = V.add(P[i], V.scale(best, t))


def fit(avatar: Avatar, sk: Skeleton, exclude_meshes: set[str] | None = None,
        exclude_bones: set[str] | None = None, torso_uniform: bool = False,
        head_scale: float = 1.0, slim: float = 1.0, shoulders: float = 1.0) -> tuple[list[FittedPrimitive], FitReport]:
    """``exclude_bones``: nomes de nó; tira os triângulos com algum vértice cujo
    nó de maior peso esteja na subárvore de um deles (ex.: um acessório que
    pendia de uma peça já excluída).

    ``torso_uniform``: o tronco inteiro (quadril → pescoço) recebe UMA escala
    vertical, e o pescoço e a cabeça mantêm o comprimento do modelo. Por trechos
    (padrão), cada vértebra cai na junta do jogo; quando as juntas do modelo
    estão em alturas bem diferentes, o tronco é esticado num trecho e
    achatado em outro (busto e peito achatados, pescoço curto). Uniforme, as
    juntas do jogo ficam a poucos centímetros das do modelo (curvatura um
    pouco deslocada) e a forma se mantém.

    ``head_scale``: aumenta ou diminui a cabeça inteira (rosto, olhos, cabelo) em
    torno da base do crânio; o pescoço acompanha pela mistura dos pesos.

    ``shoulders``: largura dos ombros (1 = a do esqueleto do jogo, que é largo).
    ``slim``: espessura do corpo em volta dos ossos (1 = a do modelo). O esqueleto do jogo não muda, então as juntas
    ficam onde estão; afinam o quadril, os ombros, os braços e as pernas, e bem menos o busto. Cabeça, mãos e pés não."""
    rep = FitReport()
    A, rep.forward = _axes(avatar)
    if V.det(A) < 0:
        raise AssertionError("conversão de eixos não pode espelhar")
    H = avatar.humanoid
    node_h = humanoid_of_nodes(avatar)

    def conv(p: V.Vec) -> V.Vec:
        return V.mvec(A, p)

    # Escala: altura do pescoço acima do chão.
    ground = min((conv(p)[2] for pr in avatar.primitives for p in pr.positions), default=0.0)
    neck_h = "neck" if "neck" in H else "head"
    a_neck = conv(avatar.node_world[H[neck_h]].t)
    q_neck = sk.pos(rig.HUMANOID_TO_SKYRIM[neck_h])
    g = q_neck[2] / max(a_neck[2] - ground, 1e-6)
    rep.scale = g

    def a_pos(h: str) -> V.Vec:
        p = conv(avatar.node_world[H[h]].t)
        return (p[0] * g, p[1] * g, (p[2] - ground) * g)

    def q_pos(h: str) -> V.Vec:
        q = sk.pos(rig.HUMANOID_TO_SKYRIM[h])
        # ``shoulders``: só a malha chega para dentro; o osso continua no lugar e, do cotovelo para baixo, nada muda
        return (q[0] * shoulders, q[1], q[2]) if h.endswith("UpperArm") else q

    present = [h for h in H if h in rig.HUMANOID_TO_SKYRIM and sk.has(rig.HUMANOID_TO_SKYRIM[h])]
    xf: dict[str, BoneMap] = {}
    rot: dict[str, V.Mat] = {}

    # Tronco: x/y pelo quadril, z por trechos.
    hips_off = V.sub(q_pos("hips"), a_pos("hips"))
    torso = [h for h in rig.TORSO if h in present]
    if torso_uniform and "hips" in torso and "neck" in torso:
        a0, a1 = a_pos("hips")[2], a_pos("neck")[2]
        q0, q1 = q_pos("hips")[2], q_pos("neck")[2]
        su = (q1 - q0) / max(a1 - a0, 1e-6)
        for h in torso:
            a = a_pos(h)
            if a[2] <= a1:
                qz = q0 + su * (a[2] - a0)
                s, L = su, 0.0
                nxt = torso[torso.index(h) + 1] if torso.index(h) + 1 < len(torso) else None
                if nxt and a_pos(nxt)[2] <= a1 + 1e-6:
                    L = a_pos(nxt)[2] - a[2]
                elif nxt:
                    L = a1 - a[2]
            else:   # pescoço para cima: só translada (comprimento do modelo)
                qz = q1 + (a[2] - a1)
                s, L = 1.0, 0.0
            xf[h] = BoneMap(a, (a[0] + hips_off[0], a[1] + hips_off[1], qz), V.I3, (0.0, 0.0, 1.0), s, max(L, 0.0))
            rot[h] = V.I3
            rep.bones[h] = {"tipo": "tronco uniforme", "esticar_z": round(s, 3)}
        torso = []
    for k, h in enumerate(torso):
        a, q = a_pos(h), q_pos(h)
        if k + 1 < len(torso):
            c = torso[k + 1]
            s = (q_pos(c)[2] - q[2]) / max(a_pos(c)[2] - a[2], 1e-6)
            s = max(0.5, min(2.0, s))
        else:
            s = 1.0
        L = (a_pos(torso[k + 1])[2] - a[2]) if k + 1 < len(torso) else 0.0
        xf[h] = BoneMap(a, (a[0] + hips_off[0], a[1] + hips_off[1], q[2]), V.I3, (0.0, 0.0, 1.0), s, max(L, 0.0))
        rot[h] = V.I3
        rep.bones[h] = {"tipo": "tronco", "esticar_z": round(s, 3)}

    if head_scale != 1.0 and "head" in xf:
        m = xf["head"]
        xf["head"] = BoneMap(m.a, m.q, tuple(head_scale * x for x in m.R), m.u, m.s, m.L)
        rep.bones["head"]["escala"] = head_scale

    def parent_rot(h: str) -> V.Mat:
        p = rig.HUMANOID_PARENT.get(h)
        while p is not None and p not in rot:
            p = rig.HUMANOID_PARENT.get(p)
        return rot.get(p, V.I3) if p else V.I3

    # Membros, de cima para baixo (a ordem do HUMANOID_PARENT é topológica).
    for h in rig.HUMANOID_PARENT:
        if h not in present or h in xf:
            continue
        a, q = a_pos(h), q_pos(h)
        if h.endswith("Shoulder"):
            side = h[: -len("Shoulder")]
            ua = side + "UpperArm"
            off = V.sub(q_pos(ua), a_pos(ua)) if ua in present else V.sub(q, a)
            xf[h] = BoneMap(a, V.add(a, off))
            rot[h] = V.I3
            rep.bones[h] = {"tipo": "translada"}
            continue
        child = next((c for c in rig.HUMANOID_CHILD.get(h, []) if c in present), None)
        if child is None:
            R = parent_rot(h)
            xf[h] = BoneMap(a, q, R)
            info = {"tipo": "ponta"}
        else:
            da = V.sub(a_pos(child), a)
            dq = V.sub(q_pos(child), q)
            R = V.rotation_between(da, dq)
            s = V.length(dq) / max(V.length(da), 1e-6)
            s = max(0.5, min(2.0, s))
            xf[h] = BoneMap(a, q, R, V.normalize(da), s, V.length(da))
            ang = math.degrees(math.acos(max(-1.0, min(1.0, V.dot(V.normalize(da), V.normalize(dq))))))
            info = {"tipo": "gira", "angulo": round(ang, 1), "esticar": round(s, 3)}
        rot[h] = R
        rep.bones[h] = info

    if slim != 1.0:
        def fator(h: str) -> tuple[float, float] | None:
            """(largura, profundidade) no tronco; (k, k) nos membros."""
            if h == "hips":
                return slim, 0.25 + 0.75 * slim
            if h == "spine":                    # a cintura afina menos que o quadril e o peito
                return 1 - 0.3 * (1 - slim), 1 - 0.35 * (1 - slim)
            if h in ("chest", "upperChest"):
                return (1 + slim) / 2, 1 - 0.35 * (1 - slim)
            if h.endswith("UpperArm"):          # o ombro do esqueleto do jogo é largo: o braço compensa
                return slim - 0.04, slim - 0.04
            if h.endswith("UpperLeg"):
                return slim, slim
            if h.endswith(("LowerLeg", "LowerArm")):
                return 0.35 + 0.65 * slim, 0.35 + 0.65 * slim
            return None
        for h, m in xf.items():
            f = fator(h)
            if f is None:
                continue
            if h.endswith(("Leg", "Arm")):
                m.T = tuple((f[0] if r == c else 0.0) + (1 - f[0]) * m.u[r] * m.u[c] for r in range(3) for c in range(3))
            else:
                m.T = (f[0], 0.0, 0.0, 0.0, f[1], 0.0, 0.0, 0.0, 1.0)
            rep.bones[h]["espessura"] = [round(x, 3) for x in f]

    for h in H:
        if h not in xf:
            rep.warnings.append(f"osso humanoide {h} sem par no esqueleto do Skyrim; segue o pai")

    def xf_of(h: str) -> BoneMap:
        while h not in xf:
            p = rig.HUMANOID_PARENT.get(h)
            if p is None:
                return xf["hips"]
            h = p
        return xf[h]

    excl_roots = {i for i, nm in enumerate(avatar.nodes_name) if nm in (exclude_bones or set())}
    missing = (exclude_bones or set()) - {avatar.nodes_name[i] for i in excl_roots}
    for m in sorted(missing):
        rep.warnings.append(f"--exclude-bone {m}: nó não existe")
    excluded_node: list[bool] = []
    for i in range(len(avatar.nodes_name)):
        j: int | None = i
        hit = False
        while j is not None:
            if j in excl_roots:
                hit = True
                break
            j = avatar.node_parent[j]
        excluded_node.append(hit)
    rep.excluded_triangles = 0

    out: list[FittedPrimitive] = []
    moved: list[dict] = []
    layers: list[tuple] = []
    exclude_meshes = exclude_meshes or set()
    for idx, pr in enumerate(avatar.primitives):
        if pr.mesh_name in exclude_meshes:
            continue
        P, N, W = [], [], []
        for p, n, ws in zip(pr.positions, pr.normals, pr.weights):
            cp = conv(p)
            cp = (cp[0] * g, cp[1] * g, (cp[2] - ground) * g)
            cn = conv(n)
            agg: dict[str, float] = {}
            for node, w in ws:
                hh = node_h[node]
                agg[hh] = agg.get(hh, 0.0) + w
            pos = (0.0, 0.0, 0.0)
            Mb = (0.0,) * 9
            for hh, w in agg.items():
                X = xf_of(hh)
                pos = V.add(pos, V.scale(X.apply(cp), w))
                Mb = tuple(x + w * y for x, y in zip(Mb, X.M))
            try:
                nn = V.normalize(V.mvec(V.transpose(V.inv3(Mb)), cn))
            except ZeroDivisionError:
                nn = cn
            P.append(pos)
            N.append(nn)
            W.append(sorted(agg.items(), key=lambda kv: -kv[1]))
        nome = avatar.materials[pr.material].name.lower() if pr.material is not None else ""
        if "hair" not in nome:
            moved.append(_unfold(pr.positions, conv, g, ground, P, N, pr.triangles))
            A0 = [conv(p) for p in pr.positions]
            layers.append(([(c[0] * g, c[1] * g, (c[2] - ground) * g) for c in A0], P))
        drop = [bool(ws) and excluded_node[max(ws, key=lambda x: x[1])[0]] for ws in pr.weights]
        tris = [t for t in pr.triangles if not (drop[t[0]] or drop[t[1]] or drop[t[2]])]
        rep.excluded_triangles += len(pr.triangles) - len(tris)
        out.append(FittedPrimitive(idx, P, N, W, tris))
    _follow(layers, moved)
    return out, rep
