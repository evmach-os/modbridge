"""Leitor/escritor de NIF do Skyrim SE (20.2.0.7, user 12, BS stream 100).

Só os blocos que o mb-avatar usa são interpretados; os demais ficam como bytes
crus (o cabeçalho traz o tamanho de cada bloco, então dá para pular e regravar
sem entender). Cada bloco interpretado é conferido: a leitura tem de consumir
exatamente o tamanho declarado no cabeçalho, e a regravação tem de dar os
mesmos bytes (``tests/test_nif.py`` faz isso com os arquivos vanilla).

Layout dos blocos conforme o nif.xml do projeto NifTools (versão 20.2.0.7,
BSVER 100), conferido contra os arquivos da instalação.
"""

from __future__ import annotations

import struct
from dataclasses import dataclass, field
from typing import Callable

from .nifio import Reader, Writer

NIF_VERSION = 0x14020007
USER_VERSION = 12
BS_VERSION = 100
HEADER_LINE = b"Gamebryo File Format, Version 20.2.0.7"

IDENTITY33 = (1.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 1.0)


class NifError(ValueError):
    pass


# ---------------------------------------------------------------------------
# Strings do cabeçalho: os blocos guardam o texto; o índice é resolvido na E/S.
# ---------------------------------------------------------------------------
class StringTable:
    def __init__(self, strings: list[str] | None = None):
        self.strings: list[str] = list(strings or [])
        self._index = {s: i for i, s in enumerate(self.strings)}

    def get(self, idx: int) -> str | None:
        if idx < 0 or idx == 0xFFFFFFFF:
            return None
        return self.strings[idx]

    def index(self, s: str | None) -> int:
        if s is None:
            return -1
        i = self._index.get(s)
        if i is None:
            i = len(self.strings)
            self.strings.append(s)
            self._index[s] = i
        return i


# ---------------------------------------------------------------------------
# Blocos
# ---------------------------------------------------------------------------
@dataclass
class Block:
    """Bloco cru (tipo não interpretado)."""
    raw: bytes = b""
    TYPE = ""

    def read(self, r: Reader, st: StringTable, size: int) -> None:
        self.raw = r.bytes(size)

    def write(self, w: Writer, st: StringTable) -> None:
        w.raw(self.raw)


@dataclass
class NiObjectNET(Block):
    name: str | None = None
    extra_data: list[int] = field(default_factory=list)
    controller: int = -1

    def read_net(self, r: Reader, st: StringTable) -> None:
        self.name = st.get(r.i32())
        n = r.u32()
        self.extra_data = list(r.many("i", n))
        self.controller = r.i32()

    def write_net(self, w: Writer, st: StringTable) -> None:
        w.i32(st.index(self.name))
        w.u32(len(self.extra_data))
        for x in self.extra_data:
            w.i32(x)
        w.i32(self.controller)


@dataclass
class NiAVObject(NiObjectNET):
    flags: int = 0x0E
    translation: tuple = (0.0, 0.0, 0.0)
    rotation: tuple = IDENTITY33
    scale: float = 1.0
    collision: int = -1

    def read_av(self, r: Reader, st: StringTable) -> None:
        self.read_net(r, st)
        self.flags = r.u32()
        self.translation = r.vec3()
        self.rotation = r.mat33()
        self.scale = r.f32()
        self.collision = r.i32()

    def write_av(self, w: Writer, st: StringTable) -> None:
        self.write_net(w, st)
        w.u32(self.flags)
        w.vec3(self.translation)
        w.mat33(self.rotation)
        w.f32(self.scale)
        w.i32(self.collision)


@dataclass
class NiNode(NiAVObject):
    children: list[int] = field(default_factory=list)
    effects: list[int] = field(default_factory=list)
    TYPE = "NiNode"

    def read(self, r: Reader, st: StringTable, size: int) -> None:
        self.read_av(r, st)
        self.children = list(r.many("i", r.u32()))
        self.effects = list(r.many("i", r.u32()))

    def write(self, w: Writer, st: StringTable) -> None:
        self.write_av(w, st)
        w.u32(len(self.children))
        for c in self.children:
            w.i32(c)
        w.u32(len(self.effects))
        for c in self.effects:
            w.i32(c)


class BSFadeNode(NiNode):
    TYPE = "BSFadeNode"


