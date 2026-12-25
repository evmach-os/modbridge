"""Materiais procedurais e "assar" (bake) em textura, no Cycles.

As roupas são descritas por funções em nós do Blender (ruído de trama, grão de
couro, costuras, pespontos, painéis), escritas com uma pequena linguagem de
expressões (``E``) em vez de montar nó a nó. Depois cada peça é assada para
imagens: cor (difusa), normal (espaço tangente, com o relevo dos nós) e oclusão
de ambiente (com o resto do avatar fazendo sombra); a oclusão é multiplicada na
cor. O resultado vira um material Principled simples (cor + normal), que o
exportador glTF e o mb-avatar entendem.
"""

from __future__ import annotations

import bpy
import numpy as np


# ---------------------------------------------------------------------------
# Linguagem de expressões sobre nós de shader
# ---------------------------------------------------------------------------
class Ctx:
    """Uma árvore de nós em construção."""

    def __init__(self, mat: bpy.types.Material):
        self.mat = mat
        self.nt = mat.node_tree
        self._cache: dict = {}

    def node(self, kind: str, **props):
        n = self.nt.nodes.new(kind)
        for k, v in props.items():
            setattr(n, k, v)
        return n

    def link(self, out, inp):
        self.nt.links.new(out, inp)

    # entradas -------------------------------------------------------------
    def const(self, v: float) -> "E":
        n = self.node("ShaderNodeValue")
        n.outputs[0].default_value = float(v)
        return E(self, n.outputs[0])

    def _texco(self):
        if "texco" not in self._cache:
            self._cache["texco"] = self.node("ShaderNodeTexCoord")
        return self._cache["texco"]

    def _geo(self):
        if "geo" not in self._cache:
            self._cache["geo"] = self.node("ShaderNodeNewGeometry")
        return self._cache["geo"]

    def pos(self):
        """Posição no espaço do objeto (= mundo; os objetos ficam na origem)."""
        if "pos" not in self._cache:
            sep = self.node("ShaderNodeSeparateXYZ")
            self.link(self._texco().outputs["Object"], sep.inputs[0])
            self._cache["pos"] = (E(self, sep.outputs[0]), E(self, sep.outputs[1]), E(self, sep.outputs[2]))
        return self._cache["pos"]

    def normal(self):
        if "nrm" not in self._cache:
            sep = self.node("ShaderNodeSeparateXYZ")
            self.link(self._geo().outputs["Normal"], sep.inputs[0])
            self._cache["nrm"] = (E(self, sep.outputs[0]), E(self, sep.outputs[1]), E(self, sep.outputs[2]))
        return self._cache["nrm"]

    def pointiness(self) -> "E":
        return E(self, self._geo().outputs["Pointiness"])

    def attr(self, name: str) -> "E":
        n = self.node("ShaderNodeAttribute", attribute_name=name)
        return E(self, n.outputs["Fac"])

    def vec(self, x: "E", y: "E", z: "E"):
        n = self.node("ShaderNodeCombineXYZ")
        for i, c in enumerate((x, y, z)):
            self.link(self.e(c).s, n.inputs[i])
        return n.outputs[0]

    def e(self, v) -> "E":
        return v if isinstance(v, E) else self.const(v)

    # texturas -------------------------------------------------------------
    def _vector(self, scale: float, stretch=(1.0, 1.0, 1.0)):
        x, y, z = self.pos()
        return self.vec(x * (scale * stretch[0]), y * (scale * stretch[1]), z * (scale * stretch[2]))

    def noise(self, scale: float, detail: float = 4.0, rough: float = 0.55, stretch=(1, 1, 1),
              distortion: float = 0.0) -> "E":
        n = self.node("ShaderNodeTexNoise")
        n.noise_dimensions = "3D"
        self.link(self._vector(scale, stretch), n.inputs["Vector"])
        n.inputs["Scale"].default_value = 1.0
        n.inputs["Detail"].default_value = detail
        n.inputs["Roughness"].default_value = rough
        n.inputs["Distortion"].default_value = distortion
        return E(self, n.outputs["Fac"])

    def voronoi(self, scale: float, feature: str = "F1", out: str = "Distance", randomness: float = 1.0) -> "E":
        n = self.node("ShaderNodeTexVoronoi", feature=feature)
        self.link(self._vector(scale), n.inputs["Vector"])
        n.inputs["Scale"].default_value = 1.0
        n.inputs["Randomness"].default_value = randomness
        return E(self, n.outputs[out])

    def image(self, img) -> "C":
        n = self.node("ShaderNodeTexImage")
        n.image = img
        return C(self, n.outputs["Color"])

    def rgb(self, c) -> "C":
        n = self.node("ShaderNodeRGB")
        n.outputs[0].default_value = (*c[:3], 1.0)
        return C(self, n.outputs[0])


