"""Roupas de Íris e Kael para Night City, com as luzes finas e os implantes."""
import math
import bpy, bmesh
import numpy as np
from mathutils import Vector
import garments as g
import hair as hr

def _sm(t):
    t = max(0.0, min(1.0, t)); return t * t * (3 - 2 * t)

def luz_mat(nome, cor):
    m = bpy.data.materials.get(nome)
    if m: return m
    m = bpy.data.materials.new(nome); m.use_nodes = True
    b = m.node_tree.nodes["Principled BSDF"]
    b.inputs["Base Color"].default_value = (*[c * .5 for c in cor], 1)
    b.inputs["Emission Color"].default_value = (*cor, 1); b.inputs["Emission Strength"].default_value = 1.0
    return m

def liso_mat(nome, cor, metal, aspero):
    m = bpy.data.materials.new(nome); m.use_nodes = True
    b = m.node_tree.nodes["Principled BSDF"]
    b.inputs["Base Color"].default_value = (*cor, 1); b.inputs["Metallic"].default_value = metal; b.inputs["Roughness"].default_value = aspero
    return m

def faixa(obj, nome, f, w, lift, mat, so=None):
    """Tira fina sobre uma peça pronta, onde |f(p)| < w."""
    o = obj.copy(); o.data = obj.data.copy(); o.name = nome; bpy.context.collection.objects.link(o)
    me = o.data; me.update()
    N = [v.normal.copy() for v in me.vertices]
    perto = [abs(f(v.co)) < .05 and (so is None or so(v.co) > -.05) for v in me.vertices]
    bm = bmesh.new(); bm.from_mesh(me); bm.verts.ensure_lookup_table()
    bmesh.ops.delete(bm, geom=[fc for fc in bm.faces if not any(perto[v.index] for v in fc.verts)], context="FACES"); bm.to_mesh(me); bm.free()
    g.cut(o, lambda p: w - f(p)); g.cut(o, lambda p: w + f(p))
    if so: g.cut(o, so)
    me.update()
    for v in me.vertices: v.co = v.co + v.normal * lift
    me.materials.clear(); me.materials.append(mat)
    for p in me.polygons: p.material_index = 0; p.use_smooth = True
    print("faixa", nome, len(me.polygons)); return o

def cabeca(h, rig, parts, k, cabelo=()):
    """Aumenta a cabeça inteira a partir da base do pescoço, sem mudar o rosto."""
    piv = rig.matrix_world @ rig.data.bones["neck_01"].head_local; alto = (rig.matrix_world @ rig.data.bones["head"].head_local).z
    def leva(p):
        t = _sm((p.z - piv.z + .02) / (alto - piv.z + .04)); lim = _sm((.17 - abs(p.x)) / .05)
        s = 1 + (k - 1) * t * lim
        return Vector((p.x * s, piv.y + (p.y - piv.y) * s, piv.z + (p.z - piv.z) * s))
    for o in [h] + [parts[n] for n in ("eyes", "eyebrows", "eyelashes") if n in parts] + list(cabelo):
        M, I = o.matrix_world.copy(), o.matrix_world.inverted()
        for v in o.data.vertices: v.co = I @ leva(M @ v.co)
        o.data.update()
    bpy.context.view_layer.objects.active = rig; bpy.ops.object.mode_set(mode="EDIT")
    I = rig.matrix_world.inverted(); eb = rig.data.edit_bones["head"]; a, t = leva(rig.matrix_world @ eb.head), leva(rig.matrix_world @ eb.tail)
    eb.head, eb.tail = I @ a, I @ t; rig.data.edit_bones["neck_01"].tail = eb.head
    bpy.ops.object.mode_set(mode="OBJECT")

def dobras(obj, b, amp):
    """Vincos do tecido nos cotovelos, axilas e cintura; a manga cai do ombro."""
    from mathutils import noise
    g._apply(obj, (lambda m: (setattr(m, "levels", 1), m)[1])(obj.modifiers.new("sub", "SUBSURF")))
    me = obj.data; me.update(); novo = []
    for v in me.vertices:
        p = v.co; d = 0.
        for S, E, W in ((b.shoulder_l, b.elbow_l, b.wrist_l), (b.shoulder_r, b.elbow_r, b.wrist_r)):
            for A, B_, c, larg in ((S, E, 1., .085), (E, W, 0., .10), (S, E, .22, .05)):
                ax = B_ - A; L = ax.length; ax = ax / L; t = (p - A).dot(ax); r = (p - A - ax * t).length
                if r < .11 and -.05 < t < L + .05:
                    w = math.exp(-((t - c * L) / larg) ** 2)
                    d += amp * w * (math.sin((t + .035 * noise.noise(p * 14)) * 2 * math.pi / .042 + 4 * noise.noise(p * 5)) * .5)
        w = math.exp(-((p.z - b.waist - .10) / .06) ** 2) * (abs(p.x) < .2)
        d += amp * .5 * w * math.sin((p.z + .05 * noise.noise(p * 8)) * 2 * math.pi / .05)
        novo.append(p + v.normal * max(d, -.0025))
    for v, q in zip(me.vertices, novo): v.co = q
    me.update()