class BSLeafAnimNode(NiNode):
    TYPE = "BSLeafAnimNode"


# --- Dados extras -----------------------------------------------------------
@dataclass
class NiStringExtraData(Block):
    name: str | None = None
    value: str | None = None
    TYPE = "NiStringExtraData"

    def read(self, r, st, size):
        self.name = st.get(r.i32())
        self.value = st.get(r.i32())

    def write(self, w, st):
        w.i32(st.index(self.name))
        w.i32(st.index(self.value))


@dataclass
class NiIntegerExtraData(Block):
    name: str | None = None
    value: int = 0
    TYPE = "NiIntegerExtraData"

    def read(self, r, st, size):
        self.name = st.get(r.i32())
        self.value = r.u32()

    def write(self, w, st):
        w.i32(st.index(self.name))
        w.u32(self.value)


# --- Vértices SSE ------------------------------------------------------------
VA_VERTEX = 0x001
VA_UV = 0x002
VA_UV2 = 0x004
VA_NORMAL = 0x008
VA_TANGENT = 0x010
VA_COLOR = 0x020
VA_SKINNED = 0x040
VA_LAND = 0x080
VA_EYE = 0x100
VA_FULLPREC = 0x400


@dataclass
class Vertex:
    pos: tuple = (0.0, 0.0, 0.0)
    bitangent_x: float = 0.0
    unused_w: int = 0
    uv: tuple = (0.0, 0.0)
    normal: tuple = (0, 0, 0)      # bytes crus (0..255)
    bitangent_y: int = 0
    tangent: tuple = (0, 0, 0)
    bitangent_z: int = 0
    color: tuple = (255, 255, 255, 255)
    weights: tuple = (0.0, 0.0, 0.0, 0.0)
    bones: tuple = (0, 0, 0, 0)
    eye: float = 0.0


