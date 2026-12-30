"""Diz quais partes da CI os arquivos alterados podem afetar. Usado por .github/workflows/ci.yml.

    python tools/partes-ci.py --tudo                roda tudo (versão, ou à mão)
    git diff --name-only A B | python tools/partes-ci.py

Escreve uma linha nome=valor por saída. Na dúvida, roda: um arquivo que ninguém reconhece roda tudo, e um crate novo cai na parte "resto".
Testes: python tools/partes-ci.py --conferir
"""
import fnmatch
import json
import re
import sys
import tomllib
from pathlib import Path

RAIZ = Path(__file__).resolve().parent.parent

# Partes do Rust, cada uma numa máquina. Uma parte roda sempre inteira: com menos crates, o cargo escolheria outras features e o cache não serviria.
PARTES = {
    "imagem": ["mb-vr-d3d12"],
    "headset": ["mb-vr-d3d12"],
    "jogos": ["mb-darksouls3-*", "mb-re4-*", "mb-adapter-re4-2005", "mb-cyberpunk-dll", "mb-adapter-cyberpunk"],
    "cyberpunk": ["mb-cyberpunk-*"],
    "bridge": ["modbridge-bridge-app", "mb-script"],
}
ALVOS = {"imagem": " --lib", "headset": " --test *"}
# O que os testes de integração do host executam.
EXECUTAVEIS = {"modbridge-bridge-app", "mb-script"}

# Nada testa estes arquivos.
SEM_TESTE = [
    "*.md", "LICENSE", "LICENCAS-DEPENDENCIAS.txt", ".gitignore", ".gitattributes", ".editorconfig", "blockbench/*", ".claude/*",
    ".github/CODEOWNERS", ".github/ISSUE_TEMPLATE/*", ".github/workflows/versao.yml", "tools/LEIA-ME*", "tools/licencas/*",
    "tools/gerar-licencas.py", "tools/abertura.py", "tools/janela-isolada.ps1", "tools/sem-som.ps1", "tools/pacote.ps1", "tools/conferir-pacote.ps1", "tools/publish.ps1", "tools/ModBridge-portatil.cmd",
]


def crates():
    """nome -> (pasta, crates de que depende)"""
    bridge = RAIZ / "bridge"
    raiz = tomllib.loads((bridge / "Cargo.toml").read_text("utf-8"))
    achados = {}
    for membro in raiz["workspace"]["members"]:
        dados = tomllib.loads((bridge / membro / "Cargo.toml").read_text("utf-8"))
        deps = set()
        for tabela in [dados, *dados.get("target", {}).values()]:
            for tipo in ("dependencies", "dev-dependencies", "build-dependencies"):
                for apelido, valor in tabela.get(tipo, {}).items():
                    deps.add(valor.get("package", apelido) if isinstance(valor, dict) else apelido)
        achados[dados["package"]["name"]] = (f"bridge/{membro}/", deps)
    # Um crate pode embutir arquivos de outro sem depender dele (include_bytes!).
    for nome, (pasta, deps) in achados.items():
        for fonte in (RAIZ / pasta).rglob("*.rs"):
            for alvo in re.findall(r'include(?:_str|_bytes)?!\(\s*"(\.\./[^"]+)"', fonte.read_text("utf-8")):
                dono = dono_de((fonte.parent / alvo).resolve().relative_to(RAIZ).as_posix(), achados)
                if dono:
                    deps.add(dono)
    return {nome: (pasta, deps & achados.keys()) for nome, (pasta, deps) in achados.items()}


def dono_de(arquivo, todos):
    donos = [nome for nome, (pasta, _) in todos.items() if arquivo.startswith(pasta)]
    return max(donos, key=lambda nome: len(todos[nome][0]), default=None)


def dividir(todos):
    """parte -> crates; "resto" é o que as outras não rodam."""
    partes, livres = {}, set(todos)
    for parte, nomes in PARTES.items():
        origem = set(todos) if parte in ALVOS else livres
        partes[parte] = {c for c in origem if any(fnmatch.fnmatchcase(c, n) for n in nomes)}
        if not partes[parte]:
            raise SystemExit(f"a parte '{parte}' não tem nenhum crate")
        livres = livres - partes[parte]
    partes["resto"] = livres
    return partes


