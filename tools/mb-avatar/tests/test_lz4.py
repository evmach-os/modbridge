"""LZ4: blocos e frames montados à mão (sem depender de um compressor)."""

import struct
import unittest

from mb_avatar import lz4


def frame(*blocks: bytes, raw: tuple[int, ...] = ()) -> bytes:
    # FLG: versão 01, blocos independentes; BD: máx. 64 KB; HC qualquer (não conferimos).
    out = struct.pack("<I", lz4.FRAME_MAGIC) + bytes([0x60, 0x40, 0x00])
    for k, b in enumerate(blocks):
        size = len(b) | (0x80000000 if k in raw else 0)
        out += struct.pack("<I", size) + b
    return out + struct.pack("<I", 0)


class LZ4Test(unittest.TestCase):
    def test_match_com_sobreposicao(self):
        # "abc" + match(offset 3, len 9) + "x"
        blk = bytes([0x35]) + b"abc" + struct.pack("<H", 3) + bytes([0x10]) + b"x"
        out = bytearray()
        lz4.decompress_block(blk, out)
        self.assertEqual(bytes(out), b"abcabcabcabcx")

    def test_literal_longo(self):
        lit = bytes(range(40))  # 40 literais: 15 + 25
        blk = bytes([0xF0, 25]) + lit
        out = bytearray()
        lz4.decompress_block(blk, out)
        self.assertEqual(bytes(out), lit)

    def test_match_longo(self):
        # "a" + match(offset 1, len 4+15+255+1=275)
        blk = bytes([0x1F]) + b"a" + struct.pack("<H", 1) + bytes([255, 1]) + bytes([0x10]) + b"!"
        out = bytearray()
        lz4.decompress_block(blk, out)
        self.assertEqual(bytes(out), b"a" * 276 + b"!")

    def test_frame_com_bloco_cru_e_comprimido(self):
        blk = bytes([0x35]) + b"abc" + struct.pack("<H", 3) + bytes([0x10]) + b"x"
        data = frame(b"RAW!", blk, raw=(0,))
        self.assertEqual(lz4.decompress_frame(data, 17), b"RAW!abcabcabcabcx")

    def test_offset_invalido(self):
        blk = bytes([0x10]) + b"a" + struct.pack("<H", 5) + bytes([0x00])
        with self.assertRaises(lz4.LZ4Error):
            lz4.decompress_block(blk, bytearray())

    def test_tamanho_errado(self):
        with self.assertRaises(lz4.LZ4Error):
            lz4.decompress_frame(frame(b"abcd", raw=(0,)), 5)


if __name__ == "__main__":
    unittest.main()
