"""Viewport: contexto para os operadores, enquadramento animado e captura."""

from __future__ import annotations

import base64
import math
import os
import tempfile
from contextlib import nullcontext

import bpy
from mathutils import Euler, Quaternion, Vector


def find():
    """(janela, área, região) do primeiro viewport 3D, ou nulo sem janela."""
    wm = bpy.context.window_manager
    for window in (wm.windows if wm else ()):
        for area in window.screen.areas:
            if area.type == "VIEW_3D":
                region = next((r for r in area.regions if r.type == "WINDOW"), None)
                if region is not None:
                    return window, area, region
    return None


def context():
    """Os timers rodam sem janela no contexto; os operadores (desfazer, renderizar a tela) precisam dela."""
    target = find()
    if target is None:
        return nullcontext()
    window, area, region = target
    return bpy.context.temp_override(window=window, area=area, region=region)


def redraw() -> None:
    wm = bpy.context.window_manager
    for window in (wm.windows if wm else ()):
        for area in window.screen.areas:
            if area.type == "VIEW_3D":
                area.tag_redraw()


def setup() -> None:
    """Sombreamento com os materiais e perspectiva, para acompanhar."""
    target = find()
    if target is None:
        return
    space = target[1].spaces.active
    space.shading.type = "MATERIAL"
    space.region_3d.view_perspective = "PERSP"


SIDES = {"frente": 0, "tres_quartos": 35, "lado": 90, "costas": 180, "tres_quartos_costas": 145}


def move(center: Vector, size: float, side: str, pitch: float = 4.0, frames: int = 12):
    """Leva a vista até o alvo aos poucos."""
    target = find()
    if target is None:
        return
    r3d = target[1].spaces.active.region_3d
    r3d.view_perspective = "PERSP"
    p0, d0, q0 = r3d.view_location.copy(), r3d.view_distance, r3d.view_rotation.copy()
    q1: Quaternion = Euler((math.radians(90 - pitch), 0, math.radians(SIDES[side]))).to_quaternion()
    # Num viewport largo e baixo quem limita é a altura (lente padrão: a largura vista é 1,44 × a distância).
    region = target[2]
    d1 = max(0.2, size * max(1.9, 1.75 * region.width / max(1, region.height) / 1.44))
    for k in range(1, frames + 1):
        t = k / frames
        t = t * t * (3 - 2 * t)
        r3d.view_location = p0.lerp(center, t)
        r3d.view_distance = d0 + (d1 - d0) * t
        r3d.view_rotation = q0.slerp(q1, t)
        yield None


def capture(max_width: int = 900) -> dict:
    """Imagem do viewport como o usuário o vê, sem os overlays (JPEG em base64)."""
    target = find()
    if target is None:
        raise RuntimeError("sem viewport para capturar")
    _window, area, region = target
    scene, space = bpy.context.scene, area.spaces.active
    render, image = scene.render, scene.render.image_settings
    old = (render.filepath, render.resolution_x, render.resolution_y, render.resolution_percentage, image.file_format,
           image.quality, render.use_file_extension, space.overlay.show_overlays, space.show_gizmo)
    width = min(max_width, max(64, region.width))
    height = max(64, round(region.height * width / max(1, region.width)))
    handle, path = tempfile.mkstemp(suffix=".jpg", prefix="modbridge-")
    os.close(handle)
    try:
        render.resolution_x, render.resolution_y, render.resolution_percentage = width, height, 100
        image.file_format, image.quality, render.use_file_extension = "JPEG", 82, False
        render.filepath = path
        space.overlay.show_overlays = space.show_gizmo = False
        bpy.ops.render.opengl(write_still=True, view_context=True)
        with open(path, "rb") as f:
            data = f.read()
    finally:
        (render.filepath, render.resolution_x, render.resolution_y, render.resolution_percentage, image.file_format,
         image.quality, render.use_file_extension, space.overlay.show_overlays, space.show_gizmo) = old
        os.unlink(path)
    return {"jpeg": base64.b64encode(data).decode("ascii"), "largura": width, "altura": height}
