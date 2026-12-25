"""Texturas: imagens do glTF (PNG/JPG) → DDS sem compressão (B8G8R8A8 com
mipmaps), formato que o Skyrim SE lê (a compressão é um passo à parte: ``compress.py``). O Pillow (ferramenta de autoria, só na
máquina de quem gera) decodifica e redimensiona; o DDS é escrito aqui.
"""

from __future__ import annotations

import io
import struct
from pathlib import Path

try:
    from PIL import Image  # type: ignore
except ImportError:  # pragma: no cover
    Image = None

DDSD_CAPS, DDSD_HEIGHT, DDSD_WIDTH, DDSD_PITCH = 0x1, 0x2, 0x4, 0x8
DDSD_PIXELFORMAT, DDSD_MIPMAPCOUNT = 0x1000, 0x20000
DDPF_ALPHAPIXELS, DDPF_RGB = 0x1, 0x40
DDSCAPS_COMPLEX, DDSCAPS_TEXTURE, DDSCAPS_MIPMAP = 0x8, 0x1000, 0x400000


def require_pillow() -> None:
    if Image is None:
        raise RuntimeError("texturas precisam do Pillow: python -m pip install pillow")


def dds_bytes(levels: list[tuple[int, int, bytes]]) -> bytes:
    """``levels``: (largura, altura, BGRA) do maior para o menor."""
    w, h, _ = levels[0]
    hdr = struct.pack(
        "<4sIIIIIII44s",
        b"DDS ", 124,
        DDSD_CAPS | DDSD_HEIGHT | DDSD_WIDTH | DDSD_PITCH | DDSD_PIXELFORMAT | DDSD_MIPMAPCOUNT,
        h, w, w * 4, 0, len(levels), b"\x00" * 44)
    pf = struct.pack("<IIIIIIII", 32, DDPF_RGB | DDPF_ALPHAPIXELS, 0, 32,
                     0x00FF0000, 0x0000FF00, 0x000000FF, 0xFF000000)
    caps = struct.pack("<IIIII", DDSCAPS_TEXTURE | DDSCAPS_MIPMAP | DDSCAPS_COMPLEX, 0, 0, 0, 0)
    return hdr + pf + caps + b"".join(l[2] for l in levels)


