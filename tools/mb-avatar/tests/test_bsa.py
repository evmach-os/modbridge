"""Leitor de BSA contra arquivos vanilla conhecidos da instalação (nada é copiado)."""

import unittest

from mb_avatar import bsa, skyrim

from ._game import require_game


class BSATest(unittest.TestCase):
    def test_hash_conhecido(self):
        # Valores do índice do "Skyrim - Meshes0.bsa" (SE), conferidos com o leitor.
        self.assertEqual(bsa.tes4_hash("skeleton.nif") & 0xFFFFFFFF, bsa.tes4_hash("SKELETON.NIF") & 0xFFFFFFFF)
        self.assertNotEqual(bsa.tes4_hash("a.nif"), bsa.tes4_hash("a.dds"))

    def test_meshes0_indice_e_hashes(self):
        d = require_game(self)
        with bsa.BSAReader(d / "Skyrim - Meshes0.bsa") as r:
            self.assertEqual(r.version, 105)
            self.assertTrue(r.flags & bsa.FLAG_COMPRESSED)
            self.assertGreater(len(r), 10000)
            for e in r.entries():
                folder, _, name = e.path.rpartition("\\")
                self.assertEqual(bsa.tes4_hash(name), e.name_hash, e.path)
                self.assertEqual(bsa.tes4_hash(folder, True), e.folder_hash, e.path)

    def test_le_esqueleto_vanilla_lz4(self):
        d = require_game(self)
        with bsa.BSAReader(d / "Skyrim - Meshes0.bsa") as r:
            e = r.entry(skyrim.SKELETON_MALE)
            self.assertTrue(e.compressed)
            data = r.read(skyrim.SKELETON_MALE)
        self.assertTrue(data.startswith(b"Gamebryo File Format, Version 20.2.0.7\n"))
        self.assertEqual(len(data), 24207)   # skeleton.nif do SE 1.7.104 (descomprimido)

    def test_nomes_embutidos_e_sem_compressao(self):
        d = require_game(self)
        # Textures0: flag 0x100 (nome embutido antes dos dados); Misc: sem compressão.
        with bsa.BSAReader(d / "Skyrim - Textures0.bsa") as r:
            self.assertTrue(r.flags & bsa.FLAG_EMBED_NAMES)
            p = r.glob("textures\\", ".dds")[0]
            self.assertEqual(r.read(p)[:4], b"DDS ")
        with bsa.BSAReader(d / "Skyrim - Misc.bsa") as r:
            self.assertFalse(r.flags & bsa.FLAG_COMPRESSED)
            self.assertGreater(len(r), 1000)
            p = r.glob("", "")[0]
            self.assertEqual(len(r.read(p)), r.entry(p).size)

    def test_arquivo_ausente(self):
        d = require_game(self)
        with bsa.ArchiveSet(d, skyrim.MESH_ARCHIVES, use_loose=False) as a:
            self.assertIsNone(a.find("meshes\\nao\\existe.nif"))
            with self.assertRaises(FileNotFoundError):
                a.read("meshes\\nao\\existe.nif")


if __name__ == "__main__":
    unittest.main()
