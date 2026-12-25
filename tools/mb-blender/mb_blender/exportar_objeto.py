"""Exporta objetos soltos para .glb num Blender sem janela, sobre uma CÓPIA da cena (chamado pela operação exportar_objeto).

    blender -b cena.blend --python exportar_objeto.py -- {"objetos": ["..."], "saida": "...", "textura": 1024, "authoring": "..."}

Com "inteiro", uma malha pesada sai também sem redução nesse arquivo, para o motor-llm otimizar.

Os objetos (com os filhos) viram uma malha só, com modificadores aplicados. Material que o glTF entende (cor ou imagem direto
no Principled) vai como está; qualquer outro (nós procedurais, cor por vértice) é assado numa textura.
"""

import json
import math
import sys
from pathlib import Path

import bpy

GEOMETRY = {"MESH", "CURVE", "SURFACE", "FONT", "META"}
MAX_TRIANGLES = 30000
HEAVY = 10000      # daqui para cima vale a pena otimizar


def step(text: str) -> None:
    print("MB_PASSO " + text, flush=True)


def principled(mat):
    nodes = [n for n in mat.node_tree.nodes if n.type == "BSDF_PRINCIPLED"] if mat and mat.node_tree else []
    return nodes[0] if len(nodes) == 1 else None


def direct(mat) -> bool:
    """O exportador glTF leva este material sem assar?"""
    bsdf = principled(mat)
    if bsdf is None:
        return False
    if any(n.type.startswith(("MIX_SHADER", "ADD_SHADER", "EMISSION", "GROUP")) for n in mat.node_tree.nodes):
        return False
    color, normal = bsdf.inputs["Base Color"], bsdf.inputs["Normal"]
    if color.is_linked and (color.links[0].from_node.type != "TEX_IMAGE" or color.links[0].from_node.image is None
                            or color.links[0].from_node.inputs["Vector"].is_linked):
        return False
    if normal.is_linked:
        n = normal.links[0].from_node
        return n.type == "NORMAL_MAP" and n.inputs["Color"].is_linked and n.inputs["Color"].links[0].from_node.type == "TEX_IMAGE"
    return True


def simple_material(name, image=None, roughness=0.6, normal_image=None):
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    nt, bsdf = m.node_tree, principled(m)
    bsdf.inputs["Roughness"].default_value = roughness
    tex = nt.nodes.new("ShaderNodeTexImage")
    tex.image = image
    nt.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    if normal_image is not None:
        ntex, nm = nt.nodes.new("ShaderNodeTexImage"), nt.nodes.new("ShaderNodeNormalMap")
        ntex.image = normal_image
        nt.links.new(ntex.outputs["Color"], nm.inputs["Color"])
        nt.links.new(nm.outputs["Normal"], bsdf.inputs["Normal"])
    return m


def gather(names) -> list:
    found, queue = [], [bpy.data.objects[n] for n in names]
    while queue:
        o = queue.pop()
        if o not in found:
            found.append(o)
            queue += o.children
    return [o for o in found if o.type in GEOMETRY and not (o.hide_render and o.name not in names)]


def join(sources):
    """Uma malha nova, no mundo, com os modificadores aplicados; os originais saem da cópia."""
    deps, parts = bpy.context.evaluated_depsgraph_get(), []
    for o in sources:
        mesh = bpy.data.meshes.new_from_object(o.evaluated_get(deps), preserve_all_data_layers=True, depsgraph=deps)
        mesh.transform(o.matrix_world)
        if o.matrix_world.determinant() < 0:
            mesh.flip_normals()
        if not len(mesh.polygons):
            continue
        # o join casa as camadas de UV pelo nome
        if mesh.uv_layers.active:
            mesh.uv_layers.active.name = "UVMap"
        if not mesh.materials:
            mesh.materials.append(bpy.data.materials.get("mb_padrao") or bpy.data.materials.new("mb_padrao"))
            mesh.materials[0].use_nodes = True
        parts.append(bpy.data.objects.new("parte", mesh))
    for o in list(bpy.data.objects):
        if o not in parts:
            bpy.data.objects.remove(o)
    if not parts:
        raise SystemExit("O objeto não tem faces.")
    for o in parts:
        bpy.context.scene.collection.objects.link(o)
        o.select_set(True)
    bpy.context.view_layer.objects.active = parts[0]
    if len(parts) > 1:
        bpy.ops.object.join()
    return bpy.context.view_layer.objects.active


def export(obj, path: str) -> None:
    obj.select_set(True)
    bpy.ops.export_scene.gltf(filepath=path, export_format="GLB", use_selection=True, export_yup=True,
                              export_animations=False, export_skins=False, export_morph=False, export_vertex_color="NONE")


def main(request: dict) -> None:
    step("juntando as partes")
    if bpy.context.object and bpy.context.object.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    obj = join(gather(request["objetos"]))
    obj.name = "objeto"
    triangles = sum(len(p.vertices) - 2 for p in obj.data.polygons)
    if triangles > HEAVY and request.get("inteiro") and all(direct(s.material) for s in obj.material_slots):
        step(f"guardando a malha inteira ({triangles} triângulos)")
        export(obj, request["inteiro"])
    if triangles > MAX_TRIANGLES:
        step(f"reduzindo a malha ({triangles} triângulos)")
        mod = obj.modifiers.new("reduzir", "DECIMATE")
        mod.ratio = MAX_TRIANGLES / triangles
        bpy.ops.object.modifier_apply(modifier=mod.name)

    if not all(direct(s.material) for s in obj.material_slots):
        step("assando as texturas")
        sys.path.insert(0, request["authoring"])
        import shaders
        for slot in obj.material_slots:
            if slot.material is None:
                slot.material = bpy.data.materials.new("mb_padrao")
            slot.material.use_nodes = True
            for n in slot.material.node_tree.nodes:
                if n.type == "BSDF_PRINCIPLED":     # a cor de um metal, assada como difusa, sairia preta
                    for link in list(n.inputs["Metallic"].links):
                        slot.material.node_tree.links.remove(link)
                    n.inputs["Metallic"].default_value = 0.0
        # Um UV novo para assar; as imagens que já existem continuam lendo o antigo.
        uvs = obj.data.uv_layers
        old = uvs.active.name if uvs.active else None
        uvs.new(name="mb_assar")
        uvs.active = uvs["mb_assar"]
        if old:
            uvs[old].active_render = True
        bpy.ops.object.mode_set(mode="EDIT")
        bpy.ops.mesh.select_all(action="SELECT")
        bpy.ops.uv.smart_project(angle_limit=math.radians(60), island_margin=0.004, scale_to_bounds=False)
        bpy.ops.object.mode_set(mode="OBJECT")
        shaders.bake_object(obj, "objeto", int(request.get("textura", 1024)), ao_strength=0.4, ao_samples=16, simple_material=simple_material)
        for name in [u.name for u in obj.data.uv_layers if u.name != "mb_assar"]:
            obj.data.uv_layers.remove(obj.data.uv_layers[name])
        obj.data.uv_layers["mb_assar"].active_render = True

    step("gravando o .glb")
    export(obj, request["saida"])
    print("MB_OK", flush=True)


if __name__ == "__main__":
    main(json.loads(sys.argv[sys.argv.index("--") + 1]))