def make_vertex_desc(flags: int) -> int:
    """Monta o BSVertexDesc (u64) para os atributos em ``flags`` (formato SSE)."""
    off = 0
    offsets = {}
    if flags & VA_VERTEX:
        off += 16  # 3 floats + (bitangent x ou unused w)
    if flags & VA_UV:
        offsets["uv"] = off
        off += 4
    if flags & VA_UV2:
        offsets["uv2"] = off
        off += 4
    if flags & VA_NORMAL:
        offsets["normal"] = off
        off += 4
    if flags & VA_TANGENT:
        offsets["tangent"] = off
        off += 4
    if flags & VA_COLOR:
        offsets["color"] = off
        off += 4
    if flags & VA_SKINNED:
        offsets["skin"] = off
        off += 12
    if flags & VA_LAND:
        offsets["land"] = off
        off += 4
    if flags & VA_EYE:
        offsets["eye"] = off
        off += 4
    desc = (off // 4) & 0xF
    for key, shift in (("uv", 8), ("uv2", 12), ("normal", 16), ("tangent", 20),
                       ("color", 24), ("skin", 28), ("land", 32), ("eye", 36)):
        if key in offsets:
            desc |= ((offsets[key] // 4) & 0xF) << shift
    desc |= (flags & 0xFFF) << 44
    return desc


def desc_flags(desc: int) -> int:
    return (desc >> 44) & 0xFFF


def desc_size(desc: int) -> int:
    return (desc & 0xF) * 4


def read_vertex(r: Reader, flags: int) -> Vertex:
    v = Vertex()
    if flags & VA_VERTEX:
        v.pos = r.vec3()
        if flags & VA_TANGENT:
            v.bitangent_x = r.f32()
        else:
            v.unused_w = r.u32()
    if flags & VA_UV:
        v.uv = r._take("<2e")
    if flags & VA_UV2:
        raise NifError("UV2 não suportado")
    if flags & VA_NORMAL:
        v.normal = r._take("<3B")
        v.bitangent_y = r.u8()
    if flags & VA_NORMAL and flags & VA_TANGENT:
        v.tangent = r._take("<3B")
        v.bitangent_z = r.u8()
    if flags & VA_COLOR:
        v.color = r._take("<4B")
    if flags & VA_SKINNED:
        v.weights = r._take("<4e")
        v.bones = r._take("<4B")
    if flags & VA_EYE:
        v.eye = r.f32()
    return v


def write_vertex(w: Writer, v: Vertex, flags: int) -> None:
    if flags & VA_VERTEX:
        w.vec3(v.pos)
        if flags & VA_TANGENT:
            w.f32(v.bitangent_x)
        else:
            w.u32(v.unused_w)
    if flags & VA_UV:
        w.pack("2e", *v.uv)
    if flags & VA_NORMAL:
        w.pack("3B", *v.normal)
        w.u8(v.bitangent_y)
    if flags & VA_NORMAL and flags & VA_TANGENT:
        w.pack("3B", *v.tangent)
        w.u8(v.bitangent_z)
    if flags & VA_COLOR:
        w.pack("4B", *v.color)
    if flags & VA_SKINNED:
        w.pack("4e", *v.weights)
        w.pack("4B", *v.bones)
    if flags & VA_EYE:
        w.f32(v.eye)


def unpack_normal(b: tuple) -> tuple[float, float, float]:
    return tuple(x / 255.0 * 2.0 - 1.0 for x in b)  # type: ignore[return-value]


def pack_normal(n) -> tuple[int, int, int]:
    return tuple(max(0, min(255, int(round((c + 1.0) * 0.5 * 255.0)))) for c in n)  # type: ignore[return-value]


@dataclass
class BSTriShape(NiAVObject):
    bound_center: tuple = (0.0, 0.0, 0.0)
    bound_radius: float = 0.0
    skin: int = -1
    shader: int = -1
    alpha: int = -1
    vertex_desc: int = 0
    num_vertices: int = 0       # declarado (no SSE com pele pode ser != len(vertices))
    data_size: int = 0
    vertices: list[Vertex] = field(default_factory=list)
    triangles: list[tuple[int, int, int]] = field(default_factory=list)
    num_triangles: int = 0
    particle_data: bytes = b""
    TYPE = "BSTriShape"

    def read(self, r, st, size):
        self.read_av(r, st)
        self.bound_center = r.vec3()
        self.bound_radius = r.f32()
        self.skin = r.i32()
        self.shader = r.i32()
        self.alpha = r.i32()
        self.vertex_desc = r.u64()
        self.num_triangles = r.u16()
        self.num_vertices = r.u16()
        self.data_size = r.u32()
        flags = desc_flags(self.vertex_desc)
        if self.data_size > 0:
            self.vertices = [read_vertex(r, flags) for _ in range(self.num_vertices)]
            self.triangles = [r._take("<3H") for _ in range(self.num_triangles)]
        else:
            self.vertices, self.triangles = [], []
        self.read_tail(r, st, size)

    def read_tail(self, r, st, size):
        psize = r.u32()
        if psize:
            raise NifError("BSTriShape com dados de partícula não suportado")

    def write(self, w, st):
        self.write_av(w, st)
        w.vec3(self.bound_center)
        w.f32(self.bound_radius)
        w.i32(self.skin)
        w.i32(self.shader)
        w.i32(self.alpha)
        w.u64(self.vertex_desc)
        w.u16(self.num_triangles)
        w.u16(self.num_vertices)
        w.u32(self.data_size)
        if self.data_size > 0:
            flags = desc_flags(self.vertex_desc)
            for v in self.vertices:
                write_vertex(w, v, flags)
            for t in self.triangles:
                w.pack("3H", *t)
        self.write_tail(w, st)

    def write_tail(self, w, st):
        w.u32(0)


@dataclass
class BSDynamicTriShape(BSTriShape):
    dynamic_vertices: list[tuple] = field(default_factory=list)
    TYPE = "BSDynamicTriShape"

    def read_tail(self, r, st, size):
        super().read_tail(r, st, size)
        n = r.u32() // 16
        self.dynamic_vertices = [r._take("<4f") for _ in range(n)]

    def write_tail(self, w, st):
        super().write_tail(w, st)
        w.u32(len(self.dynamic_vertices) * 16)
        for v in self.dynamic_vertices:
            w.pack("4f", *v)


# --- Pele --------------------------------------------------------------------
@dataclass
class NiSkinInstance(Block):
    data: int = -1
    partition: int = -1
    skeleton_root: int = -1
    bones: list[int] = field(default_factory=list)
    TYPE = "NiSkinInstance"

    def read(self, r, st, size):
        self.data = r.i32()
        self.partition = r.i32()
        self.skeleton_root = r.i32()
        self.bones = list(r.many("i", r.u32()))

    def write(self, w, st):
        w.i32(self.data)
        w.i32(self.partition)
        w.i32(self.skeleton_root)
        w.u32(len(self.bones))
        for b in self.bones:
            w.i32(b)


@dataclass
class BSDismemberSkinInstance(NiSkinInstance):
    partitions: list[tuple[int, int]] = field(default_factory=list)  # (flags, body part)
    TYPE = "BSDismemberSkinInstance"

    def read(self, r, st, size):
        super().read(r, st, size)
        n = r.u32()
        self.partitions = [r._take("<HH") for _ in range(n)]

    def write(self, w, st):
        super().write(w, st)
        w.u32(len(self.partitions))
        for f, p in self.partitions:
            w.pack("HH", f, p)


@dataclass
class Transform:
    rotation: tuple = IDENTITY33
    translation: tuple = (0.0, 0.0, 0.0)
    scale: float = 1.0

    @staticmethod
    def read(r: Reader) -> "Transform":
        return Transform(r.mat33(), r.vec3(), r.f32())

    def write(self, w: Writer) -> None:
        w.mat33(self.rotation)
        w.vec3(self.translation)
        w.f32(self.scale)


@dataclass
class BoneData:
    transform: Transform = field(default_factory=Transform)
    bound_center: tuple = (0.0, 0.0, 0.0)
    bound_radius: float = 0.0
    weights: list[tuple[int, float]] = field(default_factory=list)


@dataclass
class NiSkinData(Block):
    transform: Transform = field(default_factory=Transform)
    has_weights: bool = True
    bones: list[BoneData] = field(default_factory=list)
    TYPE = "NiSkinData"

    def read(self, r, st, size):
        self.transform = Transform.read(r)
        n = r.u32()
        self.has_weights = bool(r.u8())
        self.bones = []
        for _ in range(n):
            b = BoneData(Transform.read(r), r.vec3(), r.f32())
            nv = r.u16()
            if self.has_weights:
                b.weights = [r._take("<Hf") for _ in range(nv)]
            self.bones.append(b)

    def write(self, w, st):
        self.transform.write(w)
        w.u32(len(self.bones))
        w.u8(1 if self.has_weights else 0)
        for b in self.bones:
            b.transform.write(w)
            w.vec3(b.bound_center)
            w.f32(b.bound_radius)
            w.u16(len(b.weights))
            if self.has_weights:
                for i, wt in b.weights:
                    w.pack("Hf", i, wt)


@dataclass
class SkinPartition:
    num_vertices: int = 0
    num_triangles: int = 0
    bones: list[int] = field(default_factory=list)
    strips: list[list[int]] = field(default_factory=list)
    weights_per_vertex: int = 4
    vertex_map: list[int] | None = None
    vertex_weights: list[tuple] | None = None
    triangles: list[tuple] | None = None
    bone_indices: list[tuple] | None = None
    lod_level: int = 0
    global_vb: int = 1
    vertex_desc: int = 0
    triangles_copy: list[tuple] = field(default_factory=list)


@dataclass
class NiSkinPartition(Block):
    data_size: int = 0
    vertex_size: int = 0
    vertex_desc: int = 0
    vertices: list[Vertex] = field(default_factory=list)
    partitions: list[SkinPartition] = field(default_factory=list)
    TYPE = "NiSkinPartition"

    def read(self, r, st, size):
        npart = r.u32()
        self.data_size = r.u32()
        self.vertex_size = r.u32()
        self.vertex_desc = r.u64()
        flags = desc_flags(self.vertex_desc)
        nverts = self.data_size // self.vertex_size if self.vertex_size else 0
        self.vertices = [read_vertex(r, flags) for _ in range(nverts)]
        self.partitions = []
        for _ in range(npart):
            p = SkinPartition()
            p.num_vertices = r.u16()
            p.num_triangles = r.u16()
            nbones = r.u16()
            nstrips = r.u16()
            p.weights_per_vertex = r.u16()
            p.bones = list(r.many("H", nbones))
            if r.u8():
                p.vertex_map = list(r.many("H", p.num_vertices))
            if r.u8():
                p.vertex_weights = [r._take("<" + "f" * p.weights_per_vertex) for _ in range(p.num_vertices)]
            strip_lengths = list(r.many("H", nstrips))
            if r.u8():
                if nstrips:
                    p.strips = [list(r.many("H", n)) for n in strip_lengths]
                else:
                    p.triangles = [r._take("<3H") for _ in range(p.num_triangles)]
            if r.u8():
                p.bone_indices = [r._take("<" + "B" * p.weights_per_vertex) for _ in range(p.num_vertices)]
            p.lod_level = r.u8()
            p.global_vb = r.u8()
            p.vertex_desc = r.u64()
            p.triangles_copy = [r._take("<3H") for _ in range(p.num_triangles)]
            self.partitions.append(p)

    def write(self, w, st):
        w.u32(len(self.partitions))
        w.u32(self.data_size)
        w.u32(self.vertex_size)
        w.u64(self.vertex_desc)
        flags = desc_flags(self.vertex_desc)
        for v in self.vertices:
            write_vertex(w, v, flags)
        for p in self.partitions:
            w.u16(p.num_vertices)
            w.u16(p.num_triangles)
            w.u16(len(p.bones))
            w.u16(len(p.strips))
            w.u16(p.weights_per_vertex)
            for b in p.bones:
                w.u16(b)
            w.u8(1 if p.vertex_map is not None else 0)
            for x in p.vertex_map or ():
                w.u16(x)
            w.u8(1 if p.vertex_weights is not None else 0)
            for vw in p.vertex_weights or ():
                w.pack("f" * p.weights_per_vertex, *vw)
            for s in p.strips:
                w.u16(len(s))
            has_faces = bool(p.strips) or p.triangles is not None
            w.u8(1 if has_faces else 0)
            if p.strips:
                for s in p.strips:
                    for x in s:
                        w.u16(x)
            elif p.triangles is not None:
                for t in p.triangles:
                    w.pack("3H", *t)
            w.u8(1 if p.bone_indices is not None else 0)
            for bi in p.bone_indices or ():
                w.pack("B" * p.weights_per_vertex, *bi)
            w.u8(p.lod_level)
            w.u8(p.global_vb)
            w.u64(p.vertex_desc)
            for t in p.triangles_copy:
                w.pack("3H", *t)


# --- Materiais ---------------------------------------------------------------
@dataclass
class BSShaderTextureSet(Block):
    textures: list[str] = field(default_factory=list)
    TYPE = "BSShaderTextureSet"

    def read(self, r, st, size):
        self.textures = [r.sized_string() for _ in range(r.u32())]

    def write(self, w, st):
        w.u32(len(self.textures))
        for t in self.textures:
            w.sized_string(t)


# Tipos de shader do BSLightingShaderProperty e os campos extras de cada um.
SHADER_DEFAULT = 0
SHADER_ENVMAP = 1
SHADER_GLOW = 2
SHADER_PARALLAX = 3
SHADER_FACE_TINT = 4
SHADER_SKIN_TINT = 5
SHADER_HAIR_TINT = 6
SHADER_PARALLAX_OCC = 7
SHADER_MULTITEX = 8
SHADER_LODLAND = 9
SHADER_MULTILAYER_PARALLAX = 11
SHADER_TREE = 12
SHADER_SPARKLE = 14
SHADER_EYE = 16

_SHADER_EXTRA = {
    SHADER_ENVMAP: "f",
    SHADER_SKIN_TINT: "3f",
    SHADER_HAIR_TINT: "3f",
    SHADER_PARALLAX_OCC: "2f",
    SHADER_MULTILAYER_PARALLAX: "f f 2f f",
    SHADER_SPARKLE: "4f",
    SHADER_EYE: "f 3f 3f",
}

# Flags de shader (Skyrim; SkyrimShaderPropertyFlags1/2 do nif.xml). Conferidas
# nos corpos vanilla: roupa íntima = 0x82400303 / 0x8001; pele = 0x82601303.
SLSF1_SPECULAR = 1 << 0
SLSF1_SKINNED = 1 << 1
SLSF1_RECEIVE_SHADOWS = 1 << 8
SLSF1_CAST_SHADOWS = 1 << 9
SLSF1_MODEL_SPACE_NORMALS = 1 << 12
SLSF1_FACEGEN_RGB_TINT = 1 << 21
SLSF1_OWN_EMIT = 1 << 22
SLSF1_REMAPPABLE_TEXTURES = 1 << 25
SLSF1_ZBUFFER_TEST = 1 << 31
SLSF2_ZBUFFER_WRITE = 1 << 0
SLSF2_DOUBLE_SIDED = 1 << 4
SLSF2_ENVMAP_LIGHT_FADE = 1 << 15


@dataclass
class BSLightingShaderProperty(NiObjectNET):
    shader_type: int = SHADER_DEFAULT
    flags1: int = 0
    flags2: int = 0
    uv_offset: tuple = (0.0, 0.0)
    uv_scale: tuple = (1.0, 1.0)
    texture_set: int = -1
    emissive_color: tuple = (0.0, 0.0, 0.0)
    emissive_multiple: float = 1.0
    clamp_mode: int = 3
    alpha: float = 1.0
    refraction_strength: float = 0.0
    glossiness: float = 80.0
    specular_color: tuple = (1.0, 1.0, 1.0)
    specular_strength: float = 1.0
    lighting_effect1: float = 0.3
    lighting_effect2: float = 2.0
    extra: tuple = ()
    TYPE = "BSLightingShaderProperty"

    def read(self, r, st, size):
        self.shader_type = r.u32()
        self.read_net(r, st)
        self.flags1 = r.u32()
        self.flags2 = r.u32()
        self.uv_offset = r._take("<2f")
        self.uv_scale = r._take("<2f")
        self.texture_set = r.i32()
        self.emissive_color = r.vec3()
        self.emissive_multiple = r.f32()
        self.clamp_mode = r.u32()
        self.alpha = r.f32()
        self.refraction_strength = r.f32()
        self.glossiness = r.f32()
        self.specular_color = r.vec3()
        self.specular_strength = r.f32()
        self.lighting_effect1 = r.f32()
        self.lighting_effect2 = r.f32()
        fmt = _SHADER_EXTRA.get(self.shader_type, "").replace(" ", "")
        self.extra = r._take("<" + fmt) if fmt else ()

    def write(self, w, st):
        w.u32(self.shader_type)
        self.write_net(w, st)
        w.u32(self.flags1)
        w.u32(self.flags2)
        w.pack("2f", *self.uv_offset)
        w.pack("2f", *self.uv_scale)
        w.i32(self.texture_set)
        w.vec3(self.emissive_color)
        w.f32(self.emissive_multiple)
        w.u32(self.clamp_mode)
        w.f32(self.alpha)
        w.f32(self.refraction_strength)
        w.f32(self.glossiness)
        w.vec3(self.specular_color)
        w.f32(self.specular_strength)
        w.f32(self.lighting_effect1)
        w.f32(self.lighting_effect2)
        fmt = _SHADER_EXTRA.get(self.shader_type, "").replace(" ", "")
        if fmt:
            w.pack(fmt, *self.extra)


@dataclass
class NiAlphaProperty(NiObjectNET):
    flags: int = 0x00ED
    threshold: int = 128
    TYPE = "NiAlphaProperty"

    def read(self, r, st, size):
        self.read_net(r, st)
        self.flags = r.u16()
        self.threshold = r.u8()

    def write(self, w, st):
        self.write_net(w, st)
        w.u16(self.flags)
        w.u8(self.threshold)


BLOCK_TYPES: dict[str, Callable[[], Block]] = {
    cls.TYPE: cls for cls in (
        NiNode, BSFadeNode, BSLeafAnimNode, NiStringExtraData, NiIntegerExtraData, BSTriShape,
        BSDynamicTriShape, NiSkinInstance, BSDismemberSkinInstance, NiSkinData, NiSkinPartition,
        BSShaderTextureSet, BSLightingShaderProperty, NiAlphaProperty)
}


class RawBlock(Block):
    def __init__(self, type_name: str, raw: bytes = b""):
        super().__init__(raw)
        self.type_name = type_name


def type_name(b: Block) -> str:
    return b.type_name if isinstance(b, RawBlock) else b.TYPE


# ---------------------------------------------------------------------------
# Arquivo
# ---------------------------------------------------------------------------
@dataclass
class NifFile:
    blocks: list[Block] = field(default_factory=list)
    roots: list[int] = field(default_factory=lambda: [0])
    author: str = ""
    process_script: str = ""
    export_script: str = ""
    strings: StringTable = field(default_factory=StringTable)
    max_string_len: int | None = None   # só para regravar idêntico
    block_type_order: list[str] | None = None

    # -- leitura -------------------------------------------------------------
    @staticmethod
    def parse(data: bytes, strict: bool = True, raw_only: bool = False) -> "NifFile":
        r = Reader(data)
        line = r.line()
        if line != HEADER_LINE:
            raise NifError(f"cabeçalho NIF inesperado: {line!r}")
        if r.u32() != NIF_VERSION:
            raise NifError("versão NIF diferente de 20.2.0.7")
        if r.u8() != 1:
            raise NifError("NIF big-endian não suportado")
        if r.u32() != USER_VERSION:
            raise NifError("user version diferente de 12")
        nblocks = r.u32()
        bsver = r.u32()
        if bsver != BS_VERSION:
            raise NifError(f"BS stream {bsver} (esperado 100, Skyrim SE)")
        nif = NifFile()
        nif.author = r.export_string()
        nif.process_script = r.export_string()
        nif.export_script = r.export_string()
        ntypes = r.u16()
        types = [r.sized_string() for _ in range(ntypes)]
        nif.block_type_order = types
        type_idx = list(r.many("H", nblocks))
        sizes = list(r.many("I", nblocks))
        nstrings = r.u32()
        nif.max_string_len = r.u32()
        nif.strings = StringTable([r.sized_string() for _ in range(nstrings)])
        ngroups = r.u32()
        r.many("I", ngroups)
        for i in range(nblocks):
            tname = types[type_idx[i] & 0x7FFF]
            start = r.pos
            cls = None if raw_only else BLOCK_TYPES.get(tname)
            if cls is None:
                b: Block = RawBlock(tname)
                b.read(r, nif.strings, sizes[i])
            else:
                b = cls()
                b.read(r, nif.strings, sizes[i])
                used = r.pos - start
                if used != sizes[i]:
                    msg = f"bloco {i} ({tname}): li {used} bytes, cabeçalho diz {sizes[i]}"
                    if strict:
                        raise NifError(msg)
                    r.pos = start
                    b = RawBlock(tname)
                    b.read(r, nif.strings, sizes[i])
            nif.blocks.append(b)
        nroots = r.u32()
        nif.roots = list(r.many("i", nroots))
        if r.pos != len(r.data):
            raise NifError(f"{len(r.data) - r.pos} bytes sobrando após o rodapé")
        return nif

    # -- escrita -------------------------------------------------------------
    def serialize(self) -> bytes:
        # Corpo primeiro: preenche a tabela de strings.
        bodies = []
        for b in self.blocks:
            w = Writer()
            b.write(w, self.strings)
            bodies.append(w.getvalue())
        types: list[str] = []
        if self.block_type_order:
            types = list(self.block_type_order)
        for b in self.blocks:
            t = type_name(b)
            if t not in types:
                types.append(t)
        h = Writer()
        h.raw(HEADER_LINE + b"\n")
        h.u32(NIF_VERSION)
        h.u8(1)
        h.u32(USER_VERSION)
        h.u32(len(self.blocks))
        h.u32(BS_VERSION)
        h.export_string(self.author)
        h.export_string(self.process_script)
        h.export_string(self.export_script)
        h.u16(len(types))
        for t in types:
            h.sized_string(t)
        for b in self.blocks:
            h.u16(types.index(type_name(b)))
        for body in bodies:
            h.u32(len(body))
        strs = self.strings.strings
        h.u32(len(strs))
        maxlen = max((len(s.encode("cp1252")) for s in strs), default=0)
        h.u32(self.max_string_len if self.max_string_len is not None else maxlen)
        for s in strs:
            h.sized_string(s)
        h.u32(0)  # grupos
        out = bytearray(h.getvalue())
        for body in bodies:
            out += body
        f = Writer()
        f.u32(len(self.roots))
        for x in self.roots:
            f.i32(x)
        out += f.getvalue()
        return bytes(out)

    # -- utilidades ----------------------------------------------------------
    def add(self, b: Block) -> int:
        self.blocks.append(b)
        return len(self.blocks) - 1

    def find_named(self, name: str) -> int | None:
        for i, b in enumerate(self.blocks):
            if getattr(b, "name", None) == name and isinstance(b, NiAVObject):
                return i
        return None

    def of_type(self, cls) -> list[tuple[int, Block]]:
        return [(i, b) for i, b in enumerate(self.blocks) if isinstance(b, cls)]
