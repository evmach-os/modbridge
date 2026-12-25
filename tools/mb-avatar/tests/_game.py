"""Acesso à instalação do Skyrim SE nos testes (pulados se não houver jogo)."""

import functools
import unittest
from pathlib import Path

from mb_avatar import bsa, nif, skyrim
from mb_avatar.skeleton import Skeleton

MODELS = Path(__file__).resolve().parents[1] / "models" / "cache"


@functools.cache
def data_dir() -> Path | None:
    try:
        return skyrim.data_dir()
    except FileNotFoundError:
        return None


def require_game(test: unittest.TestCase) -> Path:
    d = data_dir()
    if d is None:
        test.skipTest("Skyrim SE não instalado (defina MB_SKYRIM_DIR)")
    return d


@functools.cache
def read_vanilla(path: str) -> bytes:
    with bsa.ArchiveSet(data_dir(), skyrim.MESH_ARCHIVES, use_loose=False) as a:
        return a.read(path)


@functools.cache
def skeleton(sex: str) -> Skeleton:
    p = skyrim.SKELETON_FEMALE if sex == "female" else skyrim.SKELETON_MALE
    return Skeleton.from_nif(nif.NifFile.parse(read_vanilla(p)))
