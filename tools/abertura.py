"""Cobra a regra 8 do AGENTS.md: cada abertura do jogo precisa valer. Serve a qualquer jogo.

    python tools/abertura.py item ID "o que se quer ver" --codigo PASTA_OU_ARQUIVO...   põe um item na lista
    python tools/abertura.py lista                                                    o que falta, o que falhou e o que está provado
    python tools/abertura.py versao PASTA... --construir "COMANDO"                     a versão única da rodada: o jogo, a sala e o simulador
    python tools/abertura.py pedir QUEM --itens A,B --roteiro ARQ --ensaio "COMANDO"     confere tudo e dá o bilhete (vale 15 minutos)
    python tools/abertura.py bilhete QUEM                                              sai com 0 se há bilhete: a fila do jogo pergunta isto
    python tools/abertura.py resultado ID provado|falhou|nao-deu --prova "ARQUIVO OU O QUE SE VIU"
    python tools/abertura.py causa ID "a causa" --onde ARQUIVO:LINHA                    depois de duas tentativas, só assim o item volta
    python tools/abertura.py --conferir                                               os testes desta ferramenta

Os dados ficam em MODBRIDGE_ABERTURA, ou em ../modbridge-testes/abertura: nunca no repositório.
"""
import argparse
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path

RAIZ = Path(__file__).resolve().parent.parent
FONTES = ["bridge", "host", "proto"]
TENTATIVAS = 2
VALE_S = 15 * 60


class Nao(Exception):
    """Por que não pode."""


class Mesa:
    def __init__(self, dados: Path, raiz: Path = RAIZ):
        self.dados, self.raiz = dados, raiz
        dados.mkdir(parents=True, exist_ok=True)

    def le(self, nome, padrao):
        try:
            return json.loads((self.dados / nome).read_text("utf8"))
        except FileNotFoundError:
            return padrao

    def grava(self, nome, valor):
        # De uma vez: uma queda de luz no meio não deixa a lista pela metade.
        novo = self.dados / f"{nome}.novo"
        with novo.open("w", encoding="utf8") as f:
            f.write(json.dumps(valor, ensure_ascii=False, indent=1))
            f.flush()
            os.fsync(f.fileno())
        os.replace(novo, self.dados / nome)

    def fontes(self, partes=None):
        """Cada arquivo de código e a marca do que há nele, com o que ainda não tem commit."""
        dito = subprocess.run(["git", "-C", str(self.raiz), "ls-files", "-co", "--exclude-standard", "-z", "--", *(partes or FONTES)],
                              capture_output=True, check=True).stdout.decode("utf8")
        nomes = sorted(n for n in dito.split("\0") if n and (self.raiz / n).is_file())
        return {n: hashlib.sha256((self.raiz / n).read_bytes()).hexdigest() for n in nomes}

    def itens(self):
        return self.le("itens.json", {})

    def um(self, id):
        itens = self.itens()
        if id not in itens:
            raise Nao(f"{id}: não está na lista")
        return itens, itens[id]

    def novo(self, id, nome, codigo):
        if not self.fontes(codigo):
            raise Nao(f"{id}: não há código em {', '.join(codigo)}")
        itens = self.itens()
        antes = itens.get(id, {"estado": "falta", "tentativas": 0})
        itens[id] = {**antes, "nome": nome, "codigo": codigo}
        self.grava("itens.json", itens)

    def mudou(self, item):
        """O código desta parte mudou depois da prova?"""
        return item["estado"] == "provado" and self.fontes(item["codigo"]) != item["marca"]

    def versao(self, pastas, construir):
        antes = self.fontes()
        if construir and subprocess.run(construir, shell=True).returncode:
            raise Nao("a versão não compilou")
        if self.fontes() != antes:
            raise Nao("o código mudou enquanto compilava: a versão teria partes de horas diferentes")
        arquivos = {str(p.resolve()): self.pasta(p) for p in pastas}
        vazias = [p for p, tem in arquivos.items() if not tem]
        if vazias:
            raise Nao(f"{vazias[0]} está vazia")
        self.grava("versao.json", {"hora": time.time(), "fontes": antes, "arquivos": arquivos})
        return sum(map(len, arquivos.values()))

    @staticmethod
    def pasta(pasta):
        return {str(p.relative_to(pasta)): hashlib.sha256(p.read_bytes()).hexdigest() for p in sorted(pasta.rglob("*"))
                if p.suffix.lower() in (".dll", ".exe")}

    def pedir(self, quem, ids, roteiro: Path, ensaio):
        """O bilhete, ou tudo o que falta, de uma vez."""
        faltas, itens = [], self.itens()
        versao = self.le("versao.json", None)
        if not ids:
            faltas.append("a lista está vazia")
        if not versao:
            faltas.append("ainda não há a versão da rodada")
        elif any(self.pasta(Path(p)) != tem for p, tem in versao["arquivos"].items()):
            faltas.append("os arquivos da versão mudaram depois de prontos: o jogo, a sala e o simulador podem não ser da mesma")
        for id in ids:
            item = itens.get(id)
            if not item:
                faltas.append(f"{id}: não está na lista")
                continue
            if item["estado"] == "provado" and not self.mudou(item):
                faltas.append(f"{id}: já está provado, e o código dele não mudou")
            if item["tentativas"] >= TENTATIVAS:
                faltas.append(f"{id}: já foram {item['tentativas']} tentativas. Ache a causa no código e anote com `causa`")
            if versao:
                agora = self.fontes(item["codigo"])
                velhos = [n for n, marca in agora.items() if versao["fontes"].get(n) != marca]
                if velhos:
                    faltas.append(f"{id}: a versão da rodada não tem a mudança em {velhos[0]}" + (f" e mais {len(velhos) - 1}" if velhos[1:] else ""))
        if not roteiro.is_file():
            faltas.append(f"não achei o roteiro {roteiro}")
        elif b"\0" in roteiro.read_bytes():
            faltas.append(f"o roteiro {roteiro} está estragado")
        # O ensaio por último: só vale a pena com o resto certo.
        if not faltas and (not ensaio or subprocess.run(ensaio, shell=True).returncode):
            faltas.append("o roteiro não passou no ensaio sem o jogo" if ensaio else "falta o ensaio do roteiro sem o jogo")
        if faltas:
            raise Nao("\n".join(faltas))
        self.grava(f"bilhete-{quem}.json", {"hora": time.time(), "itens": ids, "pastas": list(versao["arquivos"])})

    def bilhete(self, quem):
        b = self.le(f"bilhete-{quem}.json", None)
        if not b or time.time() - b["hora"] > VALE_S:
            raise Nao(f"{quem} não tem bilhete: use `python tools/abertura.py pedir`")
        return b

    def resultado(self, id, deu, prova):
        itens, item = self.um(id)
        if not prova:
            raise Nao("sem prova não há resultado")
        item["prova"] = prova
        item["quando"] = time.strftime("%d/%m %H:%M")
        if deu == "provado":
            versao = self.le("versao.json", None) or {"fontes": self.fontes()}
            marca = {n: versao["fontes"][n] for n in self.fontes(item["codigo"]) if n in versao["fontes"]}
            item.update(estado="provado", tentativas=0, marca=marca)
            item.pop("causa", None)
        else:
            # Erro do roteiro também gasta uma abertura.
            item.update(estado=deu, tentativas=item["tentativas"] + 1)
        self.grava("itens.json", itens)
        return item

    def causa(self, id, texto, onde):
        itens, item = self.um(id)
        achado = re.fullmatch(r"(.+):(\d+)", onde or "")
        lugar = achado and Path(self.raiz / achado[1])
        if not achado or not lugar.is_file() or int(achado[2]) > len(lugar.read_bytes().splitlines()):
            raise Nao("a causa precisa de um lugar que exista no código: ARQUIVO:LINHA")
        item.update(causa=f"{texto} ({onde})", tentativas=0)
        self.grava("itens.json", itens)


