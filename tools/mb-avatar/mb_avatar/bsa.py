"""Leitor de BSA (Bethesda Softworks Archive) próprio, só leitura.

Suporta a versão 105 (Skyrim Special Edition), com compressão LZ4 frame, e a
104 (Skyrim de 2011, zlib) por conveniência. Nunca grava nada: o ModBridge não
redistribui arquivos da Bethesda; a ferramenta lê da instalação do usuário.

Formato (v105):

    cabeçalho (36 bytes)
        'BSA\\0', versão u32, offset u32 (=36), flags u32, nº pastas u32,
        nº arquivos u32, tamanho total dos nomes de pasta u32,
        tamanho total dos nomes de arquivo u32, tipos de arquivo u16, pad u16
    registros de pasta (24 bytes cada na v105, 16 na v104)
        hash u64, nº arquivos u32, [pad u32], offset u64 (u32 na v104)
    para cada pasta: [nome bzstring] + registros de arquivo (16 bytes)
        hash u64, tamanho u32 (bit 30 inverte a compressão), offset u32
    bloco de nomes de arquivo (strings terminadas em zero, na mesma ordem)
    dados: [bstring com o caminho, se a flag 0x100] [tamanho original u32, se
    comprimido] + dados (LZ4 frame na v105, zlib na v104)
"""

from __future__ import annotations

import os
import struct
import zlib
from dataclasses import dataclass
from pathlib import Path
from typing import BinaryIO, Iterator

from . import lz4

FLAG_DIR_NAMES = 0x001
FLAG_FILE_NAMES = 0x002
FLAG_COMPRESSED = 0x004
FLAG_EMBED_NAMES = 0x100

_SIZE_COMPRESS_TOGGLE = 0x40000000
_SIZE_MASK = 0x3FFFFFFF


class BSAError(ValueError):
    """Arquivo BSA inválido ou de versão não suportada."""


def normalize(path: str) -> str:
    """Caminho no formato do BSA: minúsculas e barra invertida."""
    return path.replace("/", "\\").lower().strip("\\")


def tes4_hash(name: str, is_folder: bool = False) -> int:
    """Hash de nome de arquivo/pasta do BSA (TES4/TES5).

    Serve para conferir o índice que lemos (os registros guardam o hash).
    """
    name = normalize(name)
    if is_folder:
        root, ext = name, ""
    else:
        root, ext = os.path.splitext(name)
    r = root.encode("cp1252", "replace")
    e = ext.encode("cp1252", "replace")
    h1 = 0
    if r:
        h1 = r[-1] | ((r[-2] if len(r) > 2 else 0) << 8) | (len(r) << 16) | (r[0] << 24)
    h1 += {b".kf": 0x80, b".nif": 0x8000, b".dds": 0x8080, b".wav": 0x80000000}.get(e, 0)
    h1 &= 0xFFFFFFFF
    h2 = 0
    for c in r[1:-2]:
        h2 = (h2 * 0x1003F + c) & 0xFFFFFFFF
    h3 = 0
    for c in e:
        h3 = (h3 * 0x1003F + c) & 0xFFFFFFFF
    h2 = (h2 + h3) & 0xFFFFFFFF
    return (h2 << 32) | h1


@dataclass(frozen=True)
class BSAEntry:
    path: str          # normalizado: "meshes\\actors\\...\\x.nif"
    name_hash: int
    folder_hash: int
    offset: int
    size: int          # tamanho no arquivo (inclui nome embutido e tamanho original)
    compressed: bool


