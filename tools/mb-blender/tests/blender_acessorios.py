"""Os acessórios encaixam em corpos de medidas diferentes: na altura certa, encostados e do tamanho da cabeça. Sem janela:

    blender -b --python-exit-code 3 --python tests/blender_acessorios.py [-- pasta]

Com uma pasta, grava uma imagem de cada peça (o personagem está sempre vestido).
"""

import sys
from pathlib import Path

import bpy
from mathutils import Vector

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from mb_blender import acessorios as ac, character as ch, ops  # noqa: E402
from mb_blender.executor import OpError  # noqa: E402


class Ex:
    allow_python = False


def run(op: str, **args):
    steps = ops.OPERATIONS[op].run(args, Ex())
    while True:
        try:
            next(steps)
        except StopIteration as e:
            bpy.context.view_layer.update()
            return e.value


def box(name):
    points = [v.co for v in bpy.data.objects[name].data.vertices]
    return Vector(min(p[i] for p in points) for i in range(3)), Vector(max(p[i] for p in points) for i in range(3))


def shot(out: Path | None, name: str, rig, close: bool) -> None:
    if out is None:
        return
    ch.ensure_dressed()
    scene = bpy.context.scene
    if scene.camera is None:
        scene.camera = bpy.data.objects.new("cam", bpy.data.cameras.new("cam"))
        scene.collection.objects.link(scene.camera)
        for at, power in (((-2, -3, 3), 500), ((2, -3, 2), 300)):
            light = bpy.data.objects.new("luz", bpy.data.lights.new("luz", "AREA"))
            light.data.energy, light.data.size, light.location = power, 2, at
            light.rotation_euler = (Vector((0, 0, 1.2)) - Vector(at)).to_track_quat("-Z", "Y").to_euler()
            scene.collection.objects.link(light)
    target = rig.data.bones["neck_01"].head_local.copy() if close else Vector((0, 0, 0.95))
    camera = scene.camera
    camera.location = target + (Vector((-0.55, -1.5, 0.15)) if close else Vector((-1.2, -3.6, 0.3)))
    camera.rotation_euler = (target - camera.location).to_track_quat("-Z", "Y").to_euler()
    scene.render.engine, scene.render.resolution_x, scene.render.resolution_y = "BLENDER_EEVEE", 420, 520
    scene.render.filepath = str(out / f"{name}.png")
    bpy.ops.render.render(write_still=True)


def main(out: Path | None) -> None:
    ch.remove(list(bpy.data.objects))      # o cubo da cena de fábrica
    for n, (base, measures) in enumerate((("feminino", {"altura": 0.8, "quadril": 0.6}), ("masculino", {"altura": 0.3, "musculos": 0.8}))):
        name = run("criar_corpo", nome=f"Teste{n}", base=base, **measures)["nome"]
        if n == 0:
            run("roupa", personagem=name, modelo="vestido_de_tango")
        rig = ch.find_rig(name)
        m = ac.Measured(rig)
        assert 1.4 < m.height < 2.2, f"altura medida errada: {m.height}"
        for kind in ac.ITEMS:
            o = run("acessorio", personagem=name, tipo=kind)["objeto"]
            lo, hi = box(o)
            gap = m.gap(bpy.data.objects[o].data)
            assert gap < (0.13 if kind == "aureola" else 0.05), f"{kind} solto: {gap:.3f} m"
            assert max(hi - lo) < (1.8 if kind == "cajado" else 1.1), f"{kind} grande demais: {hi - lo}"
            if kind in ("chapeu_de_bruxa", "cartola", "coroa"):
                assert lo.z < m.hi.z < hi.z, f"{kind} não assenta na cabeça"
                assert abs((lo.x + hi.x) / 2) < 0.02 and hi.x - lo.x < 3 * m.width, f"{kind} torto ou enorme"
            if kind == "oculos":
                assert lo.z < m.eyes < hi.z, "óculos fora dos olhos"
            if n == 0:
                shot(out, kind, rig, kind not in ("cinto", "espada", "adaga", "escudo", "cajado", "mochila"))
            run("excluir", objeto=o)

        o = run("acessorio", personagem=name, tipo="Adaga", onde="peito", cravada=True, sangue=True)["objeto"]
        lo, hi = box(o)
        chest, _ = m.point("peito")
        assert lo.y < chest.y - 0.12 and hi.y > chest.y + 0.05, "o cabo fica para fora e a ponta dentro"
        assert hi.y < m.back(0, chest.z).y, "a ponta não sai pelas costas"
        if n == 0:
            shot(out, "adaga_cravada", rig, True)
        run("excluir", objeto=o)

        r = run("criar_forma", personagem=name, tipo="cone", ponto="topo_da_cabeca", tamanho=[0.2, 0.2, 0.3])
        lo, hi = box(r["objeto"])
        assert abs(lo.z - m.hi.z) < 0.01 and "aviso" not in r, r
        run("excluir", objeto=r["objeto"])
        r = run("criar_forma", personagem=name, tipo="cubo", osso="cabeca", posicao=[0, 0, 0.9], tamanho=[0.1, 0.1, 0.1])
        assert "aviso" in r, "a forma solta no ar precisa avisar"
        run("excluir", objeto=r["objeto"])
        for wrong in (dict(tipo="cubo", ponto="peito", tamanho=[3, 3, 3]), dict(tipo="cubo", ponto="joelho")):
            try:
                run("criar_forma", personagem=name, **wrong)
            except OpError as e:
                print("MB_TESTE recusou", e)
            else:
                raise AssertionError(f"devia recusar {wrong}")
        print("MB_TESTE ok corpo", base, m.summary(), flush=True)
    print("MB_TESTE tudo ok")


args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
folder = Path(args[0]) if args else None
if folder:
    folder.mkdir(parents=True, exist_ok=True)
main(folder)
