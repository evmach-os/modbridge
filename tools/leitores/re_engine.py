"""Lê os arquivos de um jogo da RE Engine, sem abrir o jogo: pacotes .pak, textos, dados (.user) e cenas (.scn).

Quem usa é o `extrair.py` de cada conector. Precisa do Python 3.14 ou mais novo (zstd).

    jogo = Jogo(pasta, memoria, inicio_da_chave, classes)
    jogo.caminhos            os caminhos dos arquivos: o pacote só guarda um número, e eles são achados dentro dos próprios arquivos
    jogo.textos(1, 10)       código -> (marca, texto em cada idioma pedido); 1 é inglês e 10 é português do Brasil
    jogo.dados(caminho)      de um .user: (classes em ordem, bytes)
    jogo.cena(caminho)       os objetos de uma cena: nome, classes, posição no mundo e os bytes dele

Versões conferidas: pak 4, scn 20, user 2, pfb 17, msg 22. Outra versão para com erro, em vez de ler errado.

`memoria` é uma cópia do executável tirada com o jogo aberto: a chave que abre o índice dos pacotes está nela, e é lida dali. Nem a cópia nem a chave
vão para o repositório; `inicio_da_chave` são só os 16 primeiros bytes, para achá-la.
"""
import re
import struct
import zlib
from collections import namedtuple
from functools import cached_property
from pathlib import Path

VERSAO = {"scn": 20, "user": 2, "pfb": 17, "msg": 22}
CHAVE_DO_TEXTO = bytes.fromhex("CFCEFBF8EC0A336693A91D9350395F09")
Objeto = namedtuple("Objeto", "nome etiqueta classes lugar bytes")