class E:
    """Escalar (saída de nó) com aritmética."""

    def __init__(self, ctx: Ctx, s):
        self.c, self.s = ctx, s

    def _op(self, op: str, *others, clamp: bool = False) -> "E":
        n = self.c.node("ShaderNodeMath", operation=op, use_clamp=clamp)
        self.c.link(self.s, n.inputs[0])
        for i, o in enumerate(others, start=1):
            o = self.c.e(o)
            self.c.link(o.s, n.inputs[i])
        return E(self.c, n.outputs[0])

    def __add__(self, o): return self._op("ADD", o)
    def __radd__(self, o): return self.c.e(o)._op("ADD", self)
    def __sub__(self, o): return self._op("SUBTRACT", o)
    def __rsub__(self, o): return self.c.e(o)._op("SUBTRACT", self)
    def __mul__(self, o): return self._op("MULTIPLY", o)
    def __rmul__(self, o): return self.c.e(o)._op("MULTIPLY", self)
    def __truediv__(self, o): return self._op("DIVIDE", o)
    def __neg__(self): return self._op("MULTIPLY", -1.0)
    def __pow__(self, o):
        return self * self if o == 2 else self._op("POWER", o)
    def abs(self): return self._op("ABSOLUTE")
    def min(self, o): return self._op("MINIMUM", o)
    def max(self, o): return self._op("MAXIMUM", o)
    def sin(self): return self._op("SINE")
    def pow(self, o): return self._op("POWER", o)
    def clamp(self): return self._op("ADD", 0.0, clamp=True)
    def sign(self): return self._op("SIGN")
    def fract(self): return self._op("FRACT")

    def smooth(self, a: float, b: float) -> "E":
        """0 em ``a``, 1 em ``b`` (suave)."""
        n = self.c.node("ShaderNodeMapRange", interpolation_type="SMOOTHSTEP")
        self.c.link(self.s, n.inputs["Value"])
        n.inputs["From Min"].default_value = a
        n.inputs["From Max"].default_value = b
        return E(self.c, n.outputs["Result"])

    def line(self, width: float) -> "E":
        """1 perto de zero (faixa de meia-largura ``width``), 0 longe: costura."""
        return 1.0 - self.abs().smooth(width * 0.4, width)


def _sock(socks, name: str, typ: str):
    return next(x for x in socks if x.name == name and x.type == typ)


class C:
    """Cor RGBA."""

    def __init__(self, ctx: Ctx, s):
        self.c, self.s = ctx, s

    def mix(self, other: "C", fac, blend: str = "MIX") -> "C":
        n = self.c.node("ShaderNodeMix", data_type="RGBA", blend_type=blend)
        self.c.link(self.c.e(fac).s, _sock(n.inputs, "Factor", "VALUE"))
        self.c.link(self.s, _sock(n.inputs, "A", "RGBA"))
        self.c.link(other.s, _sock(n.inputs, "B", "RGBA"))
        return C(self.c, _sock(n.outputs, "Result", "RGBA"))

    def scale(self, fac) -> "C":
        n = self.c.node("ShaderNodeMix", data_type="RGBA", blend_type="MULTIPLY")
        _sock(n.inputs, "Factor", "VALUE").default_value = 1.0
        self.c.link(self.s, _sock(n.inputs, "A", "RGBA"))
        g = self.c.node("ShaderNodeCombineColor")
        f = self.c.e(fac)
        for i in range(3):
            self.c.link(f.s, g.inputs[i])
        self.c.link(g.outputs[0], _sock(n.inputs, "B", "RGBA"))
        return C(self.c, _sock(n.outputs, "Result", "RGBA"))


