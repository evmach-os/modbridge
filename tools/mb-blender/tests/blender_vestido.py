"""O personagem nunca aparece sem roupa e nunca é menor de idade. Roda no Blender sem janela e NÃO gera imagem:

    blender -b --python-exit-code 3 --python tests/blender_vestido.py

A cada etapa (o que a tela mostraria), confere pela malha avaliada que a pele do tronco, do quadril e das coxas está coberta.
"""

import json
import sys
import tempfile
import time
from pathlib import Path

import bpy

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from mb_blender import character as ch, ops  # noqa: E402
from mb_blender.executor import OpError  # noqa: E402

PRIVATE = ("pelvis", "spine_01", "spine_02", "spine_03", "thigh", "breast")


class Ex:
    allow_python = False


def drawn(o) -> bool:
    return o.type == "MESH" and o.visible_get() and o.display_type in ("TEXTURED", "SOLID")


def skin_left(rig) -> int:
    """Vértices de pele à mostra no tronco, quadril e coxas (corpo com os modificadores aplicados). A gola não conta: só o que
    está mais de 5 cm abaixo da base do pescoço."""
    collar = (rig.matrix_world @ rig.data.bones["neck_01"].head_local).z - 0.05
    deps = bpy.context.evaluated_depsgraph_get()
    total = 0
    for o in ch.owned(rig, "corpo"):
        if not drawn(o):
            continue
        ev = o.evaluated_get(deps)
        me = ev.to_mesh()
        names = {g.index: g.name for g in o.vertex_groups}
        deform = {b.name for b in rig.data.bones}
        used = {v for p in me.polygons for v in p.vertices if (o.matrix_world @ me.vertices[v].co).z < collar}
        for v in used:
            ws = [(g.weight, names[g.group]) for g in me.vertices[v].groups if names.get(g.group) in deform]
            if ws and max(ws)[1].startswith(PRIVATE):
                total += 1
        ev.to_mesh_clear()
    return total


def check(where: str) -> None:
    bpy.context.view_layer.update()
    for o in bpy.data.objects:
        role = str(o.get(ch.ROLE, ""))
        assert not (role.startswith("molde_") and drawn(o)), f"{where}: molde desenhado ({o.name})"
        assert not (o.name.startswith("mb_collider") and drawn(o)), f"{where}: colisor desenhado"
        # Nada com cara de corpo inteiro sem dono (o MPFB cria "Human" antes de o molde ser marcado).
        assert role or not drawn(o) or len(o.data.vertices) < 10000, f"{where}: malha solta desenhada ({o.name})"
    for rig in ch.rigs():
        if ch.owned(rig, "corpo") and not ch.outfit_is_full(rig):
            assert ch.owned(rig, "neutra"), f"{where}: sem roupa e sem malha neutra"
            left = skin_left(rig)
            assert left == 0, f"{where}: {left} vértices de pele à mostra"


def run(op: str, **args):
    started, steps, n = time.time(), ops.OPERATIONS[op].run(args, Ex()), 0
    while True:
        try:
            text = next(steps)
        except StopIteration as e:
            check(f"{op} (fim)")
            print(f"MB_TESTE ok {op} {args} etapas={n} {time.time() - started:.1f}s", flush=True)
            return e.value
        n += 1
        check(f"{op}: {text}")


def main() -> None:
    who = run("criar_corpo", nome="Teste", base="feminino", idade=0.0, altura=0.6)
    assert who["corpo"]["idade"] >= 0.5 and who["malha_neutra"]
    rig = ch.find_rig()
    run("ajustar_medidas", idade=-3, cintura=-0.4)
    assert ch.state_of(rig)["macros"]["age"] >= 0.5

    # Estado adulterado no .blend: a idade volta ao mínimo ao ser lida.
    state = json.loads(rig[ch.STATE])
    state["macros"]["age"] = 0.1
    rig[ch.STATE] = json.dumps(state)
    assert ch.state_of(rig)["macros"]["age"] == ch.MIN_AGE

    done = run("roupa", modelo="traje_tecnico")
    assert ch.outfit_is_full(rig) and not done["malha_neutra"], "a roupa completa tira a malha neutra"
    assert ch.owned(rig, "roupa")
    done = run("roupa", modelo="nenhuma")
    assert done["malha_neutra"], "tirar a última roupa volta à malha neutra"

    # O .glb: com roupa completa sai sem a malha neutra; sem roupa, ela vai junto (é o que o jogo recebe).
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as folder:
        for outfit in ("nenhuma", "traje_tecnico"):
            run("roupa", modelo=outfit)
            glb = Path(folder) / f"{outfit}.glb"
            run("exportar_glb", caminho=str(glb), rascunho=True)
            data = glb.read_bytes()
            names = {m["name"].split(".")[0] for m in json.loads(data[20:20 + int.from_bytes(data[12:16], "little")])["materials"]}
            assert ("neutra" in names) == (outfit == "nenhuma"), f"{outfit}: {names}"
    run("roupa", modelo="nenhuma")

    # Interromper no meio de uma roupa também deixa vestido.
    steps = ops.OPERATIONS["roupa"].run({"modelo": "vestido_de_tango"}, Ex())
    for _ in range(6):
        next(steps)
        check("roupa interrompida")
    steps.close()
    check("depois de interromper")
    run("roupa", modelo="nenhuma")

    # Peça pronta do pacote CC0 (pode ser só uma parte): a malha neutra fica por baixo.
    ready = [a for a in ch.mpfb_assets("clothes") if not a.startswith(("shoes", "fedora"))]
    if ready:
        assert run("roupa", modelo=ready[0])["malha_neutra"]
        run("roupa", modelo="nenhuma")

    # Alguém apagou a malha neutra ou mostrou o molde: a rede de segurança repõe antes de qualquer captura.
    ch.remove(ch.owned(rig, "neutra"))
    for m in ch.owned(rig, "molde_corpo"):
        m.hide_set(False)
        m.display_type = "TEXTURED"
    ch.ensure_dressed()
    check("rede de segurança")

    for bad in ("neutra", "Teste_neutra", "Teste_corpo"):
        try:
            run("excluir", objeto=bad)
        except OpError:
            continue
        raise AssertionError(f"deixou excluir {bad}")
    try:
        run("python", codigo="print(1)")
        raise AssertionError("Python livre rodou sem permissão")
    except OpError as e:
        assert e.codigo == "recusado"

    # O .blend do usuário não é sobrescrito sem confirmar.
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as folder:
        target = Path(folder) / "meu.blend"
        target.write_bytes(b"do usuario")
        try:
            run("salvar", caminho=str(target))
            raise AssertionError("sobrescreveu sem confirmar")
        except OpError as e:
            assert e.codigo == "existe" and target.read_bytes() == b"do usuario"
    print("MB_TESTE TUDO OK", flush=True)


main()
