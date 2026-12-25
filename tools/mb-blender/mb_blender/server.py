"""Servidor local do add-on (sem ``bpy``: roda em threads próprias e só repassa pedidos).

- Escuta SÓ em 127.0.0.1, numa porta livre escolhida pelo Windows.
- A primeira linha do cliente tem de ser ``{"token": "..."}`` com a chave da sessão, gerada pelo Studio. Chave errada fecha a
  conexão; depois de algumas tentativas o servidor se encerra.
- Um cliente por vez. Mensagens são JSON, uma por linha:
    → {"id": 1, "op": "criar_corpo", "args": {...}}      pedido (vai para a fila da thread principal)
    → {"controle": "pausar" | "continuar" | "parar"}      vale na hora, mesmo com um pedido em andamento
    ← {"evento": "passo", "id": 1, "texto": "..."}        andamento
    ← {"id": 1, "ok": true, "resultado": {...}}  ou  {"id": 1, "ok": false, "codigo": "...", "erro": "..."}
"""

from __future__ import annotations

import hmac
import json
import socket
import threading

PROTOCOL = 1
MAX_LINE = 4 * 1024 * 1024
MAX_BAD_TOKENS = 5
AUTH_SECONDS = 5.0
MIN_TOKEN = 32


class Server:
    def __init__(self, token: str, on_request, on_control, on_disconnect=lambda: None, info: dict | None = None):
        if not isinstance(token, str) or len(token) < MIN_TOKEN:
            raise ValueError("chave da sessão ausente ou curta demais")
        self._token = token.encode("utf-8")
        self._on_request, self._on_control, self._on_disconnect = on_request, on_control, on_disconnect
        self._info = info or {}
        self._client: socket.socket | None = None
        self._send_lock = threading.Lock()
        self._bad = 0
        self.closed = False
        self._sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        # Windows: ninguém mais pode escutar na mesma porta.
        if hasattr(socket, "SO_EXCLUSIVEADDRUSE"):
            self._sock.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
        self._sock.bind(("127.0.0.1", 0))
        self._sock.listen(4)
        self.port = self._sock.getsockname()[1]
        threading.Thread(target=self._accept, name="modbridge-servidor", daemon=True).start()

    @property
    def connected(self) -> bool:
        return self._client is not None

    def close(self) -> None:
        self.closed = True
        for s in (self._sock, self._client):
            if s is not None:
                try:
                    s.close()
                except OSError:
                    pass

    def send(self, message: dict) -> None:
        data = (json.dumps(message, ensure_ascii=False) + "\n").encode("utf-8")
        with self._send_lock:
            client = self._client
            if client is None:
                return
            try:
                client.sendall(data)
            except OSError:
                pass   # o leitor percebe a queda e limpa

    def _accept(self) -> None:
        while not self.closed:
            try:
                conn, _addr = self._sock.accept()
            except OSError:
                return
            threading.Thread(target=self._serve, args=(conn,), name="modbridge-cliente", daemon=True).start()

    def _authenticate(self, conn: socket.socket, reader) -> bool:
        conn.settimeout(AUTH_SECONDS)
        try:
            hello = json.loads(reader.readline(4096) or b"null")
            given = hello.get("token") if isinstance(hello, dict) else None
        except (OSError, ValueError):
            given = None
        if isinstance(given, str) and hmac.compare_digest(given.encode("utf-8"), self._token):
            conn.settimeout(None)
            return True
        self._bad += 1
        if self._bad >= MAX_BAD_TOKENS:
            self.close()
        return False

    def _serve(self, conn: socket.socket) -> None:
        reader = conn.makefile("rb")
        mine = False
        try:
            if not self._authenticate(conn, reader):
                return
            with self._send_lock:
                if self._client is None:
                    self._client, mine = conn, True
            if not mine:
                conn.sendall(b'{"ok": false, "erro": "ja ha um Studio conectado"}\n')
                return
            self.send({"ok": True, "protocolo": PROTOCOL, **self._info})
            while True:
                line = reader.readline(MAX_LINE + 1)
                if not line or len(line) > MAX_LINE:
                    return
                try:
                    message = json.loads(line)
                except ValueError:
                    return
                self._dispatch(message)
        except OSError:
            pass
        finally:
            if mine:
                with self._send_lock:
                    self._client = None
                self._on_disconnect()
            try:
                conn.close()
            except OSError:
                pass

    def _dispatch(self, message) -> None:
        if not isinstance(message, dict):
            return
        if isinstance(message.get("controle"), str):
            self._on_control(message["controle"])
        elif isinstance(message.get("op"), str):
            args = message.get("args")
            self._on_request({"id": message.get("id"), "op": message["op"], "args": args if isinstance(args, dict) else {}})