def build_material(name: str, recipe) -> bpy.types.Material:
    """``recipe(ctx) -> (cor C, altura E | None, rugosidade float, metal float, força do relevo)``."""
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    nt = m.node_tree
    for n in list(nt.nodes):
        nt.nodes.remove(n)
    ctx = Ctx(m)
    out = ctx.node("ShaderNodeOutputMaterial")
    bsdf = ctx.node("ShaderNodeBsdfPrincipled")
    ctx.link(bsdf.outputs["BSDF"], out.inputs["Surface"])
    color, height, rough, metal, strength = recipe(ctx)
    ctx.link(color.s, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = rough
    bsdf.inputs["Metallic"].default_value = 0.0     # assar a cor de um metal daria preto; o Skyrim não usa

    if height is not None:
        bump = ctx.node("ShaderNodeBump")
        bump.inputs["Strength"].default_value = strength
        bump.inputs["Distance"].default_value = 0.002
        ctx.link(height.s, bump.inputs["Height"])
        ctx.link(bump.outputs["Normal"], bsdf.inputs["Normal"])
    m["mb_roughness"] = rough
    m["mb_metal"] = metal
    return m


# ---------------------------------------------------------------------------
# Assar
# ---------------------------------------------------------------------------
def _setup_cycles(samples: int) -> None:
    sc = bpy.context.scene
    sc.render.engine = "CYCLES"
    sc.cycles.device = "CPU"
    sc.cycles.samples = samples
    sc.cycles.use_denoising = False
    sc.render.bake.margin = 6
    sc.render.bake.use_clear = True


def _bake_one(obj, image, kind: str, samples: int) -> None:
    _setup_cycles(samples)
    for slot in obj.material_slots:
        nt = slot.material.node_tree
        n = nt.nodes.get("mb_bake_target") or nt.nodes.new("ShaderNodeTexImage")
        n.name = "mb_bake_target"
        n.image = image
        nt.nodes.active = n
        n.select = True
    for o in bpy.context.view_layer.objects:
        o.select_set(False)
    obj.select_set(True)
    bpy.context.view_layer.objects.active = obj
    if kind == "DIFFUSE":
        bpy.ops.object.bake(type="DIFFUSE", pass_filter={"COLOR"})
    elif kind == "NORMAL":
        bpy.ops.object.bake(type="NORMAL", normal_space="TANGENT")
    else:
        bpy.ops.object.bake(type=kind)


def _pixels(img) -> np.ndarray:
    a = np.empty(img.size[0] * img.size[1] * 4, np.float32)
    img.pixels.foreach_get(a)
    return a.reshape(img.size[1], img.size[0], 4)


def bake_object(obj, name: str, size: int, ao_strength: float = 0.6, ao_samples: int = 64,
                simple_material=None) -> bpy.types.Material:
    """Assa cor, normal e oclusão de ``obj`` (todos os materiais dele para um
    único par de imagens) e troca os materiais por um Principled simples."""
    col = bpy.data.images.new(name + "_d", size, size, alpha=True)
    nrm = bpy.data.images.new(name, size, size, alpha=True)        # o mb-avatar acrescenta "_n"
    ao = bpy.data.images.new(name + "_ao", size, size, alpha=True)
    nrm.colorspace_settings.name = "Non-Color"
    ao.colorspace_settings.name = "Non-Color"
    _bake_one(obj, col, "DIFFUSE", 1)
    _bake_one(obj, nrm, "NORMAL", 4)
    _bake_one(obj, ao, "AO", ao_samples)
    c = _pixels(col)
    o = _pixels(ao)[..., :1]
    # oclusão: escurece dobras, junções e o lado de dentro (sem chegar a preto)
    c[..., :3] *= (1.0 - ao_strength) + ao_strength * np.clip(o, 0, 1) ** 0.8
    c[..., 3] = 1.0
    col.pixels.foreach_set(c.ravel())
    col.pack()
    nrm.pack()
    rough = obj.material_slots[0].material.get("mb_roughness", 0.6) if obj.material_slots else 0.6
    m = simple_material(name, col, roughness=rough, normal_image=nrm)
    obj.data.materials.clear()
    obj.data.materials.append(m)
    for p in obj.data.polygons:
        p.material_index = 0
    bpy.data.images.remove(ao)
    return m


def bake_color_only(obj, name: str, size: int, simple_material, alpha_image=None) -> bpy.types.Material:
    """Só a cor (pele com maquiagem): mantém a normal/plana."""
    col = bpy.data.images.new(name, size, size, alpha=True)
    _bake_one(obj, col, "DIFFUSE", 1)
    c = _pixels(col)
    c[..., 3] = 1.0
    col.pixels.foreach_set(c.ravel())
    col.pack()
    m = simple_material(name, col)
    obj.data.materials.clear()
    obj.data.materials.append(m)
    for p in obj.data.polygons:
        p.material_index = 0
    return m
