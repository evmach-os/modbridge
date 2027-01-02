"""Lê os arquivos de um jogo da FromSoftware da geração do PS4: pacotes .bhd/.bdt, tabelas (PARAM), textos (FMG) e mapas (MSB). Só no Windows.

Quem usa é o `extrair.py` de cada conector.

    jogo = Jogo(pasta, chaves)              chaves: o arquivo que `from_software.py chaves` gravou
    jogo.ler("/msg/porbr/item_dlc2.msgbnd.dcx")     um arquivo, já aberto e descomprimido; None se não existe
    tabelas(pasta, programa, inicio_da_chave)       as tabelas do jogo
    bnd(b)                                  os arquivos dentro de um BND4: [(nome, número, bytes)]
    param(b)                                uma tabela: {número da linha: bytes}
    fmg(b)                                  textos: {número: texto}
    msb(b)                                  um mapa: as peças e os acontecimentos

**As chaves** dos índices só existem com o jogo aberto. Abra o jogo sem internet, com save de prova, logo depois de rodar:

    python from_software.py chaves <nome do programa.exe> <arquivo de saída>

Ele só lê a memória, e acha todas em poucos segundos. Nem as chaves nem os arquivos do jogo vão para o repositório.
"""
import base64
import ctypes
import re
import struct
import subprocess
import sys
import time
import zlib
from ctypes import wintypes
from pathlib import Path


class Aes:
    """AES do Windows."""

    def __init__(self, chave, modo):
        self.b, alg = ctypes.WinDLL("bcrypt"), ctypes.c_void_p()
        self.k, modo = ctypes.c_void_p(), f"ChainingMode{modo}\0".encode("utf-16le")
        self._certo(self.b.BCryptOpenAlgorithmProvider(ctypes.byref(alg), "AES", None, 0))
        self._certo(self.b.BCryptSetProperty(alg, "ChainingMode", modo, len(modo), 0))
        self._certo(self.b.BCryptGenerateSymmetricKey(alg, ctypes.byref(self.k), None, 0, chave, len(chave), 0))

    @staticmethod
    def _certo(erro):
        if erro:
            raise OSError(f"AES do Windows: {erro & 0xFFFFFFFF:#x}")

    def abrir(self, b, inicio=None):
        saida, n = ctypes.create_string_buffer(len(b)), wintypes.ULONG()
        iv = ctypes.create_string_buffer(inicio, 16) if inicio else None
        self._certo(self.b.BCryptDecrypt(self.k, bytes(b), len(b), None, iv, 16 if iv else 0, saida, len(b), ctypes.byref(n), 0))
        return saida.raw


def _chave_publica(pem):
    d = base64.b64decode(re.sub(rb"-----[^-]+-----|\s", b"", pem))

    def inteiro(o):
        n, o = d[o + 1], o + 2
        if n & 0x80:
            n, o = int.from_bytes(d[o : o + (n & 0x7F)], "big"), o + (n & 0x7F)
        return d[o : o + n], o + n

    dentro = inteiro(0)
    n, o = inteiro(dentro[1] - len(dentro[0]))
    return int.from_bytes(n, "big"), int.from_bytes(inteiro(o)[0], "big")


def numero_do_caminho(caminho):
    h = 0
    for c in caminho.lower():
        h = h * 37 + ord(c) & 0xFFFFFFFF
    return h


class Jogo:
    def __init__(self, pasta, chaves):
        pem = re.findall(rb"-----BEGIN RSA PUBLIC KEY-----.+?-----END RSA PUBLIC KEY-----", Path(chaves).read_bytes(), re.S)
        self.chaves, self.arquivos, self.fechados = [_chave_publica(p) for p in pem], {}, []
        for bhd in sorted(Path(pasta).glob("*.bhd")):
            b = bhd.read_bytes()
            indice = b if b[:4] == b"BHD5" else next((i for c in self.chaves if (i := self._abrir(b, *c))), None)
            if indice is None:
                self.fechados.append(bhd.name)
                continue
            bdt = open(bhd.with_suffix(".bdt"), "rb")
            grupos, onde = struct.unpack_from("<2I", indice, 16)
            for g in range(grupos):
                quantos, o = struct.unpack_from("<2I", indice, onde + 8 * g)
                for i in range(quantos):
                    numero, tamanho, lugar, _, cifra, certo = struct.unpack_from("<2I4Q", indice, o + 40 * i)
                    partes = None
                    if cifra:
                        n, = struct.unpack_from("<I", indice, cifra + 16)
                        partes = indice[cifra : cifra + 16], [struct.unpack_from("<2q", indice, cifra + 20 + 16 * p) for p in range(n)]
                    self.arquivos[numero] = bdt, lugar, tamanho, certo, partes

    @staticmethod
    def _abrir(b, n, e):
        """O índice é cifrado em pedaços do tamanho da chave, e cada um perde um byte ao abrir."""
        t = (n.bit_length() + 7) // 8
        um = lambda o: pow(int.from_bytes(b[o : o + t], "big"), e, n).to_bytes(t, "big")[1:]
        return b"".join(um(o) for o in range(0, len(b), t)) if len(b) % t == 0 and int.from_bytes(b[:t], "big") < n and um(0)[:4] == b"BHD5" else None

    def ler(self, caminho):
        a = self.arquivos.get(numero_do_caminho(caminho))
        if a is None:
            return None
        bdt, lugar, tamanho, certo, partes = a
        bdt.seek(lugar)
        b = bytearray(bdt.read(tamanho))
        for de, ate in partes[1] if partes else []:
            if 0 <= de < ate:
                b[de:ate] = Aes(partes[0], "ECB").abrir(b[de:ate])
        return dcx(bytes(b[: certo or tamanho]))