class BSAReader:
    """Abre um ``.bsa`` e lê arquivos por caminho. Use como context manager."""

    def __init__(self, path: str | os.PathLike[str]):
        self.path = Path(path)
        self._fh: BinaryIO = open(self.path, "rb")
        try:
            self._read_index()
        except Exception:
            self._fh.close()
            raise

    # -- ciclo de vida -------------------------------------------------------
    def close(self) -> None:
        self._fh.close()

    def __enter__(self) -> "BSAReader":
        return self

    def __exit__(self, *exc: object) -> None:
        self.close()

    # -- índice --------------------------------------------------------------
    def _read_index(self) -> None:
        fh = self._fh
        head = fh.read(36)
        if len(head) < 36 or head[:4] != b"BSA\x00":
            raise BSAError(f"{self.path.name}: não é um BSA")
        (_, self.version, header_size, self.flags, folder_count, file_count,
         self.total_folder_name_len, self.total_file_name_len, self.file_flags, _) = struct.unpack(
            "<4sIIIIIIIHH", head)
        if self.version not in (104, 105):
            raise BSAError(f"{self.path.name}: versão BSA {self.version} não suportada (104/105)")
        if header_size != 36:
            raise BSAError("tamanho de cabeçalho inesperado")
        if not (self.flags & FLAG_DIR_NAMES and self.flags & FLAG_FILE_NAMES):
            raise BSAError("BSA sem nomes de pasta/arquivo não é suportado")

        rec = 24 if self.version == 105 else 16
        folders = []
        for _ in range(folder_count):
            raw = fh.read(rec)
            if self.version == 105:
                fhash, count, _pad, _off = struct.unpack("<QIIQ", raw)
            else:
                fhash, count, _off = struct.unpack("<QII", raw)
            folders.append((fhash, count))

        pending = []  # (folder, folder_hash, name_hash, size_raw, offset)
        for fhash, count in folders:
            (nlen,) = fh.read(1)
            folder = fh.read(nlen).rstrip(b"\x00").decode("cp1252")
            for _ in range(count):
                nh, size_raw, off = struct.unpack("<QII", fh.read(16))
                pending.append((folder, fhash, nh, size_raw, off))
        names = fh.read(self.total_file_name_len).split(b"\x00")
        if len(names) < len(pending):
            raise BSAError("bloco de nomes de arquivo truncado")
        if len(pending) != file_count:
            raise BSAError(f"nº de arquivos {len(pending)} != cabeçalho {file_count}")

        default_compressed = bool(self.flags & FLAG_COMPRESSED)
        self._entries: dict[str, BSAEntry] = {}
        for (folder, fhash, nh, size_raw, off), name in zip(pending, names):
            p = normalize(folder + "\\" + name.decode("cp1252"))
            comp = default_compressed ^ bool(size_raw & _SIZE_COMPRESS_TOGGLE)
            self._entries[p] = BSAEntry(p, nh, fhash, off, size_raw & _SIZE_MASK, comp)

    # -- consulta ------------------------------------------------------------
    def __contains__(self, path: str) -> bool:
        return normalize(path) in self._entries

    def __len__(self) -> int:
        return len(self._entries)

    def entries(self) -> Iterator[BSAEntry]:
        return iter(self._entries.values())

    def entry(self, path: str) -> BSAEntry:
        try:
            return self._entries[normalize(path)]
        except KeyError:
            raise FileNotFoundError(f"{path} não está em {self.path.name}") from None

    def glob(self, prefix: str = "", suffix: str = "") -> list[str]:
        prefix, suffix = normalize(prefix), suffix.lower()
        return sorted(p for p in self._entries if p.startswith(prefix) and p.endswith(suffix))

    def read(self, path: str) -> bytes:
        """Conteúdo descomprimido do arquivo."""
        e = self.entry(path)
        self._fh.seek(e.offset)
        data = self._fh.read(e.size)
        if len(data) != e.size:
            raise BSAError(f"{path}: dados truncados")
        pos = 0
        if self.flags & FLAG_EMBED_NAMES:
            pos = 1 + data[0]
        if not e.compressed:
            return data[pos:]
        (orig,) = struct.unpack_from("<I", data, pos)
        payload = memoryview(data)[pos + 4:]
        if self.version == 105:
            return lz4.decompress_frame(payload, orig)
        out = zlib.decompress(payload)
        if len(out) != orig:
            raise BSAError(f"{path}: tamanho zlib {len(out)} != {orig}")
        return out


class ArchiveSet:
    """Procura arquivos em vários BSAs (ordem = prioridade) e em ``Data\\`` solto.

    Arquivos soltos têm prioridade, como no jogo. Só leitura.
    """

    def __init__(self, data_dir: str | os.PathLike[str], archives: list[str] | None = None,
                 use_loose: bool = True):
        self.data_dir = Path(data_dir)
        names = archives or sorted(p.name for p in self.data_dir.glob("*.bsa"))
        self.readers = [BSAReader(self.data_dir / n) for n in names]
        self.use_loose = use_loose

    def close(self) -> None:
        for r in self.readers:
            r.close()

    def __enter__(self) -> "ArchiveSet":
        return self

    def __exit__(self, *exc: object) -> None:
        self.close()

    def find(self, path: str) -> str | None:
        """Onde o arquivo está: 'loose' ou o nome do BSA; None se não existir."""
        if self.use_loose and (self.data_dir / normalize(path)).is_file():
            return "loose"
        for r in reversed(self.readers):
            if path in r:
                return r.path.name
        return None

    def read(self, path: str) -> bytes:
        loose = self.data_dir / normalize(path)
        if self.use_loose and loose.is_file():
            return loose.read_bytes()
        for r in reversed(self.readers):
            if path in r:
                return r.read(path)
        raise FileNotFoundError(path)
