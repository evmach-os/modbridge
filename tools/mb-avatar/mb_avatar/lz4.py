"""Descompressor LZ4 (formato de bloco e de quadro) em Python puro, só leitura.

O BSA v105 do Skyrim SE guarda cada arquivo comprimido como um *LZ4 frame*
(magic 0x184D2204). Aqui só descomprimimos; não há compressor.

Referência do formato: https://github.com/lz4/lz4/blob/dev/doc/lz4_Frame_format.md
e https://github.com/lz4/lz4/blob/dev/doc/lz4_Block_format.md
"""

from __future__ import annotations

import struct

FRAME_MAGIC = 0x184D2204
_SKIPPABLE_MASK = 0xFFFFFFF0
_SKIPPABLE_MAGIC = 0x184D2A50


class LZ4Error(ValueError):
    """Dados LZ4 inválidos ou truncados."""


def decompress_block(src: bytes | memoryview, out: bytearray, limit: int | None = None) -> None:
    """Decodifica um bloco LZ4 cru, acrescentando em ``out``.

    ``out`` pode já ter dados (blocos encadeados de um frame): as cópias de
    *match* podem apontar para trás, para dentro desses dados.
    """
    src = memoryview(src)
    n = len(src)
    i = 0
    while i < n:
        token = src[i]
        i += 1
        # Literais
        lit = token >> 4
        if lit == 15:
            while True:
                if i >= n:
                    raise LZ4Error("comprimento de literal truncado")
                b = src[i]
                i += 1
                lit += b
                if b != 255:
                    break
        if i + lit > n:
            raise LZ4Error("literais além do fim do bloco")
        out += src[i:i + lit]
        i += lit
        if i >= n:
            break  # a última sequência só tem literais
        # Match
        if i + 2 > n:
            raise LZ4Error("offset truncado")
        offset = src[i] | (src[i + 1] << 8)
        i += 2
        if offset == 0 or offset > len(out):
            raise LZ4Error(f"offset de match inválido ({offset})")
        mlen = token & 0x0F
        if mlen == 15:
            while True:
                if i >= n:
                    raise LZ4Error("comprimento de match truncado")
                b = src[i]
                i += 1
                mlen += b
                if b != 255:
                    break
        mlen += 4
        start = len(out) - offset
        if offset >= mlen:
            out += out[start:start + mlen]
        else:
            # Sobreposição: repete o padrão de ``offset`` bytes.
            pattern = bytes(out[start:])
            reps, rest = divmod(mlen, offset)
            out += pattern * reps + pattern[:rest]
        if limit is not None and len(out) > limit:
            raise LZ4Error("saída maior que o tamanho declarado")


def decompress_frame(data: bytes | memoryview, expected_size: int | None = None) -> bytes:
    """Descomprime um ou mais LZ4 frames concatenados."""
    data = memoryview(data)
    out = bytearray()
    pos = 0
    n = len(data)
    while pos < n:
        if pos + 4 > n:
            raise LZ4Error("magic truncado")
        (magic,) = struct.unpack_from("<I", data, pos)
        pos += 4
        if (magic & _SKIPPABLE_MASK) == _SKIPPABLE_MAGIC:
            (skip,) = struct.unpack_from("<I", data, pos)
            pos += 4 + skip
            continue
        if magic != FRAME_MAGIC:
            raise LZ4Error(f"magic LZ4 inesperado 0x{magic:08X}")
        flg = data[pos]
        bd = data[pos + 1]
        pos += 2
        if (flg >> 6) != 1:
            raise LZ4Error("versão de frame LZ4 não suportada")
        block_checksum = bool(flg & 0x10)
        content_size_flag = bool(flg & 0x08)
        content_checksum = bool(flg & 0x04)
        dict_id = bool(flg & 0x01)
        block_max = {4: 64 << 10, 5: 256 << 10, 6: 1 << 20, 7: 4 << 20}.get((bd >> 4) & 7)
        if block_max is None:
            raise LZ4Error("tamanho máximo de bloco inválido")
        if content_size_flag:
            pos += 8
        if dict_id:
            raise LZ4Error("dicionário LZ4 não suportado")
        pos += 1  # HC (checksum do descritor; não conferimos)
        while True:
            (bsize,) = struct.unpack_from("<I", data, pos)
            pos += 4
            if bsize == 0:
                break
            raw = bool(bsize & 0x80000000)
            bsize &= 0x7FFFFFFF
            if bsize > block_max or pos + bsize > n:
                raise LZ4Error("bloco LZ4 inválido")
            block = data[pos:pos + bsize]
            pos += bsize
            if raw:
                out += block
            else:
                # Blocos encadeados referenciam a saída anterior do mesmo frame,
                # o que funciona porque decodificamos direto em ``out``.
                decompress_block(block, out, None)
            if block_checksum:
                pos += 4
        if content_checksum:
            pos += 4
    if expected_size is not None and len(out) != expected_size:
        raise LZ4Error(f"tamanho descomprimido {len(out)} != esperado {expected_size}")
    return bytes(out)
