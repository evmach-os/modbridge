"""Lê os arquivos de um jogo do Creation Engine, sem abrir o jogo: registros (.esm) e pacotes (.bsa, versão 105).

Quem usa é o `extrair.py` de cada conector.

    jogo = Jogo(pasta_data, ["Base.esm", "Extra.esm"], "Interface.bsa", "english")
    for r in jogo.registros({"DOOR", "REFR"}): r.tipo, r.numero, r.lugar, r.campos    o mesmo número num arquivo depois vale por cima
    jogo.texto(r, "FULL")    o nome, já traduzido

O número de um registro é o que o jogo usa com estes arquivos, nesta ordem: o primeiro byte é a posição do arquivo na lista.
"""
import struct
import zlib
from collections import namedtuple
from pathlib import Path

Registro = namedtuple("Registro", "tipo numero lugar campos arquivo marcas")
COMPRIMIDO, TRADUZIDO = 0x40000, 0x80


class Jogo:
    def __init__(self, pasta, arquivos, pacote_dos_textos, idioma):
        self.pasta, self.arquivos = Path(pasta), arquivos
        textos = Pacote(self.pasta / pacote_dos_textos)
        self.textos = {}
        for a in arquivos:
            base = f"strings\\{Path(a).stem}_{idioma}".lower()
            self.textos[a] = {}
            for fim in ("strings", "dlstrings", "ilstrings"):
                if (nome := f"{base}.{fim}") in textos.arquivos:
                    self.textos[a].update(_textos(textos.ler(nome), fim != "strings"))

    def registros(self, tipos):
        """Os registros desses tipos, um por número, com o que vale por último. `lugar` é a célula ou o mundo em que ele está (0 = nenhum)."""
        vale = {}
        for a in self.arquivos:
            for r in self._do_arquivo(a, tipos):
                # Um arquivo depois só muda o que muda: a célula e o lugar continuam os mesmos.
                vale[r.numero] = r if r.lugar or r.numero not in vale else r._replace(lugar=vale[r.numero].lugar)
        return vale

    def _do_arquivo(self, arquivo, tipos):
        b = (self.pasta / arquivo).read_bytes()
        tamanho, marcas = struct.unpack_from("<2I", b, 4)
        donos = [v[:-1].decode() for t, v in _campos(b[24 : 24 + tamanho]) if t == "MAST"] + [arquivo]
        posicao = [next(i for i, a in enumerate(self.arquivos) if a.lower() == d.lower()) for d in donos]
        certo = lambda n: posicao[min(n >> 24, len(posicao) - 1)] << 24 | n & 0xFFFFFF
        o, onde = 24 + tamanho, []  # onde: (fim do grupo, célula ou mundo)
        while o < len(b):
            while onde and o >= onde[-1][0]:
                onde.pop()
            tipo, tamanho = struct.unpack_from("<4sI", b, o)
            if tipo == b"GRUP":
                rotulo, especie = struct.unpack_from("<Ii", b, o + 8)
                if especie == 0 and b[o + 8 : o + 12].decode() not in tipos | ({"CELL", "WRLD"} if tipos & {"REFR", "ACHR", "CELL"} else set()):
                    o += tamanho
                    continue
                # 1: filhos de um mundo; 6, 8 e 9: filhos de uma célula.
                onde.append((o + tamanho, certo(rotulo) if especie in (1, 6, 8, 9) else onde[-1][1] if onde else 0))
                o += 24
                continue
            t = tipo.decode()
            if t in tipos:
                marcas, numero = struct.unpack_from("<2I", b, o + 8)
                d = b[o + 24 : o + 24 + tamanho]
                if marcas & COMPRIMIDO and d:
                    d = zlib.decompress(d[4:])
                campos = {}
                for c, v in _campos(d):
                    campos.setdefault(c, []).append(v)
                yield Registro(t, certo(numero), onde[-1][1] if onde else 0, campos, (arquivo, certo), marcas)
            o += 24 + tamanho

    def texto(self, r, campo):
        v = r.campos.get(campo)
        if not v:
            return ""
        t = self.textos[r.arquivo[0]].get(int.from_bytes(v[0], "little")) if len(v[0]) == 4 else None
        return (v[0].rstrip(b"\0").decode("cp1252", "replace") if t is None else t).strip()

    @staticmethod
    def codigo(r):
        return r.campos.get("EDID", [b""])[0].rstrip(b"\0").decode("cp1252", "replace")

    @staticmethod
    def numeros(r, campo, onde=0):
        """Os registros citados num campo, com o número certo."""
        return [r.arquivo[1](struct.unpack_from("<I", v, onde)[0]) for v in r.campos.get(campo, []) if len(v) >= onde + 4]


