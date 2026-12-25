"""Usado pelo Studio: ``blender --python iniciar.py`` liga o add-on só nesta execução (não mexe nas preferências)."""

import os
import sys
from pathlib import Path

import bpy

HERE = str(Path(__file__).resolve().parent)
INSTALLED = "bl_ext.user_default.mb_blender"
if INSTALLED in sys.modules:
    # O add-on também está instalado: sai nesta execução, para não haver dois painéis (vale o que veio com este Studio).
    import addon_utils
    addon_utils.disable(INSTALLED, default_set=False)
if HERE not in sys.path:
    sys.path.insert(0, HERE)
import mb_blender  # noqa: E402

# Sem a tela de boas-vindas por cima do viewport nesta abertura; a preferência do usuário volta em seguida.
_prefs = bpy.context.preferences.view
_splash = _prefs.show_splash
_prefs.show_splash = False


def _begin():
    _prefs.show_splash = _splash
    cube = bpy.context.scene.objects.get("Cube")
    if not bpy.data.filepath and cube is not None and cube.type == "MESH" and len(cube.data.vertices) == 8:
        cube.hide_set(True)     # o cubo da cena nova fica bem em cima do personagem (escondido, não apagado)
        with mb_blender.view.context():
            bpy.ops.ed.undo_push(message="ModBridge: cena nova")   # senão o primeiro Desfazer traria o cubo de volta
    invite = os.environ.pop(mb_blender.INVITE_ENV, None)
    try:
        mb_blender.start(Path(invite) if invite else mb_blender.default_invite())
    except Exception as e:  # noqa: BLE001
        print("ModBridge:", e)
    return None


if not hasattr(bpy.types, "MODBRIDGE_PT_painel"):
    mb_blender.register()
bpy.app.timers.register(_begin, first_interval=0.5)
