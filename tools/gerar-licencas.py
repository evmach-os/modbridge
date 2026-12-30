"""Gera LICENCAS-DEPENDENCIAS.txt: as bibliotecas que vão no programa, com o texto da licença de cada uma.

Uso, na raiz do repositório, depois de rodar tools/publish.ps1 (que baixa tudo):  python tools/gerar-licencas.py
Dos mods dos jogos, no repositório ao lado:  python tools/gerar-licencas.py --conectores
Lê o que o cargo, o NuGet e o Monaco já baixaram. Rode de novo quando mudar uma dependência. O que não traz o texto no pacote
está em tools/licencas, copiado do repositório de cada autor. Se faltar o texto de algum, para com erro.
"""
import collections
import hashlib
import json
import pathlib
import re
import shutil
import subprocess
import sys
import tarfile

RAIZ = pathlib.Path(__file__).resolve().parent.parent
CARGO = RAIZ / 'bridge'
CONECTORES = RAIZ.parent / "modbridge-conectores"
FIXAS = RAIZ / "tools" / "licencas"
COM_NODE = False
NOMES = ("licen", "third", "copying", "notice", "unlicense", "copyright")


def rodar(comando, pasta):
    comando = [shutil.which(comando[0]) or comando[0], *comando[1:]]
    r = subprocess.run(comando, cwd=pasta, capture_output=True, text=True, encoding="utf-8")
    if r.returncode:
        sys.exit(f"{' '.join(comando)}: {r.stderr[-800:]}")
    return json.loads(r.stdout)


def textos(pasta):
    achados = [f for f in sorted(pathlib.Path(pasta).iterdir()) if f.is_file() and f.name.lower().startswith(NOMES) and f.suffix.lower() not in (".rs", ".js", ".html")]
    return [limpar(f.read_bytes()) for f in achados if f.suffix.lower() != ".rtf"]


def limpar(dados):
    try:
        texto = dados.decode("utf-8-sig")
    except UnicodeDecodeError:
        texto = dados.decode("cp1252", errors="replace")
    return "\n".join(l.rstrip() for l in texto.strip().splitlines())


def fixa(*nomes):
    return [limpar((FIXAS / f"{n}.txt").read_bytes()) for n in nomes]


# o mesmo para o cargo: começo do nome -> os textos
CARGO_FIXAS = {
    "mlua": ["mlua"], "rquickjs": ["rquickjs"], "vsimd": ["simd"], "base64-simd": ["simd"],
    "oxc-browserslist": ["oxc-browserslist"], "oxc_": ["oxc", "oxc-terceiros"],
}


def do_cargo(pasta=CARGO):
    d = rodar(["cargo", "metadata", "--format-version", "1", "--locked", "--filter-platform", "x86_64-pc-windows-msvc"], pasta)
    pacotes = {p["id"]: p for p in d["packages"]}
    nos = {n["id"]: n for n in d["resolve"]["nodes"]}
    # só o que entra no executável: sem as dependências de teste e de compilação
    vistos, fila = set(), list(d["workspace_members"])
    while fila:
        atual = fila.pop()
        if atual in vistos:
            continue
        vistos.add(atual)
        fila += [x["pkg"] for x in nos[atual]["deps"] if any(k["kind"] is None for k in x["dep_kinds"])]
    for i in vistos - set(d["workspace_members"]):
        p = pacotes[i]
        if p["name"].startswith(("mb-", "modbridge-")):
            continue  # o ModBridge, usado pelos conectores
        yield p["name"], p["version"], p["license"] or "ver o texto", p["repository"] or "", textos(pathlib.Path(p["manifest_path"]).parent) or (
            fixa(p["name"]) if (FIXAS / f"{p['name']}.txt").exists() else
            next((fixa(*t) for c, t in CARGO_FIXAS.items() if p["name"].startswith(c)), []))


