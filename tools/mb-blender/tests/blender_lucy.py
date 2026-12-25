"""A base "lucy" do Studio: rosto da referência já na tela, exportação e cena guardada que reabre editável. Não gera imagem:

    blender -b --python-exit-code 3 --python tests/blender_lucy.py
"""

import json
import sys
import tempfile
from pathlib import Path

import bpy

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from mb_blender import character as ch, ops  # noqa: E402


class Ex:
    allow_python = False


def run(op: str, **args):
    steps = ops.OPERATIONS[op].run(args, Ex())
    while True:
        try:
            next(steps)
        except StopIteration as e:
            print(f"MB_TESTE ok {op}", flush=True)
            return e.value


run("criar_corpo", nome="Lucy", base="lucy")
rig = ch.find_rig()
corpo = ch.owned(rig, "corpo")[0]
assert ch.state_of(rig)["rosto"], "a base lucy perdeu o rosto da referência"
assert "ref_w" in corpo.data.attributes, "o rosto não foi ajustado"
assert not ch.owned(rig, "sobrancelhas"), "sobrancelha em dobro (a da pele e a da malha)"

with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as pasta:
    glb, cena = Path(pasta) / "lucy.glb", Path(pasta) / "lucy.blend"
    run("exportar_glb", caminho=str(glb), rascunho=True, guardar=str(cena))
    dados = glb.read_bytes()
    doc = json.loads(dados[20:20 + int.from_bytes(dados[12:16], "little")])
    assert not any("eyebrow" in m["name"] for m in doc["materials"]), "sobrancelha de malha no arquivo do jogo"
    assert cena.stat().st_size > 100_000
    bpy.ops.wm.open_mainfile(filepath=str(cena))
    rig = ch.find_rig()
    assert ch.state_of(rig)["rosto"] and ch.owned(rig, "corpo"), "a cena guardada não reabre como personagem"
    run("ajustar_medidas", cintura=-0.2)          # reaberta, continua editável
print("MB_TESTE TUDO OK", flush=True)
