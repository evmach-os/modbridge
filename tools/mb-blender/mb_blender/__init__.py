"""ModBridge ao vivo: o ModBridge Studio comanda este Blender e você acompanha na tela.

O Studio deixa um convite (arquivo com a chave da sessão) e o add-on o usa UMA vez: aberto pelo Studio, conecta sozinho; num
Blender que já estava aberto, pelo botão "Conectar ao Studio" (barra lateral do viewport, N › ModBridge).
"""

from __future__ import annotations

import json
import os
import time
from pathlib import Path

import bpy

from . import executor, ops, server, view

INVITE_ENV = "MB_BLENDER_CONVITE"
INVITE_SECONDS = 15 * 60
IDLE_SECONDS = 60.0

_state: dict = {"server": None, "executor": None, "idle_since": None}


def default_invite() -> Path:
    home = os.environ.get("MODBRIDGE_HOME") or os.path.join(os.environ.get("LOCALAPPDATA", ""), "ModBridge")
    return Path(home) / "blender" / "convite.json"


def start(invite: Path) -> int:
    """Lê (e apaga) o convite, sobe o servidor e avisa a porta ao Studio."""
    try:
        data = json.loads(invite.read_text(encoding="utf-8"))
    except (OSError, ValueError) as e:
        raise RuntimeError("Nenhum convite do Studio: abra o painel Blender no ModBridge Studio e clique em Conectar.") from e
    invite.unlink(missing_ok=True)        # vale uma vez
    if time.time() - float(data.get("criado", 0)) > INVITE_SECONDS:
        raise RuntimeError("O convite do Studio venceu: clique em Conectar no Studio de novo.")
    stop()
    ops.set_authoring(data.get("authoring"))
    holder: dict = {}
    ex = executor.Executor(lambda m: holder["server"].send(m), ops.OPERATIONS)
    srv = server.Server(data["token"], ex.request, ex.control, on_disconnect=lambda: ex.control("parar"),
                        info={"blender": bpy.app.version_string, "pid": os.getpid()})
    holder["server"] = srv
    _state.update(server=srv, executor=ex, idle_since=time.monotonic())
    if not bpy.app.timers.is_registered(_watch):
        bpy.app.timers.register(_watch, first_interval=2.0, persistent=True)
    ready = Path(data["pronto"])
    temp = ready.with_suffix(".tmp")
    temp.write_text(json.dumps({"porta": srv.port, "pid": os.getpid(), "blender": bpy.app.version_string}), encoding="utf-8")
    os.replace(temp, ready)
    view.setup()
    return srv.port


def stop() -> None:
    ex, srv = _state["executor"], _state["server"]
    _state.update(server=None, executor=None)
    if ex is not None:
        ex.shutdown()
    if srv is not None:
        srv.close()


def _watch() -> float | None:
    """Studio fechado: depois de um minuto sem cliente o servidor se encerra."""
    srv = _state["server"]
    if srv is None:
        return None
    if srv.connected:
        _state["idle_since"] = time.monotonic()
    elif srv.closed or time.monotonic() - _state["idle_since"] > IDLE_SECONDS:
        stop()
        view.redraw()
        return None
    return 2.0


class MODBRIDGE_OT_conectar(bpy.types.Operator):
    bl_idname = "modbridge.conectar"
    bl_label = "Conectar ao Studio"
    bl_description = "Usa o convite deixado pelo ModBridge Studio (só nesta máquina)"

    def execute(self, _context):
        try:
            start(default_invite())
        except (RuntimeError, ValueError, KeyError, OSError) as e:
            self.report({"ERROR"}, str(e))
            return {"CANCELLED"}
        return {"FINISHED"}


class MODBRIDGE_OT_controle(bpy.types.Operator):
    bl_idname = "modbridge.controle"
    bl_label = "Controle"
    acao: bpy.props.StringProperty()

    def execute(self, _context):
        if self.acao == "desconectar":
            stop()
        elif _state["executor"] is not None:
            _state["executor"].control(self.acao)
        return {"FINISHED"}


class MODBRIDGE_PT_painel(bpy.types.Panel):
    bl_label = "ModBridge ao vivo"
    bl_idname = "MODBRIDGE_PT_painel"
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = "ModBridge"

    def draw(self, _context):
        srv, ex = _state["server"], _state["executor"]
        col = self.layout.column()
        if srv is None:
            col.label(text="Desconectado", icon="UNLINKED")
            col.operator("modbridge.conectar", icon="LINKED")
            return
        col.label(text="Conectado ao Studio" if srv.connected else "Esperando o Studio…", icon="LINKED")
        if ex.last:
            col.label(text=ex.last[:60])
        row = col.row(align=True)
        row.operator("modbridge.controle", text="Continuar" if ex.paused else "Pausar").acao = "continuar" if ex.paused else "pausar"
        row.operator("modbridge.controle", text="Parar").acao = "parar"
        col.operator("modbridge.controle", text="Desconectar").acao = "desconectar"


_CLASSES = (MODBRIDGE_OT_conectar, MODBRIDGE_OT_controle, MODBRIDGE_PT_painel)


def register():
    for c in _CLASSES:
        bpy.utils.register_class(c)


def unregister():
    stop()
    for c in reversed(_CLASSES):
        bpy.utils.unregister_class(c)