def conferir():
    casa = Path(tempfile.mkdtemp())
    try:
        raiz, dll = casa / "raiz", casa / "pronta"
        (raiz / "bridge").mkdir(parents=True)
        dll.mkdir()
        subprocess.run(["git", "init", "-q", str(raiz)], check=True)
        porta, outra = raiz / "bridge/porta.rs", raiz / "bridge/outra.rs"
        porta.write_text("um\n")
        outra.write_text("um\n")
        (dll / "jogo.dll").write_text("1")
        roteiro = casa / "roteiro.py"
        roteiro.write_text("pass")
        mesa = Mesa(casa / "dados", raiz)
        bom, ruim = f'"{sys.executable}" -c "exit(0)"', f'"{sys.executable}" -c "exit(1)"'

        def nega(parte, faz, *resto):
            try:
                faz(*resto)
            except Nao as e:
                assert parte in str(e), (parte, str(e))
            else:
                raise AssertionError(f"devia negar: {parte}")

        mesa.novo("porta", "a porta abre", ["bridge/porta.rs"])
        nega("não há a versão", mesa.pedir, "a", ["porta"], roteiro, bom)
        nega("não compilou", mesa.versao, [dll], ruim)
        mesa.versao([dll], bom)
        nega("não passou no ensaio", mesa.pedir, "a", ["porta"], roteiro, ruim)
        nega("falta o ensaio", mesa.pedir, "a", ["porta"], roteiro, None)
        nega("não tem bilhete", mesa.bilhete, "a")
        mesa.pedir("a", ["porta"], roteiro, bom)
        mesa.bilhete("a")
        nega("não tem bilhete", mesa.bilhete, "b")
        # Provado não se repete, até o código dele mudar; e aí a versão da rodada precisa ter a mudança.
        mesa.resultado("porta", "provado", "foto.png")
        nega("já está provado", mesa.pedir, "a", ["porta"], roteiro, bom)
        outra.write_text("dois\n")
        nega("já está provado", mesa.pedir, "a", ["porta"], roteiro, bom)
        porta.write_text("dois\n")
        nega("não tem a mudança em bridge/porta.rs", mesa.pedir, "a", ["porta"], roteiro, bom)
        mesa.versao([dll], bom)
        mesa.pedir("a", ["porta"], roteiro, bom)
        # Duas tentativas, e depois só com a causa.
        mesa.resultado("porta", "nao-deu", "o roteiro errou")
        mesa.pedir("a", ["porta"], roteiro, bom)
        mesa.resultado("porta", "falhou", "foto.png")
        nega("já foram 2 tentativas", mesa.pedir, "a", ["porta"], roteiro, bom)
        nega("precisa de um lugar", mesa.causa, "porta", "a trava", "bridge/porta.rs:9")
        mesa.causa("porta", "a trava", "bridge/porta.rs:1")
        mesa.pedir("a", ["porta"], roteiro, bom)
        # Um arquivo trocado depois, e um roteiro que a luz apagou.
        (dll / "sala.exe").write_text("velha")
        nega("mudaram depois de prontos", mesa.pedir, "a", ["porta"], roteiro, bom)
        (dll / "sala.exe").unlink()
        roteiro.write_bytes(b"\0" * 9)
        nega("está estragado", mesa.pedir, "a", ["porta"], roteiro, bom)
        muda = f'"{sys.executable}" -c "open(r\'{porta}\',\'w\').write(\'tres\')"'
        nega("mudou enquanto compilava", mesa.versao, [dll], muda)
        nega("sem prova", mesa.resultado, "porta", "provado", "")
    finally:
        shutil.rmtree(casa, ignore_errors=True)
    print("ok")


