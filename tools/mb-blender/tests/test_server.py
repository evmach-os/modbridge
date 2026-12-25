"""Servidor do add-on, sem Blender: só 127.0.0.1, chave obrigatória, um cliente por vez."""

import importlib.util
import json
import socket
import time
import unittest
from pathlib import Path

spec = importlib.util.spec_from_file_location("mb_server", Path(__file__).resolve().parents[1] / "mb_blender" / "server.py")
server = importlib.util.module_from_spec(spec)
spec.loader.exec_module(server)
TOKEN = "k" * 64


class ServerTest(unittest.TestCase):
    def setUp(self):
        self.requests, self.controls, self.gone = [], [], []
        self.srv = server.Server(TOKEN, self.requests.append, self.controls.append, lambda: self.gone.append(1))
        self.addCleanup(self.srv.close)

    def connect(self, first):
        s = socket.create_connection(("127.0.0.1", self.srv.port), timeout=3)
        self.addCleanup(s.close)
        s.sendall(first if isinstance(first, bytes) else (json.dumps(first) + "\n").encode())
        return s, s.makefile("rb")

    @staticmethod
    def line(f):
        try:
            return f.readline()
        except OSError:
            return b""

    def wait(self, what):
        end = time.time() + 3
        while not what() and time.time() < end:
            time.sleep(0.01)
        self.assertTrue(what())

    def test_so_em_localhost(self):
        self.assertEqual(self.srv._sock.getsockname()[0], "127.0.0.1")

    def test_chave_curta_nao_sobe(self):
        for bad in ("", "abc", None):
            with self.assertRaises(ValueError):
                server.Server(bad, print, print)

    def test_pedido_e_controle_com_a_chave(self):
        s, f = self.connect({"token": TOKEN})
        self.assertTrue(json.loads(f.readline())["ok"])
        s.sendall(b'{"id": 7, "op": "estado", "args": {"a": 1}}\n{"controle": "pausar"}\n')
        self.wait(lambda: self.requests and self.controls)
        self.assertEqual(self.requests, [{"id": 7, "op": "estado", "args": {"a": 1}}])
        self.assertEqual(self.controls, ["pausar"])
        self.srv.send({"id": 7, "ok": True})
        self.assertEqual(json.loads(f.readline()), {"id": 7, "ok": True})
        s.shutdown(socket.SHUT_RDWR)
        self.wait(lambda: self.gone)

    def test_sem_chave_nada_passa(self):
        for first in ({"token": "x" * 64}, {"id": 1, "op": "python"}, b"GET / HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n", b"\xff\xfe\n"):
            _s, f = self.connect(first)
            self.assertEqual(self.line(f), b"")
        self.assertEqual(self.requests, [])

    def test_muitas_chaves_erradas_encerram(self):
        for _ in range(server.MAX_BAD_TOKENS):
            _s, f = self.connect({"token": "errada"})
            self.line(f)
        self.wait(lambda: self.srv.closed)

    def test_segundo_cliente_e_recusado(self):
        _a, fa = self.connect({"token": TOKEN})
        fa.readline()
        _b, fb = self.connect({"token": TOKEN})
        self.assertFalse(json.loads(fb.readline())["ok"])


if __name__ == "__main__":
    unittest.main()
