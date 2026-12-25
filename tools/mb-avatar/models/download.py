"""Baixa os modelos de teste do mb-avatar para ``models/cache/`` (ignorado pelo git)
e confere o SHA-256. Fonte e licença de cada um: ``LICENSES.md``.

    python tools/mb-avatar/models/download.py
"""

from __future__ import annotations

import hashlib
import sys
import urllib.request
from pathlib import Path

CACHE = Path(__file__).resolve().parent / "cache"

# Fixados por hash: se o arquivo mudar na origem, o download falha (e a licença
# precisa ser conferida de novo).
MODELS = {
    "Seed-san.vrm": (
        "https://raw.githubusercontent.com/vrm-c/vrm-specification/master/samples/Seed-san/vrm/Seed-san.vrm",
        "624d0d554bc205bbdc33e22a68a2c3c20edebb3e573011ead8878a65e5329b23",
    ),
    "VRM1_Constraint_Twist_Sample.vrm": (
        "https://raw.githubusercontent.com/vrm-c/vrm-specification/master/samples/"
        "VRM1_Constraint_Twist_Sample/vrm/VRM1_Constraint_Twist_Sample.vrm",
        "12c2b97e95e700783a6a550dc0eee2d7880aeedccef9ae67bc4c5a2f0f2631a2",
    ),
}


def sha256(p: Path) -> str:
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def fetch(name: str) -> Path:
    url, digest = MODELS[name]
    dst = CACHE / name
    if dst.is_file() and sha256(dst) == digest:
        return dst
    CACHE.mkdir(parents=True, exist_ok=True)
    tmp = dst.with_suffix(dst.suffix + ".part")
    req = urllib.request.Request(url, headers={"User-Agent": "mb-avatar"})
    with urllib.request.urlopen(req, timeout=120) as r, open(tmp, "wb") as f:
        while chunk := r.read(1 << 20):
            f.write(chunk)
    got = sha256(tmp)
    if got != digest:
        tmp.unlink()
        raise RuntimeError(f"{name}: SHA-256 {got} != esperado {digest}")
    tmp.replace(dst)
    return dst


def main() -> int:
    for name in MODELS:
        p = fetch(name)
        print(f"ok {p}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
