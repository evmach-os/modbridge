"""Gera os avatares de exemplo do pacote (nif + dds + trecho do ESP + prévia).

    python authoring/build_examples.py            # tudo
    python authoring/build_examples.py lucy kael  # só alguns
    python authoring/build_examples.py --out <pasta> [--sem-blender] [nomes...]

``--sem-blender`` reaproveita os .glb já gerados em models/cache/generated (só refaz a conversão).
Texturas em BC7 (``python -m pip install etcpak``; sem ele, o mb-avatar cai para BC1/BC3 e avisa).

Seed-san e Twist vêm de models/download.py (VRM, licença VRM Public License).
Lucy (vestido), Lucy (traje) e Kael são gerados aqui pelo Blender + MPFB2
(authoring/make_avatar.py); a Lucy com traje usa o mesmo corpo/rosto/cabelo.
Saída: modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/dist/avatar (ignorado pelo git), ou ``--out``.
"""

from __future__ import annotations

import os
import shutil
import subprocess
import sys
from pathlib import Path

TOOL = Path(__file__).resolve().parents[1]
CACHE = TOOL / "models" / "cache"
GEN = CACHE / "generated"

# nome: (modelo, sexo, FormID do ARMO, opções extras do build, [spec, roupa] do make_avatar)
# Os gerados no Blender: tronco com uma escala vertical só (não achata busto/peito), saia e abas nos ossos
# de saia vanilla (com <nome>.physics.json). O Kael mantém a pele de antes (brilho 20, especular 0,5).
_GEN_OPTS = ["--target-tris", "55000", "--own-weights", "hair", "--tronco-uniforme", "--texturas", "bc7", "--boca", "skin"]
# Materiais (brilho, especular; ver build.CLOTH_GLOSS para a comparação com o vanilla). Efetivo = especular
# x alfa do mapa normal (40/255 no tecido, 255 no friso com "friso"): tecido fosco ~0,02-0,05, friso com
# brilho leve, couro ~0,06, cabelo ~0,03 com a difusa clara escurecida (não estoura para branco ao sol).
_LUCY_HAIR = ["--material", "hair=10,0.2,0.92"]
# cabeça: 7,7 cabeças de altura e ombros de 2,1 cabeças pareciam cabeça pequena; assim fica perto de 7
_LUCY_CABECA = ["--cabeca", "1.12", "--espessura", "0.84", "--ombros", "0.74"]     # silhueta da referência do vestido
_LUCY_MATS = [*_LUCY_HAIR, "--material", "lucy_vestido=60,0.35,friso", "--material", "lucy_saia=60,0.35,friso",
              "--material", "lucy_luvas=30,0.2", "--material", "lucy_meia=30,0.12", "--material", "lucy_botas=40,0.35", "--material", "ornamento=60,0.8"]
_TRAJE_MATS = [*_LUCY_HAIR, "--material", "lucy_traje_luvas=30,0.25", "--material", "lucy_traje_botas=40,0.35",
               "--material", "lucy_traje=40,0.3,friso", "--material", "ornamento=60,0.8"]
_KAEL_MATS = ["--material", "hair=10,0.2,0.85", "--material", "kael_calca=20,0.15",
              "--material", "kael_camisa_colete=20,0.15,friso", "--material", "kael_casaco=40,0.4",
              "--material", "kael_botas=40,0.4", "--material", "kael_luvas=40,0.4", "--material", "kael_acessorios=50,0.6"]
# VRM (toon): pele e roupa branca com difusa ~200-245/255 estouravam ao sol e o rosto perdia os traços;
# mesmo acerto (especular baixo, difusa clara x0,82-0,88), sem mudar o estilo.
_SEED_MATS = ["--material", "body_=30,0.12,0.85", "--material", "huku_bake=20,0.15,0.85",
              "--material", "robo_face=20,0.2,0.85", "--material", "hair=10,0.2",
              "--material", "armgear_plastic=40,0.3,0.88", "--material", "_metal=60,0.6",
              "--material", "backpack_=40,0.3"]
_TWIST_MATS = ["--material", "_SKIN=30,0.12,0.85", "--material", "FaceMouth=30,0.12,0.88",
               "--material", "Tops_01=20,0.15,0.82", "--material", "_CLOTH=20,0.15",
               "--material", "_HAIR=10,0.2"]
EXAMPLES = {
    "seed_san": (CACHE / "Seed-san.vrm", "female", "0x820", ["--exclude", "robo_arm", "--exclude-bone", "robo_wire", *_SEED_MATS], None),
    "twist": (CACHE / "VRM1_Constraint_Twist_Sample.vrm", "female", "0x823", _TWIST_MATS, None),
    "lucy": (GEN / "lucy.glb", "female", "0x826",
             [*_GEN_OPTS, *_LUCY_MATS, *_LUCY_CABECA, "--own-weights", "saia", "--skirt", "saia=FBLR:saia"], ("lucy", "lucy")),
    "lucy_traje": (GEN / "lucy_traje.glb", "female", "0x82C", [*_GEN_OPTS, *_TRAJE_MATS, *_LUCY_CABECA], ("lucy", "lucy_traje")),
    "kael": (GEN / "kael.glb", "male", "0x829",
             [*_GEN_OPTS, *_KAEL_MATS, "--own-weights", "abas", "--skirt", "abas=BLR:abas", "--skin-gloss", "20",
              "--skin-specular", "0.5"], ("kael", "kael")),
}
DEFAULT_OUT = TOOL.parents[1].parent / "modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/dist/avatar"


def blender() -> str:
    exe = os.environ.get("BLENDER") or shutil.which("blender")
    if exe:
        return exe
    for p in sorted(Path(r"C:\Program Files\Blender Foundation").glob("Blender*/blender.exe"), reverse=True):
        return str(p)
    raise SystemExit("Blender não encontrado (defina BLENDER=caminho do blender.exe)")


def run(cmd: list[str]) -> None:
    print("$", " ".join(cmd), flush=True)
    subprocess.run(cmd, check=True, cwd=TOOL)


def main(argv: list[str]) -> None:
    out = DEFAULT_OUT
    if "--out" in argv:
        k = argv.index("--out")
        out = Path(argv[k + 1]).resolve()
        argv = argv[:k] + argv[k + 2:]
    no_blender = "--sem-blender" in argv
    names = [a for a in argv if a != "--sem-blender"] or list(EXAMPLES)
    # MB_BLENDER_THREADS: limite de núcleos do Blender (para gerar vários ao mesmo tempo sem travar o PC)
    threads = ["-t", os.environ["MB_BLENDER_THREADS"]] if os.environ.get("MB_BLENDER_THREADS") else []
    for name in names:
        model, sex, form_id, extra, gen = EXAMPLES[name]
        if gen and not (no_blender and model.is_file()):
            run([blender(), "-b", *threads, "--python", str(TOOL / "authoring" / "make_avatar.py"), "--",
                 "--spec", gen[0], "--outfit", gen[1], "--out", str(model)])
        elif not model.is_file():
            run([sys.executable, str(TOOL / "models" / "download.py")])
        run([sys.executable, "-m", "mb_avatar", "build", str(model), "--name", name, "--sex", sex,
             "--form-id", form_id, "--out", str(out), *extra])
        nif = out / "meshes" / "modbridge" / "avatar" / name / f"{name}.nif"
        run([sys.executable, "-m", "mb_avatar", "preview", str(nif), "--sex", sex, "--completo"])


if __name__ == "__main__":
    main(sys.argv[1:])
