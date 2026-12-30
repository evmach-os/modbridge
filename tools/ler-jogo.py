"""Lê o executável de um jogo no disco, sem abri-lo e sem mudar nada: acha classes, textos, funções e quem chama cada uma.

Só para executáveis de 64 bits do Windows. O método está em docs/DESCOBRIR-O-JOGO.md.

    python -m pip install capstone            (só para "funcao")
    python tools/ler-jogo.py JOGO.exe classes Throw
    python tools/ler-jogo.py JOGO.exe textos  Throw
    python tools/ler-jogo.py JOGO.exe funcao  5fb0c0
    python tools/ler-jogo.py JOGO.exe chamam  5fb0c0
    python tools/ler-jogo.py JOGO.exe usam    289fc10

Todo endereço, na entrada e na saída, conta a partir do começo do executável (RVA), em hexadecimal.
"""

import argparse
import bisect
import re
import struct
import sys


class Exe:
    def __init__(self, path):
        with open(path, "rb") as f:
            self.b = f.read()
        pe = self.u32(0x3C)
        if self.b[:2] != b"MZ" or self.b[pe : pe + 4] != b"PE\0\0":
            sys.exit("isto não é um executável do Windows")
        if struct.unpack_from("<H", self.b, pe + 24)[0] != 0x20B:
            sys.exit("este executável não é de 64 bits")
        count, optional = struct.unpack_from("<H12xH", self.b, pe + 6)
        self.base = struct.unpack_from("<Q", self.b, pe + 48)[0]
        first = pe + 24 + optional
        # (nome, tamanho na memória, RVA, tamanho no arquivo, onde no arquivo)
        self.sections = [struct.unpack_from("<8sIIII", self.b, first + i * 40) for i in range(count)]
        # A tabela de exceções diz onde cada função começa e acaba.
        table, size = struct.unpack_from("<II", self.b, pe + 24 + 112 + 3 * 8)
        rows = self.read(table, size)
        rows = struct.iter_unpack("<III", rows[: len(rows) // 12 * 12])
        self.functions = sorted((a, z) for a, z, _ in rows if a)
        self.starts = [a for a, _ in self.functions]

    def u32(self, at):
        return struct.unpack_from("<I", self.b, at)[0]

    def read(self, rva, size):
        for _, _, start, raw, at in self.sections:
            if start <= rva < start + raw:
                return self.b[at + rva - start : at + min(rva - start + size, raw)]
        return b""

    def rva(self, at):
        for _, _, start, raw, first in self.sections:
            if first <= at < first + raw:
                return start + at - first
        return None

    def function(self, rva):
        i = bisect.bisect_right(self.starts, rva) - 1
        if i >= 0 and rva < self.functions[i][1]:
            return self.functions[i]
        return None

    def code(self):
        """Os trechos que o Windows deixa executar: (RVA, bytes)."""
        pe = self.u32(0x3C)
        first = pe + 24 + struct.unpack_from("<H", self.b, pe + 20)[0]
        for i, (_, _, start, raw, at) in enumerate(self.sections):
            if self.u32(first + i * 40 + 36) & 0x20000000:
                yield start, self.b[at : at + raw]


def classes(exe, word):
    """As classes com este texto no nome, e a tabela de funções de cada uma."""
    names = {}
    for m in re.finditer(rb"\.\?A[VU][^\0]{1,400}\0", exe.b):
        name = m.group()[:-1].decode("latin-1")
        at = exe.rva(m.start())
        if word.lower() in name.lower() and at is not None:
            names[at - 16] = name
    found = {}
    for _, _, start, raw, at in exe.sections:
        for o in range(at, at + raw - 24, 4):
            kind = exe.u32(o + 12)
            if kind in names and exe.u32(o) == 1 and exe.u32(o + 20) == start + o - at:
                found[exe.base + start + o - at] = names[kind]
    for _, _, start, raw, at in exe.sections:
        for o in range(at, at + raw - 16, 8):
            who = found.get(struct.unpack_from("<Q", exe.b, o)[0])
            if who:
                table = start + o - at + 8
                first = struct.unpack_from("<Q", exe.b, o + 8)[0] - exe.base
                print(f"{table:x}  primeira função {first:x}  {who}")
    for name in sorted(set(names.values()) - set(found.values())):
        print(f"-  sem tabela  {name}")


def texts(exe, word):
    wide = re.finditer(rb"(?:[\x20-\x7e]\0){5,120}", exe.b)
    plain = re.finditer(rb"[\x20-\x7e]{5,120}", exe.b)
    for kind, code in ((plain, "latin-1"), (wide, "utf-16-le")):
        for m in kind:
            text = m.group().decode(code)
            if word.lower() in text.lower() and exe.rva(m.start()) is not None:
                print(f"{exe.rva(m.start()):x}  {text}")


def told(exe, at):
    f = exe.function(at)
    print(f"{at:x}  na função {f[0]:x}-{f[1]:x}" if f else f"{at:x}  fora de função conhecida")


def callers(exe, target):
    for start, code in exe.code():
        for m in re.finditer(rb"[\xe8\xe9]", code):
            o = m.start()
            if o + 5 <= len(code) and start + o + 5 + struct.unpack_from("<i", code, o + 1)[0] == target:
                told(exe, start + o)


def users(exe, target):
    """Quem lê ou guarda este endereço no código (relativo) ou numa tabela (absoluto)."""
    for start, code in exe.code():
        for m in re.finditer(rb"[\x48\x4c][\x8d\x8b\x89][\x05\x0d\x15\x1d\x25\x2d\x35\x3d]", code):
            o = m.start()
            if o + 7 <= len(code) and start + o + 7 + struct.unpack_from("<i", code, o + 3)[0] == target:
                told(exe, start + o)
    for m in re.finditer(re.escape(struct.pack("<Q", exe.base + target)), exe.b):
        if exe.rva(m.start()) is not None:
            print(f"{exe.rva(m.start()):x}  numa tabela")


def function(exe, at):
    try:
        from capstone import CS_ARCH_X86, CS_MODE_64, Cs
    except ImportError:
        sys.exit("falta o capstone: python -m pip install capstone")
    a, z = exe.function(at) or (at, at + 0x100)
    code = exe.read(a, z - a)
    print(f"função {a:x}-{z:x}  começo: {code[:16].hex(' ')}")
    for i in Cs(CS_ARCH_X86, CS_MODE_64).disasm(code, a):
        print(f"{i.address:x}  {i.mnemonic} {i.op_str}")


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("exe")
    p.add_argument("acao", choices=["classes", "textos", "funcao", "chamam", "usam"])
    p.add_argument("alvo", help="um pedaço do nome, ou um endereço em hexadecimal")
    a = p.parse_args()
    exe = Exe(a.exe)
    if a.acao == "classes":
        classes(exe, a.alvo)
    elif a.acao == "textos":
        texts(exe, a.alvo)
    else:
        {"funcao": function, "chamam": callers, "usam": users}[a.acao](exe, int(a.alvo, 16))


if __name__ == "__main__":
    main()