def main():
    if sys.argv[1:] == ["--conferir"]:
        return conferir()
    sys.stdout.reconfigure(encoding="utf8")
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    s = p.add_subparsers(dest="faz", required=True)
    a = s.add_parser("item"); a.add_argument("id"); a.add_argument("nome"); a.add_argument("--codigo", nargs="+", required=True)
    s.add_parser("lista")
    a = s.add_parser("versao"); a.add_argument("pastas", type=Path, nargs="+"); a.add_argument("--construir")
    a = s.add_parser("pedir"); a.add_argument("quem"); a.add_argument("--itens", required=True); a.add_argument("--roteiro", type=Path, required=True); a.add_argument("--ensaio")
    a = s.add_parser("bilhete"); a.add_argument("quem")
    a = s.add_parser("resultado"); a.add_argument("id"); a.add_argument("deu", choices=["provado", "falhou", "nao-deu"]); a.add_argument("--prova", required=True)
    a = s.add_parser("causa"); a.add_argument("id"); a.add_argument("texto"); a.add_argument("--onde", required=True)
    o = p.parse_args()
    mesa = Mesa(Path(os.environ.get("MODBRIDGE_ABERTURA") or RAIZ.parent / "modbridge-testes/abertura"))
    try:
        if o.faz == "item":
            mesa.novo(o.id, o.nome, o.codigo)
        elif o.faz == "lista":
            for id, i in sorted(mesa.itens().items(), key=lambda x: (x[1]["estado"] == "provado", x[0])):
                estado = "MUDOU depois da prova" if mesa.mudou(i) else i["estado"]
                mais = f" ({i['tentativas']} tentativas)" if i["tentativas"] else ""
                print(f"{estado}{mais} | {id} | {i['nome']}" + (f" | {i['prova']}" if i.get("prova") else "") + (f" | causa: {i['causa']}" if i.get("causa") else ""))
        elif o.faz == "versao":
            print(f"versão da rodada pronta: {mesa.versao(o.pastas, o.construir)} arquivos")
        elif o.faz == "pedir":
            mesa.pedir(o.quem, [i for i in o.itens.split(",") if i], o.roteiro, o.ensaio)
            print("pode abrir; o bilhete vale 15 minutos")
        elif o.faz == "bilhete":
            print(", ".join(mesa.bilhete(o.quem)["itens"]))
        elif o.faz == "resultado":
            i = mesa.resultado(o.id, o.deu, o.prova)
            if i["tentativas"] >= TENTATIVAS:
                print(f"{o.id}: {i['tentativas']} tentativas. Pare de repetir e ache a causa no código.")
        else:
            mesa.causa(o.id, o.texto, o.onde)
    except Nao as e:
        print(f"NÃO:\n{e}")
        sys.exit(1)


if __name__ == "__main__":
    main()