def murmur(b):
    """O número que o motor dá a um nome: murmur3 de 32 bits."""
    m = h = 0xFFFFFFFF
    gira = lambda x, n: (x << n | x >> 32 - n) & m
    for (k,) in struct.iter_unpack("<I", b[: len(b) // 4 * 4]):
        h = (gira(h ^ gira(k * 0xCC9E2D51 & m, 15) * 0x1B873593 & m, 13) * 5 + 0xE6546B64) & m
    if resto := b[len(b) // 4 * 4 :]:
        h ^= gira(int.from_bytes(resto, "little") * 0xCC9E2D51 & m, 15) * 0x1B873593 & m
    h ^= len(b)
    h = (h ^ h >> 16) * 0x85EBCA6B & m
    h = (h ^ h >> 13) * 0xC2B2AE35 & m
    return h ^ h >> 16


def numero_do_caminho(caminho):
    return murmur(caminho.lower().encode("utf-16le")), murmur(caminho.upper().encode("utf-16le"))


class Pacote:
    def __init__(self, arquivo, modulo):
        self.f = open(arquivo, "rb")
        marca, maior, _, opcoes, quantos, _ = struct.unpack("<4sBBHII", self.f.read(16))
        if marca != b"KPKA" or maior != 4:
            raise ValueError(f"{arquivo}: pacote de outra versão ({marca} {maior})")
        indice = bytearray(self.f.read(quantos * 48))
        if opcoes & 8:
            k = pow(int.from_bytes(self.f.read(128), "little"), 0x10001, modulo).to_bytes(129, "little")
            mascara = bytes(k[j % 32] * k[j % 29] & 255 for j in range(32 * 29))
            for j in range(len(indice)):
                indice[j] ^= j + mascara[j % 928] & 255
        self.arquivos = [struct.unpack_from("<IIQQQQQ", indice, j * 48) for j in range(quantos)]

    def ler(self, um):
        from compression import zstd

        _, _, onde, no_disco, _, tipo, _ = um
        if tipo >> 16 & 255:
            return b""  # cifrado um a um: não são cenas, textos nem dados
        self.f.seek(onde)
        b = self.f.read(no_disco)
        return {0: bytes, 1: lambda x: zlib.decompress(x, -15), 2: zstd.decompress}[tipo & 15](b)


class Jogo:
    def __init__(self, pasta, memoria, inicio_da_chave, classes):
        m = Path(memoria).read_bytes()
        onde = m.find(bytes.fromhex(inicio_da_chave))
        if onde < 0:
            raise ValueError("a chave dos pacotes não está nesta cópia da memória")
        modulo = int.from_bytes(m[onde : onde + 129], "little")
        pasta = Path(pasta)
        # O remendo vale por cima do pacote, na ordem do número.
        self.pacotes = [Pacote(p, modulo) for p in [pasta / "re_chunk_000.pak", *sorted(pasta.glob("*.patch_*.pak"))]]
        self.onde = {(e[0], e[1]): (p, e) for p in self.pacotes for e in p.arquivos}
        self.classe = {murmur(c.encode()): c for c in classes}

    def ler(self, caminho):
        p, e = self.onde[self.caminhos[caminho]]
        return p.ler(e)

    @cached_property
    def _textos_e_caminhos(self):
        caminhos, mensagens = {}, []
        frase = re.compile(rb"(?:[\x20-\x7e]\x00){6,}")
        for numero, (p, e) in sorted(self.onde.items(), key=lambda x: (x[1][0].f.name, x[1][1][2])):
            if e[4] > 30_000_000 or not e[3]:
                continue
            p.f.seek(e[2])
            b = self._comeco(p, e)
            if b[4:8] == b"GMSG":
                mensagens.append(p.ler(e))
            elif b[:4] in (b"SCN\0", b"PFB\0", b"USR\0"):
                for x in set(frase.findall(p.ler(e))):
                    s = x.decode("utf-16le").lstrip("@")
                    fim = s.rpartition(".")[2]
                    if "/" in s and fim in VERSAO and s not in caminhos:
                        n = numero_do_caminho(f"natives/stm/{s}.{VERSAO[fim]}")
                        if n in self.onde:
                            caminhos[s] = n
        return mensagens, caminhos

    @staticmethod
    def _comeco(p, e):
        from compression import zstd

        b = p.f.read(min(e[3], 200_000))
        if e[5] >> 16 & 255:
            return b""
        t = e[5] & 15
        return zstd.ZstdDecompressor().decompress(b, 16) if t == 2 else zlib.decompressobj(-15).decompress(b, 16) if t == 1 else b[:16]

    @property
    def caminhos(self):
        return self._textos_e_caminhos[1]

    def textos(self, *idiomas):
        saida = {}
        for b in self._textos_e_caminhos[0]:
            for marca, codigo, texto in mensagens(b):
                saida[codigo] = (marca, *(texto.get(i, "") for i in idiomas))
        return saida

    def _rsz(self, b):
        """Um bloco de objetos: (classe de cada um, quais são os de cima, bytes)."""
        marca, versao, de_cima, quantos = struct.unpack_from("<4s3I", b)
        if marca != b"RSZ\0" or versao != 16:
            raise ValueError(f"bloco de dados de outra versão ({marca} {versao})")
        classes, dados = struct.unpack_from("<2Q", b, 24)
        return [self.classe.get(struct.unpack_from("<I", b, classes + 8 * i)[0], "?") for i in range(quantos)], struct.unpack_from(f"<{de_cima}i", b, 48), b[dados:]

    def dados(self, caminho):
        b = self.ler(caminho)
        classes, _, d = self._rsz(b[struct.unpack_from("<Q", b, 32)[0] if b[:4] == b"USR\0" else 0 :])
        return classes, d

    def cena(self, caminho):
        """Os objetos da cena, com a posição no mundo (a dos pais já somada). None: a conta dos objetos não fechou."""
        b = self.ler(caminho)
        quantos, = struct.unpack_from("<I", b, 4)
        classes, de_cima, d = self._rsz(b[struct.unpack_from("<Q", b, 56)[0] :])
        cabeca = [struct.unpack_from("<16siiHhi", b, 64 + 32 * i) for i in range(quantos)]
        achados, o = [], 0
        while o < len(d):
            x = _objeto(d, o)
            if x:
                achados.append((o, *x))
            o = x[2] if x else o + 4
        if len(achados) != quantos:
            return None
        ordem = sorted(range(quantos), key=lambda n: de_cima[cabeca[n][1]])
        por_id, lugar = {cabeca[n][1]: (n, a) for n, a in zip(ordem, achados)}, {}

        def no_mundo(i):
            if i not in lugar:
                n, a = por_id[i]
                p, q, s = a[4]
                pai = cabeca[n][2]
                if pai in por_id and pai != i:
                    pp, pq, ps = no_mundo(pai)
                    p = tuple(x + y for x, y in zip(pp, _gira(pq, [x * y for x, y in zip(p, ps)])))
                    q, s = _soma(pq, q), tuple(x * y for x, y in zip(s, ps))
                lugar[i] = p, q, s
            return lugar[i]

        saida = []
        for k, n in enumerate(ordem):
            i, tem = cabeca[n][1], cabeca[n][3]
            a, fim = achados[k], achados[k + 1][0] if k + 1 < quantos else len(d)
            saida.append(Objeto(a[1], a[2], [classes[de_cima[i + j]] for j in range(1, tem + 1)], no_mundo(i)[0], d[a[3] : fim]))
        return saida


def mensagens(b):
    versao, marca, _, n, _, idiomas = struct.unpack_from("<I4sQIII", b)
    inicio, = struct.unpack_from("<Q", b, 8)
    if marca != b"GMSG" or versao != VERSAO["msg"]:
        raise ValueError(f"textos de outra versão ({marca} {versao})")
    dados, _, onde_idiomas = struct.unpack_from("<3Q", b, inicio + 16)
    idioma = struct.unpack_from(f"<{idiomas}I", b, onde_idiomas)
    p, antes = bytearray(b[dados:]), 0
    for i, c in enumerate(p):
        p[i], antes = c ^ antes ^ CHAVE_DO_TEXTO[i & 15], c

    def texto(o):
        o = fim = o - dados
        while p[fim] or p[fim + 1]:
            fim += 2
        return p[o:fim].decode("utf-16le", "replace")

    for o in struct.unpack_from(f"<{n}Q", b, inicio + 56):
        codigo, = struct.unpack_from("<Q", b, o + 24)
        yield b[o : o + 16], texto(codigo), {i: texto(q) for i, q in zip(idioma, struct.unpack_from(f"<{idiomas}Q", b, o + 40))}


def _texto(b, o):
    o = o + 3 & ~3
    if o + 4 > len(b):
        return None
    n, = struct.unpack_from("<I", b, o)
    fim = o + 4 + 2 * n
    if n > 300 or fim > len(b) or n and b[fim - 2 : fim] != b"\0\0":
        return None
    t = b[o + 4 : max(o + 4, fim - 2)]
    return None if any(not t[i] and not t[i + 1] for i in range(0, len(t), 2)) else (t.decode("utf-16le", "replace"), fim)


def _objeto(b, o):
    """Um objeto da cena começa com nome, etiqueta, dois sim ou não e -1.0; logo depois vem o lugar dele. Sem nome, é coincidência."""
    nome = _texto(b, o)
    etiqueta = nome and nome[0] and _texto(b, nome[1])
    if not etiqueta:
        return None
    e = etiqueta[1]
    f = e + 5 & ~3
    if e + 2 > len(b) or b[e] > 1 or b[e + 1] > 1 or b[f : f + 4] != b"\0\0\x80\xbf":
        return None
    w = f + 19 & ~15
    if w + 44 > len(b):
        return None
    p, q, s = struct.unpack_from("<3f", b, w), struct.unpack_from("<4f", b, w + 16), struct.unpack_from("<3f", b, w + 32)
    if not abs(sum(x * x for x in q) - 1) < 0.01 or not all(abs(x) < 1e5 for x in p + s):
        return None
    return nome[0], etiqueta[0], f + 4, (p, q, s)


def _gira(q, v):
    x, y, z, w = q
    a, b, c = v
    tx, ty, tz = 2 * (y * c - z * b), 2 * (z * a - x * c), 2 * (x * b - y * a)
    return a + w * tx + y * tz - z * ty, b + w * ty + z * tx - x * tz, c + w * tz + x * ty - y * tx


def _soma(a, b):
    x, y, z, w = a
    X, Y, Z, W = b
    return w * X + x * W + y * Z - z * Y, w * Y - x * Z + y * W + z * X, w * Z + x * Y - y * X + z * W, w * W - x * X - y * Y - z * Z
