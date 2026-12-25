"""Executa os pedidos na thread principal do Blender, em pedaços pequenos.

Cada operação é um gerador: a cada ``yield`` o controle volta ao Blender, que redesenha a tela, e o texto do ``yield`` vai para o
Studio como andamento. No fim de cada operação entra um ponto de desfazer (o Ctrl+Z do próprio Blender).
"""

from __future__ import annotations

import queue
import threading
import time
import traceback

import bpy

from . import view

INTERVAL = 0.02


class OpError(Exception):
    """Erro esperado: a mensagem vai para o usuário. ``codigo`` deixa o Studio reagir (ex.: ``existe``)."""

    def __init__(self, message: str, codigo: str = "erro"):
        super().__init__(message)
        self.codigo = codigo


class Executor:
    def __init__(self, send, operations: dict):
        self._send = send
        self._operations = operations
        self._queue: queue.Queue = queue.Queue(maxsize=64)
        self._lock = threading.Lock()
        self._paused = False
        self._stop = False
        self._current = None          # (pedido, gerador)
        self.allow_python = False
        self.last = ""
        bpy.app.timers.register(self._tick, first_interval=INTERVAL, persistent=True)

    # ---- chamados pelas threads do servidor (não tocam em bpy)
    def request(self, message: dict) -> None:
        try:
            self._queue.put_nowait(message)
        except queue.Full:
            self._send({"id": message.get("id"), "ok": False, "codigo": "fila", "erro": "Há pedidos demais na fila do Blender."})

    def control(self, what: str) -> None:
        with self._lock:
            if what == "pausar":
                self._paused = True
            elif what == "continuar":
                self._paused = False
            elif what == "parar":
                self._stop, self._paused = True, False
        self._send({"evento": "controle", "estado": what})

    @property
    def paused(self) -> bool:
        return self._paused

    def shutdown(self) -> None:
        self.control("parar")
        if bpy.app.timers.is_registered(self._tick):
            bpy.app.timers.unregister(self._tick)
        self._finish_stop()

    # ---- thread principal
    def _tick(self) -> float:
        try:
            if self._stop:
                self._finish_stop()
            elif not self._paused:
                self._advance()
        except Exception:  # noqa: BLE001 — o timer não pode morrer
            traceback.print_exc()
        return INTERVAL if self._current else 0.05

    def _finish_stop(self) -> None:
        with self._lock:
            self._stop = False
        current, self._current = self._current, None
        if current is not None:
            message, steps = current
            with view.context():
                steps.close()
                self._undo_point(f"ModBridge: {message['op']} (interrompido)")
            self._send({"id": message["id"], "ok": False, "codigo": "parado", "erro": "Interrompido por você."})
        while True:
            try:
                message = self._queue.get_nowait()
            except queue.Empty:
                return
            self._send({"id": message["id"], "ok": False, "codigo": "parado", "erro": "Cancelado: você mandou parar."})

    def _advance(self) -> None:
        if self._current is None:
            try:
                message = self._queue.get_nowait()
            except queue.Empty:
                return
            operation = self._operations.get(message["op"])
            if operation is None:
                self._send({"id": message["id"], "ok": False, "codigo": "desconhecida", "erro": f"Operação desconhecida: {message['op']}"})
                return
            self._current = (message, operation.run(message["args"], self))
        message, steps = self._current
        started = time.perf_counter()
        try:
            with view.context():
                text = next(steps)
        except StopIteration as end:
            self._current = None
            operation = self._operations[message["op"]]
            if operation.undoable:
                with view.context():
                    self._undo_point(f"ModBridge: {operation.title}")
            self._send({"id": message["id"], "ok": True, "resultado": end.value or {}})
        except OpError as e:
            self._fail(message, e.codigo, str(e))
        except Exception as e:  # noqa: BLE001 — vira erro do pedido, o Blender segue
            traceback.print_exc()
            self._fail(message, "erro", f"{type(e).__name__}: {e}")
        else:
            if text:
                self.last = str(text)
                self._send({"evento": "passo", "id": message["id"], "texto": str(text),
                            "ms": round((time.perf_counter() - started) * 1000)})
        view.redraw()

    def _fail(self, message: dict, code: str, text: str) -> None:
        self._current = None
        # O que ficou pela metade também dá para desfazer.
        if self._operations[message["op"]].undoable and code != "recusado":
            with view.context():
                self._undo_point(f"ModBridge: {message['op']} (falhou)")
        self._send({"id": message["id"], "ok": False, "codigo": code, "erro": text})

    @staticmethod
    def _undo_point(text: str) -> None:
        try:
            bpy.ops.ed.undo_push(message=text)
        except RuntimeError:
            pass   # sem janela (segundo plano) não há desfazer