def tabelas(pasta, programa, inicio_da_chave):
    """As tabelas do jogo (Data0.bdt): nome -> bytes. A chave delas está no próprio programa; `inicio_da_chave` são os primeiros bytes dela."""
    p = Path(pasta, programa).read_bytes()
    onde = p.index(inicio_da_chave)
    b = Path(pasta, "Data0.bdt").read_bytes()
    return {re.split(r"[\\/]", n)[-1]: d for n, _, d in bnd(dcx(Aes(p[onde : onde + 32], "CBC").abrir(b[16:], b[:16])))}


def dcx(b):
    """Descomprime, se for preciso."""
    if b[:4] != b"DCX\0":
        return b
    if b[0x28:0x2C] != b"DFLT":
        raise ValueError(f"compressão desconhecida: {b[0x28:0x2C]}")
    tamanho = struct.unpack_from(">I", b, b.index(b"DCS\0") + 8)[0]
    a = b.index(b"DCA\0")
    inicio = a + struct.unpack_from(">I", b, a + 4)[0]
    return zlib.decompress(b[inicio : inicio + tamanho])


def _frase(b, o):
    fim = o
    while b[fim : fim + 2] not in (b"\0\0", b""):
        fim += 2
    return b[o:fim].decode("utf-16le", "replace")


def bnd(b):
    if b[:4] != b"BND4":
        raise ValueError(f"não é um BND4: {b[:4]}")
    quantos, = struct.unpack_from("<I", b, 12)
    cada, = struct.unpack_from("<Q", b, 32)
    saida = []
    for i in range(quantos):
        o = 64 + cada * i
        tamanho, = struct.unpack_from("<Q", b, o + 8)
        onde, numero, nome = struct.unpack_from("<Iii", b, o + cada - 12)
        saida.append((_frase(b, nome), numero, b[onde : onde + tamanho]))
    return saida


def param(b):
    linhas, = struct.unpack_from("<H", b, 10)
    inicio, linha, cada = (64, "<i4xQ", 24) if b[0x2D] & 4 else (48, "<iI", 12)
    tabela = [struct.unpack_from(linha, b, inicio + cada * i) for i in range(linhas)]
    cada = tabela[1][1] - tabela[0][1] if linhas > 1 else len(b)
    return {n: b[o : o + cada] for n, o in tabela}


def fmg(b):
    grupos, = struct.unpack_from("<I", b, 12)
    textos, = struct.unpack_from("<Q", b, 24)
    saida = {}
    for g in range(grupos):
        primeiro, de, ate = struct.unpack_from("<3i", b, 40 + 16 * g)
        for n in range(de, ate + 1):
            o, = struct.unpack_from("<Q", b, textos + 8 * (primeiro + n - de))
            if o:
                saida[n] = _frase(b, o)
    return saida


PARTES = {0: "pedaço do mapa", 1: "objeto", 2: "inimigo", 4: "jogador", 5: "colisão", 9: "objeto de cena", 10: "inimigo de cena", 11: "ligação"}