def _campos(d):
    o, grande = 0, 0
    while o + 6 <= len(d):
        tipo, n = struct.unpack_from("<4sH", d, o)
        o += 6
        if tipo == b"XXXX":
            grande, = struct.unpack_from("<I", d, o)
            o += n
            continue
        n, grande = grande or n, 0
        yield tipo.decode("latin1"), d[o : o + n]
        o += n


def _textos(b, com_tamanho):
    quantos, _ = struct.unpack_from("<2I", b)
    inicio = 8 + 8 * quantos
    for i in range(quantos):
        n, o = struct.unpack_from("<2I", b, 8 + 8 * i)
        o += inicio + (4 if com_tamanho else 0)
        t = b[o : b.index(b"\0", o)]
        try:
            yield n, t.decode("utf-8")
        except UnicodeDecodeError:
            yield n, t.decode("cp1252", "replace")


class Pacote:
    def __init__(self, arquivo):
        self.f = open(arquivo, "rb")
        marca, versao, _, self.marcas, pastas, arquivos, _, nomes, _ = struct.unpack("<4s8I", self.f.read(36))
        if marca != b"BSA\0" or versao != 105:
            raise ValueError(f"{arquivo}: pacote de outra versão ({marca} {versao})")
        quantos = [struct.unpack("<QIIQ", self.f.read(24))[1] for _ in range(pastas)]
        achados = []
        for n in quantos:
            pasta = self.f.read(self.f.read(1)[0])[:-1].decode("cp1252")
            achados += [(pasta, *struct.unpack("<QII", self.f.read(16))[1:]) for _ in range(n)]
        nome = self.f.read(nomes).decode("cp1252").split("\0")
        self.arquivos = {f"{p}\\{x}".lower(): (tamanho, onde) for (p, tamanho, onde), x in zip(achados, nome)}

    def ler(self, nome):
        tamanho, onde = self.arquivos[nome.lower()]
        comprimido = bool(self.marcas & 4) != bool(tamanho & 0x40000000)
        self.f.seek(onde)
        b = self.f.read(tamanho & 0x3FFFFFFF)
        if self.marcas & 0x100:
            b = b[1 + b[0] :]  # o nome vem antes do arquivo
        return _lz4(b[4:]) if comprimido else b


def _lz4(b):
    """Um quadro LZ4 inteiro."""
    if b[:4] != b"\x04\x22\x4d\x18":
        raise ValueError("compressão desconhecida")
    opcoes, saida = b[4], bytearray()
    o = 7 + (8 if opcoes & 8 else 0) + (4 if opcoes & 1 else 0)
    while n := struct.unpack_from("<I", b, o)[0]:
        o += 4
        fim = o + (n & 0x7FFFFFFF)
        if n >> 31:
            saida += b[o:fim]
            o = fim
        while o < fim:
            sinal = b[o]
            o += 1
            literais, o = _mais(b, o, sinal >> 4)
            saida += b[o : o + literais]
            o += literais
            if o >= fim:
                break
            volta = b[o] | b[o + 1] << 8
            repete, o = _mais(b, o + 2, sinal & 15)
            repete += 4
            de = len(saida) - volta
            while repete:
                parte = saida[de : de + repete]
                saida += parte
                repete -= len(parte)
                de += len(parte)
        o = fim + (4 if opcoes & 16 else 0)
    return bytes(saida)


def _mais(b, o, n):
    if n == 15:
        while True:
            n += b[o]
            o += 1
            if b[o - 1] != 255:
                break
    return n, o
