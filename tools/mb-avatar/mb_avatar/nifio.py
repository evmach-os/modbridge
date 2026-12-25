"""E/S binária de baixo nível para NIF (leitor e escritor de primitivas)."""

from __future__ import annotations

import struct


class Reader:
    __slots__ = ("data", "pos")

    def __init__(self, data: bytes | memoryview, pos: int = 0):
        self.data = memoryview(data)
        self.pos = pos

    def _take(self, fmt: str):
        s = struct.Struct(fmt)
        v = s.unpack_from(self.data, self.pos)
        self.pos += s.size
        return v

    def u8(self) -> int: return self._take("<B")[0]
    def u16(self) -> int: return self._take("<H")[0]
    def u32(self) -> int: return self._take("<I")[0]
    def i32(self) -> int: return self._take("<i")[0]
    def u64(self) -> int: return self._take("<Q")[0]
    def f32(self) -> float: return self._take("<f")[0]
    def hf(self) -> float: return self._take("<e")[0]

    def many(self, fmt: str, n: int) -> tuple:
        if n == 0:
            return ()
        return self._take("<" + fmt * n if len(fmt) == 1 else "<" + fmt * n)

    def bytes(self, n: int) -> bytes:
        b = bytes(self.data[self.pos:self.pos + n])
        if len(b) != n:
            raise EOFError("fim inesperado do NIF")
        self.pos += n
        return b

    def vec3(self) -> tuple[float, float, float]: return self._take("<3f")
    def mat33(self) -> tuple[float, ...]: return self._take("<9f")

    def line(self) -> bytes:
        end = bytes(self.data[self.pos:self.pos + 256]).index(b"\n")
        s = self.bytes(end)
        self.pos += 1
        return s

    def sized_string(self) -> str:
        n = self.u32()
        return self.bytes(n).decode("cp1252")

    def export_string(self) -> str:
        n = self.u8()
        return self.bytes(n).rstrip(b"\x00").decode("cp1252")


class Writer:
    __slots__ = ("buf",)

    def __init__(self):
        self.buf = bytearray()

    def pack(self, fmt: str, *v) -> None:
        self.buf += struct.pack("<" + fmt, *v)

    def u8(self, v: int) -> None: self.pack("B", v)
    def u16(self, v: int) -> None: self.pack("H", v)
    def u32(self, v: int) -> None: self.pack("I", v)
    def i32(self, v: int) -> None: self.pack("i", v)
    def u64(self, v: int) -> None: self.pack("Q", v)
    def f32(self, v: float) -> None: self.pack("f", v)
    def vec3(self, v) -> None: self.pack("3f", *v)
    def mat33(self, m) -> None: self.pack("9f", *m)
    def raw(self, b: bytes) -> None: self.buf += b

    def sized_string(self, s: str) -> None:
        b = s.encode("cp1252")
        self.u32(len(b))
        self.buf += b

    def export_string(self, s: str) -> None:
        b = s.encode("cp1252") + b"\x00"
        self.u8(len(b))
        self.buf += b

    def getvalue(self) -> bytes:
        return bytes(self.buf)
