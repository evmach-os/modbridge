"""Localiza a instalação do Skyrim SE do usuário (só leitura).

Ordem: variável ``MB_SKYRIM_DIR``; registro do Windows (chave do instalador da
Bethesda); bibliotecas da Steam (``libraryfolders.vdf``); caminho padrão.
"""

from __future__ import annotations

import os
import re
from pathlib import Path

STEAM_APPID = 489830
_DEFAULT = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Skyrim Special Edition")

# Arquivos vanilla que o mb-avatar lê (nunca copiados para o repositório).
SKELETON_MALE = r"meshes\actors\character\character assets\skeleton.nif"
SKELETON_FEMALE = r"meshes\actors\character\character assets female\skeleton_female.nif"
SKELETON_BEAST = r"meshes\actors\character\character assets\skeletonbeast.nif"
BODY_PARTS = {
    "male": [r"meshes\actors\character\character assets\malebody_1.nif",
             r"meshes\actors\character\character assets\malehands_1.nif",
             r"meshes\actors\character\character assets\malefeet_1.nif"],
    "female": [r"meshes\actors\character\character assets\femalebody_1.nif",
               r"meshes\actors\character\character assets\femalehands_1.nif",
               r"meshes\actors\character\character assets\femalefeet_1.nif"],
}
MESH_ARCHIVES = ["Skyrim - Meshes0.bsa", "Skyrim - Meshes1.bsa"]


def _registry_path() -> Path | None:
    try:
        import winreg  # type: ignore
    except ImportError:
        return None
    for key in (r"SOFTWARE\WOW6432Node\Bethesda Softworks\Skyrim Special Edition",
                r"SOFTWARE\Bethesda Softworks\Skyrim Special Edition"):
        try:
            with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, key) as k:
                val, _ = winreg.QueryValueEx(k, "installed path")
                return Path(val)
        except OSError:
            continue
    return None


def _steam_libraries() -> list[Path]:
    roots = [Path(r"C:\Program Files (x86)\Steam")]
    libs: list[Path] = []
    for root in roots:
        vdf = root / "steamapps" / "libraryfolders.vdf"
        if not vdf.is_file():
            continue
        text = vdf.read_text(encoding="utf-8", errors="replace")
        for m in re.finditer(r'"path"\s+"([^"]+)"', text):
            libs.append(Path(m.group(1).replace("\\\\", "\\")))
    return libs


def find_game_dir() -> Path:
    candidates: list[Path] = []
    env = os.environ.get("MB_SKYRIM_DIR")
    if env:
        candidates.append(Path(env))
    reg = _registry_path()
    if reg:
        candidates.append(reg)
    for lib in _steam_libraries():
        candidates.append(lib / "steamapps" / "common" / "Skyrim Special Edition")
    candidates.append(_DEFAULT)
    for c in candidates:
        if (c / "SkyrimSE.exe").is_file() and (c / "Data").is_dir():
            return c
    raise FileNotFoundError(
        "Skyrim Special Edition não encontrado. Defina MB_SKYRIM_DIR com a pasta do jogo.")


def data_dir() -> Path:
    return find_game_dir() / "Data"
