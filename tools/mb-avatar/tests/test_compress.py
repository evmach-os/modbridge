"""Compressão dos .dds: formato por tipo de mapa, mipmaps mantidos e imagem parecida com a original."""

import io
import unittest

from mb_avatar import compress, textures


@unittest.skipIf(textures.Image is None, "precisa do Pillow")
class CompressTest(unittest.TestCase):
    @staticmethod
    def dds(alpha=False, size=64, normal=False):
        img = textures.Image.new("RGBA", (size, size))
        img.putdata([(x * 255 // size, y * 255 // size, 128, (x * 4) % 256 if alpha else 255) for y in range(size) for x in range(size)])
        out = io.BytesIO()
        img.save(out, "PNG")
        return textures.convert(out.getvalue(), 1024, normal=normal), img

    def test_formato_mips_e_tamanho(self):
        for alpha, normal, mode in ((False, False, "bc7"), (True, False, "bc7"), (False, True, "bc1"), (False, False, "bc1")):
            data, _img = self.dds(alpha, normal=normal)
            out = compress.compress_bytes(data, normal, mode)
            before, info = textures.read_dds_info(data), textures.read_dds_info(out)
            self.assertTrue(info["size_ok"], info)
            self.assertEqual((info["width"], info["height"], info["mips"]), (64, 64, before["mips"]))
            self.assertEqual(info["formato"], compress.choose(normal, not alpha and not normal, mode))
            self.assertLess(len(out), len(data) / 3)

    def test_decodifica_parecido(self):
        for alpha in (False, True):
            data, img = self.dds(alpha)
            back = textures.Image.open(io.BytesIO(compress.compress_bytes(data, False))).convert("RGBA")
            diff = [abs(a - b) for a, b in zip(img.tobytes(), back.tobytes())]
            self.assertLess(sum(diff) / len(diff), 4.0)

    def test_nao_mexe_no_que_ja_esta_comprimido_ou_e_minusculo(self):
        data, _ = self.dds()
        self.assertIsNone(compress.compress_bytes(compress.compress_bytes(data, False), False))
        self.assertIsNone(compress.compress_bytes(textures.convert(None, 1024), False))

    def test_sem_etcpak_usa_o_pillow(self):
        old, compress.etcpak = compress.etcpak, None
        try:
            for alpha, fmt in ((False, "bc1"), (True, "bc3")):
                info = textures.read_dds_info(compress.compress_bytes(self.dds(alpha)[0], False))
                self.assertEqual((info["formato"], info["size_ok"]), (fmt, True))
        finally:
            compress.etcpak = old


if __name__ == "__main__":
    unittest.main()
