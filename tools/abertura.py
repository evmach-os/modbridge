"""Opcional, para um trabalho muito grande: a lista com a situação e o histórico de cada item. Serve a qualquer jogo. A regra 8 do AGENTS.md não a pede.

A lista (uma só, com tudo o que existe, e não só o que se está testando):
    item ID "o que se quer ver" --codigo ARQ... [--familia F] [--peso trava|visivel|acabamento] [--parte co-op]    põe ou muda um item
    importar LISTA.md --prefixo vr [--pesos "R4=trava,R7=acabamento"]      as tabelas "| Nº | O quê | Onde | estado | Regra |"
    codigo ID sim --onde ARQ:LINHA | codigo ID nao --procurei "o que procurou e onde"      existe código para isto? Confira antes de dizer
    lista [--familia F] [--parte P] [--tudo]                              o placar, o que está em jogo e o que segura a versão
    ficha ID                                                              tudo o que já se tentou e descartou neste item
    documento SAIDA.md                                                    a lista inteira, uma tabela por parte e situação

Cada item está em uma destas situações, e quem a decide é a ferramenta, pelo que foi anotado:
    provado                   visto no jogo, e o código dele não mudou depois
    feito, falta testar       tem código, e o jogo ainda não o julgou
    corrigido, falta testar   já foi recusado; o conserto está no código, e o jogo ainda não o julgou
    recusado                  testado no jogo e errado, sem conserto novo. Uma abertura perdida ou só para medir não apaga isto
    falta fazer               não tem código
    não se sabe               ninguém conferiu se tem código: resolva com `codigo`
Meio feito não é situação: divida em dois itens. As contas nunca voltam a zero: quantas vezes foi recusado, quantos consertos não
resolveram, quantas aberturas se perderam por erro do roteiro e quantas foram só para medir.

O caminho de um item até o jogo:
    pronto A,B --codigo ARQ... --teste "COMANDO"                          escrito, e o teste passa
    versao PASTA... --construir "COMANDO"                                 a versão única da rodada: o jogo, a sala e o simulador
    pedir QUEM --itens A,B --roteiro ARQ --ensaio "COMANDO" [--motivo "por que não vai a família inteira"]
                                                                          confere tudo e dá o bilhete (vale 15 minutos)
    bilhete QUEM                                                          sai com 0 se há bilhete: a fila do jogo pergunta isto
    resultado ID provado|nao-deu --prova "ARQUIVO OU O QUE SE VIU"
    resultado ID falhou --prova "..." --premissa "o que mostra que a situação existiu"
    resultado ID mediu --prova "..."                                      a abertura era só para medir (depois de `suspeita`)

O caminho de um erro (duas tentativas, e depois só assim ele volta ao jogo):
    causa ID "a causa" --onde ARQ:LINHA --teste "COMANDO" --erro "TEXTO"  o teste tem de falhar AGORA, com esse texto
    causa ID "a causa" --onde ARQ:LINHA --medida ARQ --sem-teste "por quê"  só para o que teste nenhum mostra (imagem, placa)
    conserto ID [--codigo ARQ...]                                         o mesmo teste agora passa: vale uma abertura
    suspeita ID "a ideia" --descarta "o que medir, e a resposta que a derruba"  vale uma abertura só para medir, e não zera nada
    revisao ID ARQ                                                        depois de 4 falhas: a revisão de quem não tentou

    tirar ID --motivo "por quê"                                           sai da lista por decisão da pessoa; a história dele fica em fora.json

    perdas                                                                quantas aberturas o roteiro perdeu, e quanto tempo isso levou

    --conferir                                                            os testes desta ferramenta

No roteiro, cada item tem a sua linha "PREMISSA ID": ele confere que a situação existe mesmo antes de julgar o resultado.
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
# O que é só de um jogo mora no repositório ao lado: o código dele conta igual, com o nome "../modbridge-conectores/conectores/...".
VIZINHO = "../modbridge-conectores"
TENTATIVAS = 2
# Falhas ao todo, com qualquer causa: daí em diante, só depois da revisão de quem não tentou.
REVISAR = 4
PESOS = ["trava", "visivel", "acabamento"]
ESTADOS = {"provado": "provado", "visto antes": "visto antes", "sem prova": "sem prova", "errado": "falhou", "falta": "falta", "falta fazer": "falta"}
# Ainda sem código conferido: não vai ao jogo.
CRUS = ("falta", "sem prova", "visto antes")
SITUACOES = ["recusado", "corrigido, falta testar", "feito, falta testar", "falta fazer", "não se sabe", "provado"]
CONTAS = {"recusas": ("recusado {} vez", "recusado {} vezes"), "sem_efeito": ("{} conserto não resolveu", "{} consertos não resolveram"),
          "perdidas": ("{} abertura perdida", "{} aberturas perdidas"), "medidas": ("{} só para medir", "{} só para medir")}
VALE_S = 15 * 60
PAUSA_MIN = 30


class Nao(Exception):
    """Por que não pode."""


def perdas(itens):
    """As aberturas que o roteiro perdeu (nada foi julgado) ou aproveitou só em parte, e os minutos de cada uma.

    Os minutos vão do resultado anterior até o dela: escrever, abrir e olhar. É estimativa: o que se fez no meio entra junto, e uma pausa
    conta no máximo `PAUSA_MIN`."""
    abertas = {}
    for id, item in itens.items():
        for h in item.get("historico", []):
            if h["tipo"] in ("provado", "falhou", "nao-deu", "mediu"):
                lugar = h["texto"].split(" ")[0].rstrip(":;,")
                com_hora = re.match(r".*-\d{4}(?=\D|$)", lugar)
                chave = (h["quando"], com_hora[0] if com_hora else lugar)
                abertas.setdefault(chave, []).append((h["tipo"], id))
    def minuto(quando):
        return time.mktime(time.strptime(f"2000/{quando}", "%Y/%d/%m %H:%M")) / 60
    horas = sorted({q for q, _ in abertas}, key=minuto)
    gasto = {q: min(PAUSA_MIN, minuto(q) - minuto(a)) for a, q in zip(horas, horas[1:])}
    fila = []
    for (q, lugar), tudo in sorted(abertas.items(), key=lambda x: (minuto(x[0][0]), x[0][1])):
        junto = sum(outra == q for outra, _ in abertas)
        tipos = {t for t, _ in tudo}
        como = "valeu" if "nao-deu" not in tipos else "perdida" if tipos == {"nao-deu"} else "em parte"
        fila.append((q, lugar, como, gasto.get(q, 0) / junto, [i for t, i in tudo if t == "nao-deu"]))
    return fila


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
        partes, marcas = partes or [*FONTES, f"{VIZINHO}/conectores"], {}
        for prefixo in ("", f"{VIZINHO}/"):
            dela = [p.removeprefix(prefixo) for p in map(self.como_o_git, partes) if p.startswith(f"{VIZINHO}/") == bool(prefixo)]
            pasta = self.raiz / prefixo
            if not dela or not (pasta / ".git").exists():
                continue
            dito = subprocess.run(["git", "-C", str(pasta), "ls-files", "-co", "--exclude-standard", "-z", "--", *dela],
                                  capture_output=True, check=True).stdout.decode("utf8")
            for n in sorted(set(dito.split("\0"))):
                if n and (pasta / n).is_file():
                    marcas[prefixo + n] = hashlib.sha256((pasta / n).read_bytes()).hexdigest()
        return marcas

    def como_o_git(self, caminho):
        return self.dentro(caminho) or str(caminho)

    def itens(self):
        return self.le("itens.json", {})

    def um(self, id):
        itens = self.itens()
        if id not in itens:
            raise Nao(f"{id}: não está na lista")
        return itens, itens[id]

    def dentro(self, caminho):
        """O caminho como o git o diz, daqui ou do repositório ao lado, ou nada se for de fora dos dois (um roteiro)."""
        lugar = (self.raiz / caminho).resolve()
        for prefixo in ("", f"{VIZINHO}/"):
            try:
                return prefixo + lugar.relative_to((self.raiz / prefixo).resolve()).as_posix()
            except ValueError:
                pass
        return None

    def de(self, item):
        """As fontes do item. Sem arquivo ligado, nenhuma: vazio não quer dizer todas."""
        return self.fontes(item["codigo"]) if item.get("codigo") else {}

    def liga(self, item, codigo):
        for c in codigo or []:
            if not self.fontes([c]):
                raise Nao(f"não há código em {c}")
        item["codigo"] = list(dict.fromkeys([*item.get("codigo", []), *(codigo or [])]))

    @staticmethod
    def anota(item, tipo, texto):
        item.setdefault("historico", []).append({"quando": time.strftime("%d/%m %H:%M"), "tipo": tipo, "texto": texto})

    @staticmethod
    def roda(comando):
        print(f"rodando: {comando}", flush=True)
        r = subprocess.run(comando, shell=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        dito = r.stdout.decode("utf8", "replace")
        print(dito[-1500:], flush=True)
        return r.returncode, dito

    def novo(self, id, nome, codigo, familia=None, peso=None, parte=None):
        if codigo and not self.fontes(codigo):
            raise Nao(f"{id}: não há código em {', '.join(codigo)}")
        itens = self.itens()
        antes = itens.get(id, {"estado": "falta", "tentativas": 0, "codigo": []})
        nome = nome or antes.get("nome")
        if not nome:
            raise Nao(f"{id}: item novo precisa do que se quer ver")
        itens[id] = {**antes, "nome": nome, "codigo": codigo or antes["codigo"]}
        itens[id].update({k: v for k, v in (("familia", familia), ("peso", peso), ("parte", parte)) if v})
        self.grava("itens.json", itens)

    def codigo(self, id, tem, onde=None, procurei=None):
        """Há código para isto? A resposta traz o lugar, ou o que se procurou."""
        itens, item = self.um(id)
        if tem:
            self.lugar(onde)
        elif not procurei:
            raise Nao("diga em --procurei as palavras e as pastas: sem isso, \"falta fazer\" é palpite")
        elif item["estado"] == "provado" and not self.mudou(item) or self.recusado(item) or item.get("corrigido"):
            raise Nao(f"{id}: já foi ao jogo, então tem código")
        item["feito"] = tem
        item["feito_como"] = onde if tem else f"procurei {procurei}"
        if not tem:
            item["estado"] = "falta"
        elif item["estado"] == "falta":
            item["estado"] = "sem prova"
        self.anota(item, "codigo", ("tem: " if tem else "não tem: ") + item["feito_como"])
        self.grava("itens.json", itens)

    def lugar(self, onde):
        achado = re.fullmatch(r"(.+):(\d+)", onde or "")
        lugar = achado and Path(self.raiz / achado[1])
        if not achado or not lugar.is_file() or not 0 < int(achado[2]) <= len(lugar.read_bytes().splitlines()):
            raise Nao("diga um lugar que exista no código: ARQUIVO:LINHA")
        return achado[1], lugar

    def importar(self, texto, prefixo, pesos, parte=None):
        """Põe na lista o que ela ainda não tem. O que já está nela não muda."""
        itens, familia, novos = self.itens(), "", 0
        for linha in texto.splitlines():
            if linha.startswith("#"):
                familia = linha.strip("# ").strip()
            partes = [c.strip().strip("*") for c in linha.strip().strip("|").split("|")]
            if len(partes) != 5 or not partes[0].isdigit():
                continue
            n, nome, onde, estado, regra = partes
            if estado not in ESTADOS:
                raise Nao(f"{n}: não conheço o estado {estado}")
            id = f"{prefixo}-{n}"
            if id in itens:
                continue
            achados = [pesos[r] for r in re.findall(r"\bR\w\b", regra) if r in pesos]
            itens[id] = {"estado": ESTADOS[estado], "tentativas": 0, "nome": nome, "onde": onde, "regra": regra, "familia": familia,
                         "codigo": [], "peso": min(achados, key=PESOS.index, default="visivel")}
            if parte:
                itens[id]["parte"] = parte
            novos += 1
        self.grava("itens.json", itens)
        return novos

    def pronto(self, ids, codigo, teste):
        for id in ids:
            item = self.um(id)[1]
            if item["estado"] in ("falhou", "nao-deu") and item["tentativas"]:
                raise Nao(f"{id}: já falhou no jogo. O caminho é `causa` e `conserto`")
            if item["estado"] == "provado" and not self.mudou(item):
                raise Nao(f"{id}: já está provado")
            self.liga(dict(item), codigo)
        saida, dito = self.roda(teste)
        if saida:
            raise Nao("o teste não passou")
        self.rodou_algum(dito)
        itens = self.itens()
        for id in ids:
            self.liga(itens[id], codigo)
            if not itens[id]["codigo"]:
                raise Nao(f"{id}: diga em --codigo os arquivos dele")
            if self.recusado(itens[id]):
                self.corrige(itens[id])
            itens[id].update(estado="pronto", teste=teste, feito=True)
        self.grava("itens.json", itens)

    @staticmethod
    def rodou_algum(dito):
        """Um filtro que não acha nenhum teste também sai com 0."""
        contas = re.findall(r"(\d+) passed", dito)
        if contas and not any(map(int, contas)):
            raise Nao("nenhum teste rodou: confira o nome no comando")

    def mudou(self, item):
        """O código desta parte mudou depois da prova?"""
        return item["estado"] == "provado" and "marca" in item and self.de(item) != item["marca"]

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

    def pedir(self, quem, ids, roteiro: Path, ensaio, motivo=None):
        """O bilhete, ou tudo o que falta, de uma vez."""
        # O bilhete vale para o que foi pedido nele: um pedido novo, mesmo recusado, anula o velho.
        self.anula(quem)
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
            falhas = item.get("falhas", item["tentativas"])
            if falhas >= item.get("revisar", REVISAR):
                faltas.append(f"{id}: {falhas} falhas ao todo. Antes de outra, `revisao` de quem não tentou: talvez o teste, e não o código, esteja errado")
            elif item.get("espera"):
                faltas.append(f"{id}: a causa está anotada, e falta o `conserto` com o mesmo teste passando")
            elif item["tentativas"] >= TENTATIVAS and not item.get("suspeita"):
                faltas.append(f"{id}: já foram {item['tentativas']} tentativas. Ache a causa no código e anote com `causa`")
            if item["estado"] in CRUS:
                faltas.append(f"{id}: falta `pronto`, com os arquivos dele e o teste passando")
            if not item.get("codigo"):
                faltas.append(f"{id}: não diz que arquivos são dele")
                continue
            if versao:
                agora = self.fontes(item["codigo"])
                velhos = [n for n, marca in agora.items() if versao["fontes"].get(n) != marca]
                if velhos:
                    faltas.append(f"{id}: a versão da rodada não tem a mudança em {velhos[0]}" + (f" e mais {len(velhos) - 1}" if velhos[1:] else ""))
        # A família vai inteira, e uma abertura não é de um item só quando há outros esperando.
        if not motivo:
            familias = {itens[i].get("familia") for i in ids if i in itens} - {None, ""}
            crus = [i for i, v in itens.items() if i not in ids and v.get("familia") in familias and v["estado"] in CRUS]
            if crus:
                faltas.append(f"a família não está inteira: {len(crus)} sem `pronto` ({', '.join(crus[:6])}). Termine, ou diga em --motivo por que não esperar")
            esperam = [i for i, v in itens.items() if i not in ids and v["estado"] == "pronto"]
            if esperam:
                faltas.append(f"também esperam o jogo: {', '.join(esperam[:12])}. Leve junto, ou diga em --motivo por que não")
        if not roteiro.is_file():
            faltas.append(f"não achei o roteiro {roteiro}")
        elif b"\0" in roteiro.read_bytes():
            faltas.append(f"o roteiro {roteiro} está estragado")
        else:
            dito = roteiro.read_text("utf8", "replace")
            sem = [i for i in ids if not re.search(rf"PREMISSA\W+{re.escape(i)}(?![\w-])", dito)]
            if sem:
                faltas.append(f"o roteiro não confere a situação de {', '.join(sem)}: falta a linha \"PREMISSA {sem[0]}\", que diz se ela existe mesmo antes de julgar")
        # O ensaio por último: só vale a pena com o resto certo.
        if not faltas and (not ensaio or subprocess.run(ensaio, shell=True).returncode):
            faltas.append("o roteiro não passou no ensaio sem o jogo" if ensaio else "falta o ensaio do roteiro sem o jogo")
        if faltas:
            raise Nao("\n".join(faltas))
        self.grava(f"bilhete-{quem}.json", {"hora": time.time(), "itens": ids, "motivo": motivo, "pastas": list(versao["arquivos"])})

    def anula(self, quem):
        self.grava(f"bilhete-{quem}.json", None)

    def bilhete(self, quem):
        b = self.le(f"bilhete-{quem}.json", None)
        if not b or time.time() - b["hora"] > VALE_S:
            raise Nao(f"{quem} não tem bilhete: use `python tools/abertura.py pedir`")
        return b

    def resultado(self, id, deu, prova, premissa=None):
        itens, item = self.um(id)
        if not prova:
            raise Nao("sem prova não há resultado")
        if deu == "falhou" and not premissa:
            raise Nao("o que mostra que a situação existiu? Diga em --premissa. Se ela não existiu, é `nao-deu`: o erro é do roteiro, e não do código")
        if deu == "mediu" and not item.get("suspeita"):
            raise Nao("só mede quem anotou antes a `suspeita`, com a resposta que a derrubaria")
        item["prova"] = prova
        item["quando"] = time.strftime("%d/%m %H:%M")
        self.anota(item, deu, prova + (f" | a situação: {premissa}" if premissa else ""))
        item.pop("suspeita", None)
        if deu == "provado":
            if not item.get("codigo"):
                raise Nao(f"{id}: não diz que arquivos são dele")
            versao = self.le("versao.json", None) or {"fontes": self.fontes()}
            marca = {n: versao["fontes"][n] for n in self.de(item) if n in versao["fontes"]}
            item.update(estado="provado", tentativas=0, falhas=0, marca=marca)
            for k in ("causa", "espera", "revisar", "recusado", "corrigido"):
                item.pop(k, None)
        elif deu == "mediu":
            self.conta(item, "medidas")
        else:
            if deu == "falhou":
                self.conta(item, "recusas")
                if item.pop("corrigido", None):
                    self.conta(item, "sem_efeito")
                item["recusado"] = True
            else:
                self.conta(item, "perdidas")
            # Erro do roteiro também gasta uma abertura.
            item.update(estado=deu, falhas=item.get("falhas", item["tentativas"]) + 1, tentativas=item["tentativas"] + 1)
        self.grava("itens.json", itens)
        return item

    def causa(self, id, texto, onde, teste=None, erro=None, medida=None, sem_teste=None):
        self.um(id)
        arquivo, lugar = self.lugar(onde)
        if teste:
            if not erro:
                raise Nao("diga em --erro o texto da falha que o teste mostra: um erro de compilação não prova a causa")
            saida, dito = self.roda(teste)
            if not saida:
                raise Nao("o teste passa com o defeito ainda no código: ele não mostra esta causa. Se for só uma ideia, use `suspeita`")
            if erro not in dito:
                raise Nao(f"o teste falhou por outro motivo: não achei \"{erro}\" no que ele disse")
        elif not (sem_teste and medida and (self.raiz / medida).is_file()):
            raise Nao("a causa precisa de um teste que falhe agora (--teste e --erro). Se teste nenhum a mostra, a medida do jogo que a mostra "
                      "(--medida ARQUIVO) e o porquê (--sem-teste). Se for só uma ideia, use `suspeita`")
        itens, item = self.um(id)
        dentro = self.dentro(arquivo)
        if dentro and self.fontes([dentro]):
            self.liga(item, [dentro])
        prova = f"teste: {teste}" if teste else f"medida: {medida}; sem teste porque {sem_teste}"
        item.update(causa=f"{texto} ({onde})", espera={"teste": teste, "arquivo": str(lugar), "antes": hashlib.sha256(lugar.read_bytes()).hexdigest(), "fontes": self.fontes()})
        self.anota(item, "causa", f"{item['causa']} | {prova}")
        self.grava("itens.json", itens)

    def conserto(self, id, codigo=None):
        espera = self.um(id)[1].get("espera")
        if not espera:
            raise Nao(f"{id}: anote antes a `causa`, com o teste que falha")
        agora = self.fontes()
        mudados = [n for n in agora if espera["fontes"].get(n) != agora[n]]
        if not mudados and hashlib.sha256(Path(espera["arquivo"]).read_bytes()).hexdigest() == espera["antes"]:
            raise Nao("nada mudou desde a causa")
        if espera["teste"]:
            saida, dito = self.roda(espera["teste"])
            if saida:
                raise Nao("o teste da causa ainda falha")
            self.rodou_algum(dito)
        itens, item = self.um(id)
        self.liga(item, codigo)
        # Uma abertura, e não duas: a causa já era para estar certa.
        if self.recusado(item):
            self.corrige(item)
        item.update(estado="pronto", tentativas=TENTATIVAS - 1, feito=True)
        item.pop("espera")
        self.anota(item, "conserto", ", ".join(item["codigo"]))
        self.grava("itens.json", itens)
        dele = self.de(item)
        return [n for n in mudados if n not in dele]

    def suspeita(self, id, texto, descarta):
        itens, item = self.um(id)
        item["suspeita"] = f"{texto} | derruba: {descarta}"
        self.anota(item, "suspeita", item["suspeita"])
        self.grava("itens.json", itens)

    def revisao(self, id, arquivo: Path):
        itens, item = self.um(id)
        if not arquivo.is_file() or len(arquivo.read_text("utf8", "replace")) < 300:
            raise Nao("a revisão é um arquivo: cada coisa que se deu por certa, como se sabe, o que já foi descartado e a causa que sobra")
        item["revisar"] = item.get("falhas", item["tentativas"]) + TENTATIVAS
        self.anota(item, "revisao", str(arquivo))
        self.grava("itens.json", itens)

    def tirar(self, id, motivo):
        """Quem decide é a pessoa. Nada se perde: o item vai inteiro para o arquivo dos que saíram."""
        if not (motivo or "").strip():
            raise Nao("diga em --motivo por que ele sai")
        itens, item = self.um(id)
        self.anota(item, "tirado", motivo)
        fora = self.le("fora.json", {})
        fora[id] = item
        self.grava("fora.json", fora)
        del itens[id]
        self.grava("itens.json", itens)

    @staticmethod
    def conta(item, qual):
        item[qual] = item.get(qual, 0) + 1

    @staticmethod
    def recusado(item):
        return bool(item.get("recusado")) or item["estado"] == "falhou"

    @staticmethod
    def corrige(item):
        """O conserto está no código. Se ele não resolver, conta."""
        item.pop("recusado", None)
        item["corrigido"] = True

    def situacao(self, item):
        if item["estado"] == "provado" and not self.mudou(item):
            return "provado"
        if self.recusado(item):
            return "recusado"
        if item.get("corrigido"):
            return "corrigido, falta testar"
        if item["estado"] == "falta" or item.get("feito") is False:
            return "falta fazer"
        if item.get("feito") or item["estado"] in ("provado", "pronto", "nao-deu", "visto antes"):
            return "feito, falta testar"
        return "não se sabe"

    def nota(self, item):
        """O que a situação não diz: as contas, e se já foi visto."""
        dito = [CONTAS[k][item[k] > 1].format(item[k]) for k in CONTAS if item.get(k)]
        if self.mudou(item):
            dito.append("já foi provado, e o código mudou depois")
        if item["estado"] == "visto antes":
            dito.append("visto numa versão anterior")
        return "; ".join(dito)

    def placar(self):
        """Por peso, quantos em cada situação."""
        conta = {}
        for i in self.itens().values():
            linha = conta.setdefault(i.get("peso", "visivel"), {})
            e = self.situacao(i)
            linha[e] = linha.get(e, 0) + 1
        return {p: {e: conta[p][e] for e in SITUACOES if e in conta[p]} for p in PESOS if p in conta}

    def documento(self):
        linhas = ["# O estado de cada item", "", f"Feito por `tools/abertura.py documento` em {time.strftime('%d/%m/%Y %H:%M')}. Não edite à mão: mude na ferramenta.", ""]
        for p, c in self.placar().items():
            linhas.append(f"- **{p}:** " + "; ".join(f"{n} {e}" for e, n in c.items()))
        partes = {}
        for id, i in self.itens().items():
            partes.setdefault(i.get("parte") or "Geral", {}).setdefault(self.situacao(i), []).append((id, i))
        limpa = lambda t: str(t or "").replace("|", "/").replace("\n", " ")
        for parte, dela in partes.items():
            linhas += ["", f"## {parte}"]
            for e in SITUACOES:
                if e in dela:
                    linhas += ["", f"### {e[0].upper()}{e[1:]} ({len(dela[e])})", "", "| Item | O quê | Família | Peso | Tentativas | Prova, causa ou lugar |", "| --- | --- | --- | --- | --- | --- |"]
                    linhas += [f"| {id} | {limpa(i['nome'])} | {limpa(i.get('familia'))} | {i.get('peso', 'visivel')} | {self.nota(i)} | {limpa(i.get('causa') or i.get('prova') or i.get('feito_como') or i.get('regra'))} |" for id, i in dela[e]]
        return "\n".join(linhas) + "\n"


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
        roteiro.write_text("# PREMISSA porta\n# PREMISSA vr-1\n# PREMISSA vr-2\n")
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
        em = lambda id="porta": (mesa.situacao(mesa.um(id)[1]), mesa.nota(mesa.um(id)[1]))
        assert em() == ("falta fazer", "")
        nega("falta `pronto`", mesa.pedir, "a", ["porta"], roteiro, bom)
        mesa.pronto(["porta"], None, bom)
        assert em() == ("feito, falta testar", "")
        nega("não há a versão", mesa.pedir, "a", ["porta"], roteiro, bom)
        nega("não compilou", mesa.versao, [dll], ruim)
        mesa.versao([dll], bom)
        nega("não passou no ensaio", mesa.pedir, "a", ["porta"], roteiro, ruim)
        nega("falta o ensaio", mesa.pedir, "a", ["porta"], roteiro, None)
        nega("não tem bilhete", mesa.bilhete, "a")
        mesa.pedir("a", ["porta"], roteiro, bom)
        mesa.bilhete("a")
        nega("não tem bilhete", mesa.bilhete, "b")
        nega("a lista está vazia", mesa.pedir, "a", [], roteiro, None)
        nega("não tem bilhete", mesa.bilhete, "a")
        # Provado não se repete, até o código dele mudar; e aí a versão da rodada precisa ter a mudança.
        mesa.resultado("porta", "provado", "foto.png")
        nega("já está provado", mesa.pedir, "a", ["porta"], roteiro, bom)
        outra.write_text("dois\n")
        nega("já está provado", mesa.pedir, "a", ["porta"], roteiro, bom)
        porta.write_text("dois\n")
        assert em() == ("feito, falta testar", "já foi provado, e o código mudou depois")
        nega("não tem a mudança em bridge/porta.rs", mesa.pedir, "a", ["porta"], roteiro, bom)
        mesa.versao([dll], bom)
        mesa.pedir("a", ["porta"], roteiro, bom)
        # Duas tentativas, e depois só com a causa.
        mesa.resultado("porta", "nao-deu", "o roteiro errou")
        mesa.pedir("a", ["porta"], roteiro, bom)
        nega("--premissa", mesa.resultado, "porta", "falhou", "foto.png")
        nega("anotou antes a `suspeita`", mesa.resultado, "porta", "mediu", "a trava lida")
        mesa.resultado("porta", "falhou", "foto.png", "ela estava trancada")
        assert em() == ("recusado", "recusado 1 vez; 1 abertura perdida")
        nega("já foram 2 tentativas", mesa.pedir, "a", ["porta"], roteiro, bom)
        nega("já falhou no jogo", mesa.pronto, ["porta"], ["bridge/porta.rs"], bom)
        # Uma ideia dá uma abertura para medir, e não zera a conta.
        mesa.suspeita("porta", "a trava", "a trava está solta")
        mesa.pedir("a", ["porta"], roteiro, bom)
        mesa.resultado("porta", "nao-deu", "não mediu")
        # A abertura perdida não apaga que o jogo a recusou, e a que só mede não conta como falha.
        assert em() == ("recusado", "recusado 1 vez; 2 aberturas perdidas")
        mesa.suspeita("porta", "a trava", "a trava está solta")
        mesa.resultado("porta", "mediu", "a trava lida")
        assert em() == ("recusado", "recusado 1 vez; 2 aberturas perdidas; 1 só para medir")
        nega("já foi ao jogo", mesa.codigo, "porta", False, None, "porta em bridge")
        nega("já foram 3 tentativas", mesa.pedir, "a", ["porta"], roteiro, bom)
        # A causa: o teste falha antes, pelo motivo certo, e passa depois.
        teste = f'"{sys.executable}" -c "s=open(r\'{outra}\').read(); print(\'trava solta\'); exit(s!=\'certo\')"'
        nega("diga um lugar", mesa.causa, "porta", "a trava", "bridge/porta.rs:9", teste, "trava solta")
        nega("precisa de um teste", mesa.causa, "porta", "a trava", "bridge/outra.rs:1")
        nega("ele não mostra esta causa", mesa.causa, "porta", "a trava", "bridge/outra.rs:1", bom, "trava solta")
        nega("por outro motivo", mesa.causa, "porta", "a trava", "bridge/outra.rs:1", teste, "não abriu")
        nega("anote antes a `causa`", mesa.conserto, "porta")
        mesa.causa("porta", "a trava", "bridge/outra.rs:1", teste, "trava solta")
        nega("falta o `conserto`", mesa.pedir, "a", ["porta"], roteiro, bom)
        nega("nada mudou", mesa.conserto, "porta")
        outra.write_text("quase")
        nega("ainda falha", mesa.conserto, "porta")
        outra.write_text("certo")
        assert mesa.conserto("porta") == []
        assert em()[0] == "corrigido, falta testar"
        # O arquivo da causa passou a ser do item: a versão velha não serve.
        nega("não tem a mudança em bridge/outra.rs", mesa.pedir, "a", ["porta"], roteiro, bom)
        mesa.versao([dll], bom)
        mesa.pedir("a", ["porta"], roteiro, bom)
        # Uma abertura só depois do conserto; na quarta falha, a revisão de quem não tentou.
        mesa.resultado("porta", "falhou", "foto.png", "ela estava trancada")
        assert em() == ("recusado", "recusado 2 vezes; 1 conserto não resolveu; 2 aberturas perdidas; 1 só para medir")
        nega("4 falhas ao todo", mesa.pedir, "a", ["porta"], roteiro, bom)
        nega("a revisão é um arquivo", mesa.revisao, "porta", casa / "nada.md")
        (casa / "revisao.md").write_text("x" * 300)
        mesa.revisao("porta", casa / "revisao.md")
        nega("já foram 2 tentativas", mesa.pedir, "a", ["porta"], roteiro, bom)
        mesa.suspeita("porta", "o trinco", "o trinco está solto")
        mesa.pedir("a", ["porta"], roteiro, bom)
        # A lista inteira, a família inteira.
        tabela = "### Veículos\n| Nº | O quê | Onde | Em VR | Regra |\n| 1 | Barco | lago | sem prova | R1 + R5 |\n| 2 | Trem | mina | **errado** | R7 |\n"
        mesa.novo("sai", "o que a pessoa dispensou", [])
        nega("--motivo", mesa.tirar, "sai", " ")
        mesa.tirar("sai", "o jogo já faz")
        assert "sai" not in mesa.itens() and mesa.le("fora.json", {})["sai"]["historico"][-1]["texto"] == "o jogo já faz"
        assert mesa.importar(tabela, "vr", {"R5": "trava", "R7": "acabamento"}) == 2 and mesa.importar(tabela, "vr", {}) == 0
        assert mesa.placar()["trava"] == {"não se sabe": 1} and mesa.placar()["acabamento"] == {"recusado": 1}
        nega("diga um lugar", mesa.codigo, "vr-1", True)
        nega("é palpite", mesa.codigo, "vr-1", False)
        mesa.codigo("vr-1", False, None, "barco em bridge")
        assert em("vr-1")[0] == "falta fazer"
        mesa.codigo("vr-1", True, "bridge/porta.rs:1")
        assert em("vr-1")[0] == "feito, falta testar"
        nega("falta `pronto`", mesa.pedir, "a", ["vr-1"], roteiro, bom)
        nega("o teste não passou", mesa.pronto, ["vr-1"], ["bridge/porta.rs"], ruim)
        nega("nenhum teste rodou", mesa.pronto, ["vr-1"], ["bridge/porta.rs"], "echo 0 passed")
        nega("a família não está inteira", mesa.pedir, "a", ["vr-2"], roteiro, bom)
        mesa.pronto(["vr-1"], ["bridge/porta.rs"], "echo 3 passed")
        nega("também esperam o jogo: vr-1", mesa.pedir, "a", ["porta"], roteiro, bom)
        mesa.pedir("a", ["porta"], roteiro, bom, "o outro derruba o jogo")
        mesa.pedir("a", ["porta", "vr-1"], roteiro, bom)
        assert "| vr-1 | Barco | Veículos | trava |" in mesa.documento() and "### Recusado (2)" in mesa.documento()
        # Um arquivo trocado depois, e um roteiro que a luz apagou.
        (dll / "sala.exe").write_text("velha")
        nega("mudaram depois de prontos", mesa.pedir, "a", ["porta"], roteiro, bom)
        (dll / "sala.exe").unlink()
        roteiro.write_bytes(b"\0" * 9)
        nega("está estragado", mesa.pedir, "a", ["porta"], roteiro, bom)
        roteiro.write_text("# PREMISSA porta-2\n")
        nega("não confere a situação de porta", mesa.pedir, "a", ["porta"], roteiro, bom)
        roteiro.write_text("# PREMISSA porta\n# PREMISSA vr-1\n# PREMISSA vr-2\n")
        muda = f'"{sys.executable}" -c "open(r\'{porta}\',\'w\').write(\'tres\')"'
        nega("mudou enquanto compilava", mesa.versao, [dll], muda)
        nega("sem prova", mesa.resultado, "porta", "provado", "")
        # Provado, as contas ficam: elas dizem quanto custou.
        mesa.versao([dll], bom)
        mesa.resultado("porta", "provado", "foto.png")
        assert em() == ("provado", "recusado 2 vezes; 1 conserto não resolveu; 2 aberturas perdidas; 1 só para medir")
        # O código do jogo, no repositório ao lado, conta igual.
        ao_lado = casa / "modbridge-conectores/conectores/jogo/chefe.rs"
        ao_lado.parent.mkdir(parents=True)
        ao_lado.write_text("um\n")
        subprocess.run(["git", "init", "-q", str(casa / "modbridge-conectores")], check=True)
        nome = f"{VIZINHO}/conectores/jogo/chefe.rs"
        assert mesa.dentro(ao_lado) == nome and mesa.dentro(casa / "roteiro.py") is None
        mesa.novo("chefe", "o chefe cai", [nome])
        mesa.pronto(["chefe"], None, bom)
        mesa.versao([dll], bom)
        mesa.resultado("chefe", "provado", "foto.png")
        assert em("chefe")[0] == "provado"
        ao_lado.write_text("dois\n")
        assert em("chefe") == ("feito, falta testar", "já foi provado, e o código mudou depois")
    finally:
        shutil.rmtree(casa, ignore_errors=True)
    print("ok")


def main():
    if sys.argv[1:] == ["--conferir"]:
        return conferir()
    sys.stdout.reconfigure(encoding="utf8")
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    s = p.add_subparsers(dest="faz", required=True)
    a = s.add_parser("item"); a.add_argument("id"); a.add_argument("nome", nargs="?"); a.add_argument("--codigo", nargs="+"); a.add_argument("--familia"); a.add_argument("--peso", choices=PESOS); a.add_argument("--parte")
    a = s.add_parser("codigo"); a.add_argument("id"); a.add_argument("tem", choices=["sim", "nao"]); a.add_argument("--onde"); a.add_argument("--procurei")
    a = s.add_parser("importar"); a.add_argument("arquivo", type=Path); a.add_argument("--prefixo", required=True); a.add_argument("--pesos", default=""); a.add_argument("--parte")
    a = s.add_parser("lista"); a.add_argument("--familia"); a.add_argument("--parte"); a.add_argument("--tudo", action="store_true")
    s.add_parser("perdas")
    a = s.add_parser("ficha"); a.add_argument("id")
    a = s.add_parser("documento"); a.add_argument("saida", type=Path)
    a = s.add_parser("pronto"); a.add_argument("ids"); a.add_argument("--codigo", nargs="+"); a.add_argument("--teste", required=True)
    a = s.add_parser("versao"); a.add_argument("pastas", type=Path, nargs="+"); a.add_argument("--construir")
    a = s.add_parser("pedir"); a.add_argument("quem"); a.add_argument("--itens", required=True); a.add_argument("--roteiro", type=Path, required=True); a.add_argument("--ensaio"); a.add_argument("--motivo")
    a = s.add_parser("bilhete"); a.add_argument("quem")
    a = s.add_parser("resultado"); a.add_argument("id"); a.add_argument("deu", choices=["provado", "falhou", "nao-deu", "mediu"]); a.add_argument("--prova", required=True); a.add_argument("--premissa")
    a = s.add_parser("causa"); a.add_argument("id"); a.add_argument("texto"); a.add_argument("--onde", required=True); a.add_argument("--teste"); a.add_argument("--erro"); a.add_argument("--medida"); a.add_argument("--sem-teste")
    a = s.add_parser("conserto"); a.add_argument("id"); a.add_argument("--codigo", nargs="+")
    a = s.add_parser("suspeita"); a.add_argument("id"); a.add_argument("texto"); a.add_argument("--descarta", required=True)
    a = s.add_parser("tirar"); a.add_argument("id"); a.add_argument("--motivo", required=True)
    a = s.add_parser("revisao"); a.add_argument("id"); a.add_argument("arquivo", type=Path)
    o = p.parse_args()
    mesa = Mesa(Path(os.environ.get("MODBRIDGE_ABERTURA") or RAIZ.parent / "modbridge-testes/abertura"))
    try:
        if o.faz == "item":
            mesa.novo(o.id, o.nome, o.codigo, o.familia, o.peso, o.parte)
        elif o.faz == "codigo":
            mesa.codigo(o.id, o.tem == "sim", o.onde, o.procurei)
            print(mesa.situacao(mesa.um(o.id)[1]))
        elif o.faz == "importar":
            pesos = dict(p.split("=") for p in o.pesos.split(",") if p)
            if set(pesos.values()) - set(PESOS):
                raise Nao(f"os pesos são {', '.join(PESOS)}")
            print(f"{mesa.importar(o.arquivo.read_text('utf8'), o.prefixo, pesos, o.parte)} itens novos na lista")
        elif o.faz == "lista":
            # Sem --tudo, o que ainda não começou aparece só na conta.
            for id, i in sorted(mesa.itens().items(), key=lambda x: (SITUACOES.index(mesa.situacao(x[1])), x[0])):
                if o.familia and o.familia.lower() not in i.get("familia", "").lower() or o.parte and o.parte.lower() != i.get("parte", "").lower():
                    continue
                if not (o.tudo or o.familia or o.parte) and i.get("familia") and (i["estado"] in CRUS or mesa.situacao(i) == "provado"):
                    continue
                nota = mesa.nota(i)
                print(f"{mesa.situacao(i)}{f' ({nota})' if nota else ''} | {id} | {i['nome']}" + "".join(f" | {k}: {i[k]}" for k in ("prova", "causa", "suspeita") if i.get(k)))
            print("\nPlacar (trava e visivel seguram a versão):")
            for p, c in mesa.placar().items():
                print(f"  {p}: " + "; ".join(f"{n} {e}" for e, n in c.items()))
        elif o.faz == "ficha":
            i = mesa.um(o.id)[1]
            print(f"{mesa.situacao(i)} | {mesa.nota(i) or 'nenhuma tentativa'} | {i['nome']} | arquivos: {', '.join(i.get('codigo', [])) or 'nenhum'}")
            for h in i.get("historico", []):
                print(f"  {h['quando']} {h['tipo']}: {h['texto']}")
        elif o.faz == "perdas":
            fila = perdas({**mesa.le("fora.json", {}), **mesa.itens()})
            for q, lugar, como, m, ids in fila:
                if como != "valeu":
                    print(f"{q} | {como} | {m:.0f} min | {', '.join(ids)} | {lugar}")
            for como in ("valeu", "em parte", "perdida"):
                deste = [m for _, _, c, m, _ in fila if c == como]
                print(f"{como}: {len(deste)} aberturas, {sum(deste):.0f} min")
        elif o.faz == "documento":
            o.saida.write_text(mesa.documento(), "utf8")
        elif o.faz == "pronto":
            mesa.pronto(o.ids.split(","), o.codigo, o.teste)
            print("pronto para o jogo")
        elif o.faz == "versao":
            print(f"versão da rodada pronta: {mesa.versao(o.pastas, o.construir)} arquivos")
        elif o.faz == "pedir":
            mesa.pedir(o.quem, [i for i in o.itens.split(",") if i], o.roteiro, o.ensaio, o.motivo)
            print("pode abrir; o bilhete vale 15 minutos")
        elif o.faz == "bilhete":
            print(", ".join(mesa.bilhete(o.quem)["itens"]))
        elif o.faz == "resultado":
            i = mesa.resultado(o.id, o.deu, o.prova, o.premissa)
            if i["tentativas"] >= TENTATIVAS:
                print(f"{o.id}: {i['tentativas']} tentativas. Pare de repetir e ache a causa no código.")
        elif o.faz == "causa":
            mesa.causa(o.id, o.texto, o.onde, o.teste, o.erro, o.medida, o.sem_teste)
            print("causa anotada. Conserte e rode `conserto`")
        elif o.faz == "conserto":
            fora = mesa.conserto(o.id, o.codigo)
            print("consertado no código: vale uma abertura")
            if fora:
                print(f"mudaram e não são deste item: {', '.join(fora[:10])}. Se forem do conserto, use `item ID --codigo`, com todos os arquivos dele")
        elif o.faz == "suspeita":
            mesa.suspeita(o.id, o.texto, o.descarta)
            print("vale uma abertura, só para medir")
        elif o.faz == "tirar":
            mesa.tirar(o.id, o.motivo)
            print("fora da lista")
        else:
            mesa.revisao(o.id, o.arquivo)
    except Nao as e:
        print(f"NÃO:\n{e}")
        sys.exit(1)


if __name__ == "__main__":
    main()
