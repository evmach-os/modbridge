"""Compressão das texturas .dds (o ``textures.py`` grava B8G8R8A8, 4 bytes por pixel).

BC7 em tudo, por padrão: 1 byte por pixel, com cor, alfa e normal quase sem perda. ``bc1`` troca os mapas de cor opacos por
BC1 (meio byte por pixel, um pouco de degrau em cetim e pele) e deixa os demais em BC7. O BC5 fica de fora de propósito: ele
só guarda vermelho e verde, e o sombreador do Skyrim lê o azul e o alfa (brilho) do mapa normal.

O codificador é o do pacote ``etcpak`` (MIT; dentro dele, etcpak e bc7enc, também livres): ``python -m pip install etcpak``.
Sem ele, sobra o do Pillow: BC1 nos mapas de cor opacos e BC3 no resto (mais granulado nos mapas normais).
Os mipmaps já gravados são mantidos, nível a nível.
"""

from __future__ import annotations

import io
import os
import struct
from concurrent.futures import ProcessPoolExecutor
from pathlib import Path

from . import textures

try:
    import etcpak  # type: ignore
except ImportError:  # pragma: no cover
    etcpak = None

MODES = ("bc7", "bc1", "nenhuma")
_DXGI_BC7 = 98


def available() -> str:
    return "etcpak (BC7)" if etcpak is not None else "Pillow (BC1/BC3; para BC7: python -m pip install etcpak)"


def choose(is_normal: bool, opaque: bool, mode: str) -> str:
    """Formato de um mapa: ``bc7``, ``bc1`` ou ``bc3``."""
    if etcpak is not None:
        return "bc1" if mode == "bc1" and opaque and not is_normal else "bc7"
    return "bc1" if opaque and not is_normal else "bc3"


def _blocks(rgba: bytes, w: int, h: int) -> tuple[bytes, int, int]:
    """Completa até múltiplos de 4 (mips 2x2 e 1x1), repetindo a borda."""
    W, H = max(4, (w + 3) // 4 * 4), max(4, (h + 3) // 4 * 4)
    if (W, H) == (w, h):
        return rgba, w, h
    rows = []
    for y in range(H):
        row = rgba[min(y, h - 1) * w * 4:(min(y, h - 1) + 1) * w * 4]
        rows.append(row + row[-4:] * (W - w))
    return b"".join(rows), W, H


def _pillow_level(rgba: bytes, w: int, h: int, fmt: str) -> bytes:
    textures.require_pillow()
    out = io.BytesIO()
    textures.Image.frombytes("RGBA", (w, h), rgba).save(out, "DDS", pixel_format="DXT1" if fmt == "bc1" else "DXT5")
    return out.getvalue()[128:]


def encode(rgba: bytes, w: int, h: int, fmt: str) -> bytes:
    data, W, H = _blocks(rgba, w, h)
    if etcpak is None:
        return _pillow_level(data, W, H, fmt)
    return {"bc7": etcpak.compress_bc7, "bc1": etcpak.compress_bc1, "bc3": etcpak.compress_bc3}[fmt](data, W, H)


def header(w: int, h: int, mips: int, fmt: str, top_size: int) -> bytes:
    flags = 0x1 | 0x2 | 0x4 | 0x1000 | 0x20000 | 0x80000    # CAPS, HEIGHT, WIDTH, PIXELFORMAT, MIPMAPCOUNT, LINEARSIZE
    fourcc = {"bc7": b"DX10", "bc1": b"DXT1", "bc3": b"DXT5"}[fmt]
    out = struct.pack("<4sIIIIIII44s", b"DDS ", 124, flags, h, w, top_size, 0, mips, b"\x00" * 44)
    out += struct.pack("<II4sIIIII", 32, 0x4, fourcc, 0, 0, 0, 0, 0)
    out += struct.pack("<IIIII", 0x1000 | 0x400000 | 0x8, 0, 0, 0, 0)
    if fmt == "bc7":
        out += struct.pack("<IIIII", _DXGI_BC7, 3, 0, 1, 0)     # textura 2D, 1 item
    return out


def compress_bytes(data: bytes, is_normal: bool, mode: str = "bc7") -> bytes | None:
    """DDS B8G8R8A8 → DDS comprimido. Nulo: já comprimido, de outro formato, ou pequeno demais para valer a pena."""
    info = textures.read_dds_info(data)
    w, h, mips = info["width"], info["height"], max(1, info["mips"])
    if info["formato"] != "bgra8" or not info["size_ok"] or max(w, h) < 16:
        return None
    levels, off = [], 128
    for k in range(mips):
        lw, lh = max(1, w >> k), max(1, h >> k)
        bgra = data[off:off + lw * lh * 4]
        off += len(bgra)
        rgba = bytearray(bgra)
        rgba[0::4], rgba[2::4] = bgra[2::4], bgra[0::4]
        levels.append((lw, lh, bytes(rgba)))
    fmt = choose(is_normal, min(levels[0][2][3::4]) == 255, mode)
    encoded = [encode(px, lw, lh, fmt) for lw, lh, px in levels]
    return header(w, h, mips, fmt, len(encoded[0])) + b"".join(encoded)


def _one(job: tuple[str, str, str]) -> tuple[str, int, int, str]:
    src, dst, mode = job
    data = Path(src).read_bytes()
    new = compress_bytes(data, Path(src).stem.endswith("_n"), mode)
    out = data if new is None else new
    if new is not None or src != dst:
        Path(dst).parent.mkdir(parents=True, exist_ok=True)
        temp = Path(dst + ".tmp")
        temp.write_bytes(out)
        os.replace(temp, dst)
    return src, len(data), len(out), textures.read_dds_info(out)["formato"]


def compress_folder(root: Path, mode: str = "bc7", out: Path | None = None, workers: int | None = None):
    """Comprime todos os .dds de ``root`` (no lugar, ou para ``out`` com a mesma árvore). Devolve a lista de
    (arquivo, bytes antes, bytes depois, formato). Um processo por textura: o codificador usa um núcleo só."""
    if mode not in MODES:
        raise ValueError(f"modo de compressão desconhecido: {mode} (use {', '.join(MODES)})")
    files = sorted(root.rglob("*.dds"))
    if mode == "nenhuma" or not files:
        return []
    jobs = [(str(p), str((out / p.relative_to(root)) if out else p), mode) for p in files]
    n = min(len(jobs), workers or max(1, min(12, (os.cpu_count() or 2) - 1)))
    if n <= 1:
        return [_one(j) for j in jobs]
    with ProcessPoolExecutor(n) as pool:
        return list(pool.map(_one, jobs))


def summary(results) -> str:
    before, after = sum(r[1] for r in results), sum(r[2] for r in results)
    if not before:
        return "nenhuma textura"
    kinds: dict[str, int] = {}
    for r in results:
        kinds[r[3]] = kinds.get(r[3], 0) + 1
    detail = ", ".join(f"{n} em {k}" for k, n in sorted(kinds.items()))
    return (f"{len(results)} texturas ({detail}): {before / 1048576:.1f} MB → {after / 1048576:.1f} MB "
            f"(-{100 * (1 - after / before):.0f}%), codificador {available()}")