# começo do nome no NuGet -> o texto em tools/licencas, para os pacotes que não o trazem
NUGET = {
    "Google.Protobuf": "protobuf", "Grpc.": "grpc-dotnet", "Humanizer": "humanizer", "Microsoft.CodeAnalysis.Elfie": "elfie",
    "Microsoft.CodeAnalysis": "roslyn", "Microsoft.Data.Sqlite": "efcore", "Microsoft.DiaSymReader": "symreader",
    "SQLitePCLRaw": "sqlitepclraw",
}


def do_dotnet():
    assets = RAIZ / "host/src/ModBridge.Studio/obj/project.assets.json"
    if not assets.exists():
        sys.exit("Compile o Studio antes: tools/publish.ps1")
    d = json.loads(assets.read_text(encoding="utf-8"))
    pasta = pathlib.Path(next(iter(d["packageFolders"])))
    vao = {k for alvo in d["targets"].values() for k, v in alvo.items() if any(v.get(x) for x in ("runtime", "runtimeTargets", "native"))}
    dotnet = textos(max((pasta / "microsoft.netcore.app.runtime.win-x64").iterdir(), key=lambda p: [int(n) for n in re.findall(r"\d+", p.name)]))
    for k, biblioteca in d["libraries"].items():
        if biblioteca["type"] != "package" or k not in vao:
            continue
        nome, versao = k.split("/")
        dentro = pasta / biblioteca["path"]
        nuspec = next(dentro.glob("*.nuspec")).read_text(encoding="utf-8-sig")
        licenca = re.search(r'<license type="expression">([^<]+)', nuspec)
        site = re.search(r"<projectUrl>([^<]+)", nuspec)
        achados = textos(dentro)
        chave = next((c for c in NUGET if nome.startswith(c)), None)
        if chave:
            achados += fixa(NUGET[chave])
        elif nome.startswith("System.Composition"):
            achados += dotnet[:1]
        yield nome, versao, licenca[1] if licenca else "ver o texto", site[1] if site else "", achados
    # o .NET inteiro vai dentro do .exe
    for nome in ("netcore", "aspnetcore", "windowsdesktop"):
        versao = max((pasta / f"microsoft.{nome}.app.runtime.win-x64").iterdir(), key=lambda p: [int(n) for n in re.findall(r"\d+", p.name)])
        yield f"Microsoft.{nome}.App (.NET)", versao.name, "MIT", "https://github.com/dotnet", textos(versao)


def outros():
    tgz = next((RAIZ / "host/src/ModBridge.Studio/obj/monaco").glob("monaco-editor-*.tgz"), None)
    if not tgz:
        sys.exit("Compile o Studio antes, para baixar o Monaco: tools/publish.ps1")
    with tarfile.open(tgz) as t:
        yield ("Monaco Editor", tgz.stem.rsplit("-", 1)[1], "MIT", "https://github.com/microsoft/monaco-editor",
               [limpar(t.extractfile(f"package/{f}").read()) for f in ("LICENSE", "ThirdPartyNotices.txt")])
    gradle = (RAIZ / "games/minecraft/gradle.properties").read_text(encoding="utf-8")
    yield ("protobuf-java (mod do Minecraft)", re.search(r"(?m)^protobuf_version=(\S+)", gradle)[1], "BSD-3-Clause",
           "https://github.com/protocolbuffers/protobuf", fixa("protobuf"))
    driver = (CARGO / "crates/mb-media/src/gamepad_setup.rs").read_text(encoding="utf-8")
    yield ("ViGEmBus (driver do controle virtual)", re.search(r"ViGEmBus_([\d.]+)_", driver)[1], "BSD-3-Clause",
           "https://github.com/nefarius/ViGEmBus", fixa("vigembus"))
    yield "Silero VAD", "", "MIT", "https://github.com/snakers4/silero-vad", textos(CARGO / "crates/mb-media/assets/silero-vad")
    # os dois motores de script vão compilados dentro do mb_script.dll
    yield "Lua", "5.4", "MIT", "https://www.lua.org", fixa("lua")
    yield "QuickJS-ng", "", "MIT", "https://github.com/quickjs-ng/quickjs", fixa("quickjs")
    yield from do_vr()