def escolher(arquivos, tudo=False):
    todos = crates()
    mudou, sim = set(), set()
    outras = {"unidade", "integracao", "minecraft", "skyrim", "avatar"}
    for a in arquivos:
        if a.startswith("bridge/"):
            dono = dono_de(a, todos)
            mudou |= {dono} if dono else set(todos)
            if dono == "mb-media":
                sim.add("unidade")  # os testes de áudio do host leem a fala gravada dele
        elif a.startswith("proto/"):
            mudou |= {"mb-proto", "mb-shim"}
            sim |= {"unidade", "integracao", "minecraft", "skyrim"}
        elif a.startswith("host/") or a in ("global.json", "tools/testes-host.ps1"):
            sim |= {"unidade", "integracao"}
        elif a.startswith("docs/"):
            sim.add("unidade")  # o host embute os guias
        elif a.startswith("conectores/") and not a.endswith(".md"):
            mudou.add("modbridge-bridge-app")  # o jogo de mentira do bridge anuncia o que o manifesto diz
            sim |= {"unidade", "integracao"}
        elif a.startswith("conectores/"):
            pass
        elif a.startswith("games/minecraft/"):
            sim.add("minecraft")
        elif a.startswith("games/skyrim/"):
            sim |= {"skyrim", "unidade"}
        elif a.startswith("games/"):
            pass
        elif a.startswith("tools/mb-esp/"):
            sim |= {"skyrim", "unidade", "integracao"}
        elif a.startswith("tools/mb-avatar/"):
            sim |= {"avatar", "unidade"}
        elif a.startswith("tools/mb-blender/"):
            sim.add("unidade")
        elif not any(fnmatch.fnmatchcase(a, n) for n in SEM_TESTE):
            tudo = True
    if tudo:
        mudou, sim = set(todos), set(outras)
    # Quem usa o que mudou também mudou.
    while novos := {c for c, (_, deps) in todos.items() if deps & mudou} - mudou:
        mudou |= novos
    if mudou & EXECUTAVEIS:
        sim.add("integracao")

    rust = [
        {"parte": parte, "testes": " ".join(f"-p {c}" for c in sorted(lista)) + ALVOS.get(parte, "")}
        for parte, lista in dividir(todos).items()
        if lista & mudou
    ]
    dotnet = ["unidade"] * ("unidade" in sim) + ["exemplos", "linguagens", "ia", "resto"] * ("integracao" in sim)
    return {
        "rust": rust,
        "dotnet": dotnet,
        "ponte": bool(dotnet),  # a unidade também usa o motor de scripts
        "minecraft": "minecraft" in sim,
        "skyrim": "skyrim" in sim,
        "avatar": "avatar" in sim,
    }


def conferir():
    todos = crates()
    partes = dividir(todos)
    assert set().union(*partes.values()) == set(todos), "um crate ficou de fora"
    nomes = lambda *a: [r["parte"] for r in escolher(a)["rust"]]
    completo = escolher([], tudo=True)
    assert [r["parte"] for r in completo["rust"]] == list(partes) and len(completo["dotnet"]) == 5
    assert escolher(["arquivo-novo.xyz"]) == completo
    assert escolher([".github/workflows/ci.yml"]) == completo
    assert nomes("bridge/Cargo.lock") == list(partes)
    nada = escolher(["README.md", "games/re4/README.md", ".claude/settings.json"])
    assert not any(nada.values()), nada
    assert nomes("bridge/adapters/re4/dll/src/lib.rs") == ["jogos"]
    assert not escolher(["bridge/adapters/re4/dll/src/lib.rs"])["dotnet"]
    assert {"imagem", "headset", "jogos"} <= set(nomes("bridge/crates/mb-vr-d3d12/src/hud.rs"))
    assert nomes("conectores/darksouls3/manifest.json") == ["bridge"]
    assert escolher(["conectores/darksouls3/faixa.svg"])["dotnet"]
    assert escolher(["bridge/crates/mb-proto/build.rs"])["ponte"]
    so_docs = escolher(["docs/TESTING.md"])
    assert so_docs["dotnet"] == ["unidade"] and not so_docs["rust"] and so_docs["ponte"]
    assert escolher(["games/minecraft/build.gradle"]) == {**nada, "minecraft": True}
    print("ok")


if __name__ == "__main__":
    if "--conferir" in sys.argv:
        conferir()
    else:
        tudo = "--tudo" in sys.argv
        saida = escolher([] if tudo else [l.strip() for l in sys.stdin if l.strip()], tudo)
        for nome, valor in saida.items():
            print(f"{nome}={json.dumps(valor)}")
