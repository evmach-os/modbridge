"""O rosto por referência (authoring/face.py) no Blender sem janela; não gera imagem:

    blender -b --python-exit-code 3 --python tests/blender_rosto.py
"""

import sys
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "authoring"))
import face  # noqa: E402
import make_avatar as M  # noqa: E402
import specs  # noqa: E402

spec = specs.SPECS["lucy"]
op = spec["rosto"]
M.clear_scene()
h, rig, parts = M.make_human(spec, "lucy")
M.apply_masks(h)
pts = lambda o: np.array([o.matrix_world @ v.co for v in o.data.vertices])
antes = pts(h)
face.fit(h, parts, op)
depois = pts(h)

olhos = pts(parts["eyes"])
for lado in (1, -1):
    c, raio = face._esfera(olhos[olhos[:, 0] * lado > 0])
    assert abs(c[0] * lado - op["iris_x"] * op["escala"]) < 0.0005, "olho fora do lugar da referência"
    # nenhuma pálpebra dentro do olho (a córnea sai um pouco da esfera)
    perto = depois[np.linalg.norm(depois - c, axis=1) < raio * 1.05]
    na_frente = perto[perto[:, 1] < c[1] - raio * 0.5]
    assert len(na_frente) and np.linalg.norm(na_frente - c, axis=1).min() > raio * 0.96, "pálpebra entrou no olho"

olho_z = olhos[:, 2].mean()
corpo = antes[:, 2] < olho_z - 0.17
assert np.abs(depois[corpo] - antes[corpo]).max() < 1e-5, "o ajuste do rosto mexeu no corpo"
esq, dirt = depois[:, 0].max(), -depois[:, 0].min()
assert abs(esq - dirt) < 0.001, "rosto torto"

w = np.empty(len(depois), np.float32)
h.data.attributes["ref_w"].data.foreach_get("value", w)
assert w.max() > 0.95 and w[corpo].max() == 0.0, "a pele da referência saiu do rosto"
ganho, _liso = face.tone(h, M.find_image(h.material_slots[0].material), face.reference(op), op)
assert all(0.6 < g < 1.8 for g in ganho), f"tom do corpo longe do rosto: {ganho}"
M.face_skin(h, op)
assert h.material_slots[0].material.name.startswith("skin")
print("TUDO OK")