def implantes(b, cor, k=1., curto=0.):
    """Linhas finas de metal na têmpora direita, com um traço de luz."""
    casca = g.shell(b, "implante_base", lambda i: b.reg[i] in ("head", "neck"), lambda i: .0002)
    P = [p for p, r in zip(b.P, b.reg) if r == "head"]; front = min(p.y for p in P); ez = b.eye_z_iris
    metal = liso_mat("implante_metal", (.42, .41, .40), .8, .45); lz = luz_mat("luz_implante", cor); out = []
    for nome, desce, w, x0, y1, m in (("implante_tempora", .021, .0009, .047, .115, metal), ("implante_tempora2", .029, .0006, .050, .105, metal), ("luz_implante", .025, .0005, .056, .100, lz)):
        out.append(faixa(casca, nome, lambda p, desce=desce: p.z - (ez - desce * k + .18 * (abs(p.x) - .045 * k)), w * (k if not curto else .8), .0004, m, lambda p, x0=x0, y1=y1: min(-p.x - (x0 + curto * .25) * k, front + (y1 - curto) * k - p.y)))
    bpy.data.objects.remove(casca, do_unlink=True); return out

def pesos_abas(o, b, z_t):
    """As abas acompanham a coxa desde o alto dela, e a perna abaixo do joelho: a calça não atravessa o casaco no passo."""
    out = []
    for v in o.data.vertices:
        p = o.matrix_world @ v.co
        t = _sm((z_t - p.z) / (.42 * (z_t - b.knee)))
        s = 1 / (1 + math.exp(-p.x / .018)); lw = t * (.97 - .12 * math.exp(-(p.x / .03) ** 2)); c = .55 * _sm((b.knee + .06 - p.z) / .16)
        out.append([("pelvis", 1 - lw), ("thigh_l", lw * s * (1 - c)), ("thigh_r", lw * (1 - s) * (1 - c)), ("calf_l", lw * s * c), ("calf_r", lw * (1 - s) * c)])
    g.set_weights(o, out); g.smooth_weights(o, 2)

def outfit_iris(b, parts, mats):
    """O traje atual, sem mudar a silhueta, com linhas de luz finas e o implante."""
    e = [parts["eyes"].matrix_world @ v.co for v in parts["eyes"].data.vertices]; b.eye_z_iris = sum(p.z for p in e) / len(e)
    # busto discreto: o molde do traje segue o corpo mais magro
    molde = g.corset_bust; g.corset_bust = lambda o, body: molde(o, body, entre=.165, r=.070, volume=.030, sobe=.004)
    ger = g.outfit_lucy_suit(b, parts, mats); res = None
    while True:
        try: yield next(ger)
        except StopIteration as s: res = s.value; break
    traje = res["pieces"][0][0]; cor = (.05, .85, .95); lz = luz_mat("luz_iris", cor); luz = []
    luz.append(faixa(traje, "luz_gola", lambda p: p.z - b.neck - .020, .0011, .0012, lz, lambda p: .10 - abs(p.x)))
    for s, S, w, k in ((1, b.shoulder_l, b.wrist_l, b.knee_l), (-1, b.shoulder_r, b.wrist_r, b.knee_r)):
        E = b.elbow_l if s > 0 else b.elbow_r
        def eixo(p, S=S, E=E, w=w):       # distância para a frente do eixo do braço, e para fora dele
            A, B_ = (S, E) if (p - E).dot((w - S).normalized()) < 0 else (E, w)
            ax = (B_ - A).normalized(); q = p - A - ax * (p - A).dot(ax); fora = Vector((s, 0, 0)) - ax * (ax.x * s)
            return q.y, q.dot(fora.normalized())
        luz.append(faixa(traje, f"luz_manga_{s}", lambda p, eixo=eixo: eixo(p)[0] - .006, .0012, .0012, lz,
                         lambda p, eixo=eixo, s=s, S=S, w=w: min(eixo(p)[1] - .006, p.x * s - abs(S.x) - .055, (p - w).length - .085)))
        luz.append(faixa(traje, f"luz_coxa_{s}", lambda p, k=k: p.y - (k.y + .012), .0012, .0012, lz,
                         lambda p, s=s, k=k: min(p.x * s - abs(k.x) - .015, p.z - k.z - .075, b.thigh_top - .06 - p.z)))
    yield "luzes"
    res["luzes"] = luz + implantes(b, cor)
    return res

def outfit_kael_cidade(b, parts, mats):
    ger = g.outfit_kael(b, parts, mats); res = None
    while True:
        try: yield next(ger)
        except StopIteration as s: res = s.value; break
    casaco, abas = res["pieces"][0][0], res["pieces"][1][0]
    lz = luz_mat("luz_kael", (1., .42, .06)); luz = []
    zmin = min(v.co.z for v in abas.data.vertices)
    for s, w in ((1, b.wrist_l), (-1, b.wrist_r)):
        luz.append(faixa(casaco, f"luz_punho_{s}", lambda p, w=w: (p - w).length - .070, .0016, .0035, lz, lambda p, s=s: p.x * s - .15))
    luz.append(faixa(abas, "luz_abas", lambda p: p.z - zmin - .055, .0016, .004, lz, lambda p: p.y))
    luz.append(faixa(casaco, "luz_costas", lambda p: p.z - (b.chest + .035), .0020, .004, lz, lambda p: min(p.y - .02, .13 - abs(p.x))))
    e = [parts["eyes"].matrix_world @ v.co for v in parts["eyes"].data.vertices]; b.eye_z_iris = sum(p.z for p in e) / len(e)
    k = sum(abs(p.x) for p in e) / len(e) / .0315; print("escala do implante", k)
    luz += implantes(b, (1., .42, .06), k, curto=.018)
    res["luzes"] = luz
    return res