def msb(b):
    """O que está posto num mapa: (peças, acontecimentos).

    peça: tipo, nome, modelo, lugar, giro, marca, dados (bytes do que é só daquele tipo)
    acontecimento: tipo (número; 4 é tesouro e 7 é algo que se aciona), nome, dados
    """
    if b[:4] != b"MSB ":
        raise ValueError("não é um mapa")
    o, modelos, pecas, eventos = 16, [], [], []
    while o:
        _, quantos, nome = struct.unpack_from("<IIQ", b, o)
        *onde, o = struct.unpack_from(f"<{quantos}Q", b, o + 16)
        secao = _frase(b, nome)
        for x in onde:
            nome = _frase(b, x + struct.unpack_from("<Q", b, x)[0])
            if secao == "MODEL_PARAM_ST":
                modelos.append(nome)
            elif secao == "EVENT_PARAM_ST":
                tipo, = struct.unpack_from("<I", b, x + 12)
                dados, = struct.unpack_from("<Q", b, x + 32)
                eventos.append((tipo, nome, b[x + dados : x + dados + 128] if dados else b""))
            elif secao == "PARTS_PARAM_ST":
                tipo, _, modelo = struct.unpack_from("<I2i", b, x + 8)
                marca, dados = struct.unpack_from("<2Q", b, x + 176)
                pecas.append((PARTES.get(tipo, str(tipo)), nome, modelos[modelo], struct.unpack_from("<3f", b, x + 32), struct.unpack_from("<3f", b, x + 44),
                              struct.unpack_from("<i", b, x + marca)[0], b[x + dados : x + dados + 128] if dados else b""))
    return pecas, eventos


def tae(b):
    """As animações de um arquivo `.tae`, com o que cada uma faz: número -> ([(o que é, começo e fim em segundos, 16 bytes do pedido)], a
    animação de que ela copia o movimento, ou `None`). 1 é um golpe e 2 é um tiro; o terceiro número do pedido diz qual, na tabela `BehaviorParam`."""
    quantas, onde = struct.unpack_from("<IQ", b, 0x54) if b else (0, 0)
    animacoes = {}
    for i in range(quantas):
        numero, lugar = struct.unpack_from("<2q", b, onde + 16 * i)
        eventos, _, _, arquivo, n = struct.unpack_from("<4QI", b, lugar)
        copia, _, _, de_quem = struct.unpack_from("<4q", b, arquivo)
        animacoes[numero] = [], de_quem if copia == 1 else None
        for k in range(n):
            comeco, fim, dados = struct.unpack_from("<3Q", b, eventos + 24 * k)
            tipo, pedido = struct.unpack_from("<i4xQ", b, dados)
            animacoes[numero][0].append((tipo, *(struct.unpack_from("<f", b, t)[0] for t in (comeco, fim)), b[pedido : pedido + 16]))
    return animacoes


def chaves(programa, saida, segundos=120):
    """Espera o programa abrir e copia as chaves públicas que estão na memória dele. Só leitura."""
    k = ctypes.WinDLL("kernel32", use_last_error=True)
    k.OpenProcess.restype = wintypes.HANDLE
    k.ReadProcessMemory.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t, ctypes.c_void_p]
    k.VirtualQueryEx.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t]

    class Regiao(ctypes.Structure):
        _fields_ = [("base", ctypes.c_uint64), ("_a", ctypes.c_uint64 * 2), ("tamanho", ctypes.c_uint64), ("estado", wintypes.DWORD), ("acesso", wintypes.DWORD), ("_b", ctypes.c_uint64)]

    ate, achadas, processo = time.time() + segundos, set(), None
    while time.time() < ate:
        if not processo:
            lista = subprocess.run(["tasklist", "/fi", f"imagename eq {programa}", "/fo", "csv", "/nh"], capture_output=True, text=True, errors="replace").stdout
            if numero := re.match(r'"[^"]+","(\d+)"', lista.strip()):
                processo = wintypes.HANDLE(k.OpenProcess(0x410, False, int(numero[1])))
            time.sleep(0.3)
            continue
        antes, onde, r = len(achadas), 0, Regiao()
        while k.VirtualQueryEx(processo, onde, ctypes.byref(r), ctypes.sizeof(r)):
            if r.estado == 0x1000 and not r.acesso & 0x101:
                for o in range(0, r.tamanho, 1 << 24):
                    b = ctypes.create_string_buffer(min((1 << 24) + 1024, r.tamanho - o))
                    if k.ReadProcessMemory(processo, r.base + o, b, len(b), None):
                        achadas |= set(re.findall(rb"-----BEGIN RSA PUBLIC KEY-----.{100,900}?-----END RSA PUBLIC KEY-----", b.raw, re.S))
            onde = r.base + r.tamanho
        if achadas and len(achadas) == antes:
            break
    Path(saida).write_bytes(b"\n".join(sorted(achadas)))
    print(f"{len(achadas)} chaves")


if __name__ == "__main__":
    if len(sys.argv) != 4 or sys.argv[1] != "chaves":
        raise SystemExit(__doc__)
    chaves(*sys.argv[2:])