def do_vr():
    """O que também vai nos mods. O loader da Khronos vai compilado; dos outros usamos formatos e achados."""
    loader = CARGO / "crates/mb-vr/vendor/openxr-loader"
    versao = re.search(r"release-([\d.]+)", (loader / "README.md").read_text(encoding="utf-8"))[1]
    yield "OpenXR loader", versao, "Apache-2.0 OR MIT", "https://github.com/KhronosGroup/OpenXR-SDK", [limpar((loader / "LICENSES" / f"{n}.txt").read_bytes()) for n in ("Apache-2.0", "MIT")]
    yield "JsonCpp", "", "domínio público OR MIT", "https://github.com/open-source-parsers/jsoncpp", textos(loader / "src/jsoncpp")
    yield "Streamline (formatos)", "", "MIT", "https://github.com/NVIDIA-RTX/Streamline", fixa("streamline")
    yield "FidelityFX SDK (formatos)", "", "MIT", "https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK", fixa("fidelityfx")
    yield "cyberpunk-vr-port (pontos do jogo)", "", "MIT", "https://github.com/dariulone/cyberpunk-vr-port", fixa("cyberpunk-vr-port")
    yield "Biblioteca padrão do Rust", "", "MIT OR Apache-2.0", "https://github.com/rust-lang/rust", fixa("rust", "rust-direitos")


def do_node():
    for licenca, pacotes in rodar(["corepack", "pnpm", "licenses", "list", "--prod", "--json"], RAIZ).items():
        for p in pacotes:
            for versao, pasta in zip(p["versions"], p["paths"]):
                if "eslint" not in p["name"]:
                    yield p["name"], versao, licenca, p.get("homepage") or "", textos(pasta)


def dos_conectores():
    yield from do_cargo(CONECTORES)
    yield from do_vr()
    gradle = next(CONECTORES.glob("conectores/*/fabric/gradle.properties")).read_text(encoding="utf-8")
    yield "protobuf-java", re.search(r"(?m)^protobuf_version=(\S+)", gradle)[1], "BSD-3-Clause", "https://github.com/protocolbuffers/protobuf", fixa("protobuf")


FORA = CONECTORES if "--conectores" in sys.argv else RAIZ
achados = dos_conectores() if FORA == CONECTORES else [*do_cargo(), *do_dotnet(), *outros(), *(do_node() if COM_NODE else [])]
itens = sorted(set((n, v, l, u, tuple(t)) for n, v, l, u, t in achados))
quem = collections.OrderedDict()
for nome, versao, _, _, ts in itens:
    for t in ts:
        quem.setdefault(hashlib.sha256(t.encode()).hexdigest(), (t, []))[1].append(f"{nome} {versao}".strip())
linha = "=" * 100
saida = ["LICENÇAS DAS DEPENDÊNCIAS", "", "Gerado por tools/gerar-licencas.py, do ModBridge. Onde há mais de uma licença com OR, vale qualquer uma delas.", ""]
saida += [f"- {f'{n} {v}'.strip()} — {l}{' — ' + u if u else ''}" for n, v, l, u, _ in itens]
for t, nomes in quem.values():
    saida += ["", linha, "Vale para: " + ", ".join(nomes), linha, "", t]
(FORA / "LICENCAS-DEPENDENCIAS.txt").write_text("\n".join(saida) + "\n", encoding="utf-8", newline="\n")
sem = [f"{n} {v} ({l})" for n, v, l, _, t in itens if not t]
if sem:
    sys.exit("Sem o texto da licença (ponha em tools/licencas): " + ", ".join(sem))
print(f"{len(itens)} bibliotecas, {len(quem)} textos.")
