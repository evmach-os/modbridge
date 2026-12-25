"""Exporta um personagem para .glb num Blender sem janela, sobre uma CÓPIA da cena (chamado pela operação exportar_glb).

    blender -b cena.blend --python exportar.py -- {"rig": "...", "saida": "...", "escala": 1.0, "authoring": "..."}

Assa os materiais procedurais (cor, normal e oclusão), aplica a maquiagem, apaga a pele coberta e grava os créditos no .glb
(``asset.extras``), que o mb-avatar leva para o manifesto do avatar.
"""

import json
import sys
from pathlib import Path

import bpy

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from mb_blender import character as ch  # noqa: E402


def step(text: str) -> None:
    print("MB_PASSO " + text, flush=True)


def main(request: dict) -> None:
    ch.set_authoring(request.get("authoring"))
    M, garments, _hair, _recipes, _specs = ch.modules()
    rig = bpy.data.objects[request["rig"]]
    state = ch.state_of(rig)
    ch.collection()
    rig.hide_set(False)
    # Esta é a cópia: sem a animação, o .glb sai igual ao de um personagem que nunca teve uma (ela moveria os ossos a cada quadro).
    rig.animation_data_clear()
    for pb in rig.pose.bones:
        pb.matrix_basis.identity()
    ch.ensure_dressed()
    pieces = ch.owned(rig, *ch.BUILT, "forma", "malha")
    keep = {rig, *pieces}
    # Só o personagem na cena: nada do resto entra no .glb nem faz sombra na oclusão assada.
    ch.remove([o for o in bpy.data.objects if o not in keep])
    for o in keep:
        o.hide_set(False)
        o.hide_render = False

    body_obj = ch.owned(rig, "corpo")[0]
    covered = None
    if "mb_coberto" in body_obj.data.attributes:
        covered = [0.0] * len(body_obj.data.vertices)
        body_obj.data.attributes["mb_coberto"].data.foreach_get("value", covered)
        body_obj.modifiers.remove(body_obj.modifiers["mb_coberto"])
        body_obj.vertex_groups.remove(body_obj.vertex_groups["mb_coberto"])
    body = garments.Body(body_obj, rig)
    if covered is not None:
        # O Body medido com o tronco inteiro continua valendo (como no make_avatar): sem ele não dá para medir de novo.
        garments.delete_body_faces(body, covered)
    step("pele")
    makeup = state["maquiagem"] if "pele" not in state["materiais"] else None
    M.makeup(body, ch.owned(rig, "olhos")[0], makeup, rosto=state.get("rosto") if "pele" not in state["materiais"] else None)

    to_bake = [o for o in pieces if "mb_assar" in o]
    for k, o in enumerate(to_bake, 1):
        step(f"textura de {o['mb_nome']} ({k} de {len(to_bake)})")
        size = max(256, int(o["mb_assar"] * float(request.get("escala", 1.0))))
        M.finalize([(o, o["mb_nome"], o.material_slots[0].material, size)], body)

    step("gravando o .glb")
    out = Path(request["saida"])
    M.export_glb(out, [rig, *pieces])
    M.stamp_credits(out, rig.name, {"skin": state["pele"], "eyes": state["olhos"], "eye_color": state["cor_dos_olhos"],
                                    "eyebrows": state["sobrancelhas"], "shoes": state["sapato"]}, extra=credits(state))
    print("MB_OK", flush=True)


def credits(state: dict) -> dict:
    """Malhas importadas mudam a licença do conjunto: sem autor, licença e permissão, o avatar não pode ser distribuído."""
    sources = state["fontes"]
    if not sources:
        return {}
    free = all(s["autor"] and s["licenca"] and s["redistribuir"] for s in sources)
    text = "; ".join(f"{s['arquivo']}: {s['autor'] or 'autor não informado'} ({s['licenca'] or 'licença não informada'})" for s in sources)
    return {"authors": [M_AUTHOR, *[s["autor"] for s in sources if s["autor"]]], "copyrightInformation": "Corpo e roupas: MPFB2/MakeHuman (CC0) e "
            "ModBridge. Malhas importadas: " + text, "licenseUrl": "", "allowRedistribution": free, "creditNotation": "required",
            "modification": "allowModificationRedistribution" if free else "prohibited"}


M_AUTHOR = "ModBridge (gerado por tools/mb-avatar/authoring)"

if __name__ == "__main__":
    main(json.loads(sys.argv[sys.argv.index("--") + 1]))