def read_dds_info(data: bytes) -> dict:
    """Lê o cabeçalho de um DDS (para a validação)."""
    if data[:4] != b"DDS ":
        raise ValueError("não é DDS")
    size, flags, h, w, pitch, depth, mips = struct.unpack_from("<7I", data, 4)
    # DDS_PIXELFORMAT começa no byte 76: tamanho, flags, fourcc, bits por pixel.
    pf_flags, fourcc, bits = struct.unpack_from("<I4sI", data, 80)
    dxgi = struct.unpack_from("<I", data, 128)[0] if fourcc == b"DX10" and len(data) >= 148 else 0
    formato = {b"DXT1": "bc1", b"DXT5": "bc3"}.get(fourcc) if pf_flags & 0x4 else "bgra8" if bits == 32 else None
    if dxgi in (98, 99):
        formato = "bc7"
    start = 148 if fourcc == b"DX10" else 128
    if formato in ("bc1", "bc3", "bc7"):
        block = 8 if formato == "bc1" else 16
        expected = start + sum(((max(1, w >> k) + 3) // 4) * ((max(1, h >> k) + 3) // 4) * block for k in range(mips))
    else:
        expected = 128 + sum(max(1, w >> k) * max(1, h >> k) * 4 for k in range(mips))
    return {"width": w, "height": h, "mips": mips, "bits": bits, "pf_flags": pf_flags, "formato": formato,
            "fourcc": fourcc, "size_ok": len(data) == expected}


def _pow2_floor(x: int) -> int:
    p = 1
    while p * 2 <= x:
        p *= 2
    return p


def recolor_image(img, rgb: tuple[int, int, int]):
    """Troca a cor mantendo o detalhe: luminância (normalizada pela mediana) × cor-alvo.
    A mediana é só dos pixels visíveis (alfa ≥ 128): o fundo transparente de um
    cabelo em cartões costuma ser preto e puxaria a mediana para baixo."""
    r, g, b, a = img.split()
    lum = Image.merge("RGB", (r, g, b)).convert("L")
    mask = a.point(lambda v: 255 if v >= 128 else 0)
    hist = lum.histogram(mask=mask)
    if not sum(hist):
        hist = lum.histogram()
    half, acc, med = sum(hist) / 2, 0, 128
    for v, c in enumerate(hist):
        acc += c
        if acc >= half:
            med = max(v, 1)
            break
    bands = [lum.point(lambda v, c=c: min(255, int(v / med * c))) for c in rgb]
    return Image.merge("RGBA", (*bands, a))


def convert(image_data: bytes | None, max_size: int, tint=(1.0, 1.0, 1.0, 1.0),
            normal: bool = False, flip_green: bool = True, spec_alpha: int = 40,
            recolor: tuple[int, int, int] | None = None, spec_mask: bytes | None = None) -> bytes:
    """Imagem → DDS. Sem imagem: textura 4x4 da cor ``tint`` (ou normal plana).

    ``spec_mask`` (só com ``normal``): imagem difusa; o alfa do mapa normal (a máscara especular do
    Skyrim) vale ``spec_alpha`` no tecido escuro e sobe até 255 onde a difusa é clara (friso prata, pesponto; acima de ~105/255, fora dos painéis cinza)."""
    require_pillow()
    if normal and spec_mask is not None:
        mask = Image.open(io.BytesIO(spec_mask)).convert("L")
        if image_data is None:
            img = Image.new("RGBA", mask.size, (128, 128, 255, 255))
            image_data = _png(img)
        base = Image.open(io.BytesIO(image_data))
        w, h = base.size
        tw, th = min(_pow2_floor(w), max_size), min(_pow2_floor(h), max_size)
        lut = [int(round(spec_alpha + (255 - spec_alpha) * _smooth((v - 105) / 60.0))) for v in range(256)]
        spec_alpha_img = mask.resize((tw, th), Image.LANCZOS).point(lut)
    else:
        spec_alpha_img = None
    if image_data is None and recolor is not None and not normal:
        img = Image.new("RGBA", (4, 4), (*recolor, 255))
    elif image_data is None:
        if normal:
            img = Image.new("RGBA", (4, 4), (128, 128, 255, spec_alpha))
        else:
            img = Image.new("RGBA", (4, 4), tuple(int(max(0, min(1, c)) * 255) for c in tint))
    else:
        img = Image.open(io.BytesIO(image_data)).convert("RGBA")
        w, h = img.size
        tw, th = min(_pow2_floor(w), max_size), min(_pow2_floor(h), max_size)
        if (tw, th) != (w, h):
            img = img.resize((tw, th), Image.LANCZOS)
        if normal:
            r, g, b, _a = img.split()
            if flip_green:
                g = g.point(lambda v: 255 - v)
            img = Image.merge("RGBA", (r, g, b, spec_alpha_img if spec_alpha_img is not None
                                       else Image.new("L", img.size, spec_alpha)))
        elif recolor is not None:
            img = recolor_image(img, recolor)
        elif tuple(tint) != (1.0, 1.0, 1.0, 1.0):
            bands = img.split()
            img = Image.merge("RGBA", tuple(
                band.point(lambda v, c=c: int(v * c)) for band, c in zip(bands, tint)))
    levels = []
    cur = img
    while True:
        w, h = cur.size
        levels.append((w, h, cur.tobytes("raw", "BGRA")))
        if w == 1 and h == 1:
            break
        cur = cur.resize((max(1, w // 2), max(1, h // 2)), Image.BOX)
    return dds_bytes(levels)


def _smooth(t: float) -> float:
    t = max(0.0, min(1.0, t))
    return t * t * (3 - 2 * t)


def _png(img) -> bytes:
    buf = io.BytesIO()
    img.save(buf, "PNG")
    return buf.getvalue()


def write(path: Path, data: bytes) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(data)
