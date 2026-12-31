"""CLI do mb-avatar.

    python -m mb_avatar build <modelo.vrm|.glb|.gltf> --name <nome> [--sex female|male]
    python -m mb_avatar objeto <modelo.glb> --name <nome> [--peso 1] [--material madeira|metal|pedra|tecido|vidro]
    python -m mb_avatar compress <pasta> [--texturas bc7|bc1] [--out <pasta>]
    python -m mb_avatar validate <arquivo.nif> [--sex female|male]
    python -m mb_avatar bsa-list <arquivo.bsa> [prefixo]
    python -m mb_avatar preview <arquivo.nif> [--sex ...]   (PNG de conferência)
"""

from __future__ import annotations

import argparse
import json
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[3]
DEFAULT_OUT = REPO.parent / "modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/dist/avatar"


def _skeleton(sex: str):
    from . import bsa, nif, skyrim
    from .skeleton import Skeleton
    with bsa.ArchiveSet(skyrim.data_dir(), skyrim.MESH_ARCHIVES, use_loose=False) as a:
        p = skyrim.SKELETON_FEMALE if sex == "female" else skyrim.SKELETON_MALE
        return Skeleton.from_nif(nif.NifFile.parse(a.read(p)))


def cmd_build(a) -> int:
    from . import build, compress, validate
    hmap = json.loads(Path(a.map).read_text(encoding="utf-8")) if a.map else None
    recolor = {}
    for item in a.recolor or []:
        mat, _, hexc = item.rpartition("=")
        hexc = hexc.lstrip("#")
        recolor[mat] = (int(hexc[0:2], 16), int(hexc[2:4], 16), int(hexc[4:6], 16))
    skirt = {}
    for item in a.skirt or []:
        mat, _, spec = item.partition("=")
        cols, _, kind = spec.partition(":")
        skirt[mat] = (cols.upper() or "FBLR", kind or "saia")
    opt = build.Options(name=a.name, sex=a.sex, exclude_meshes=set(a.exclude or []),
                        exclude_bones=set(a.exclude_bone or []), recolor=recolor, max_texture=a.max_texture,
                        use_vanilla_weights=not a.no_vanilla_weights, flip_normal_green=not a.no_flip_green,
                        humanoid_map=hmap, target_tris=a.target_tris, form_id=a.form_id, own_weights=a.own_weights,
                        skirt=skirt, skin_gloss=a.skin_gloss, torso_uniform=a.tronco_uniforme, head_scale=a.cabeca, slim=a.espessura, shoulders=a.ombros, mouth=a.boca, skin_specular=a.skin_specular,
                        materials=[build.MaterialLook.parse(m) for m in a.material])
    t0 = time.time()
    res = build.build(Path(a.model), Path(a.out), opt)
    print(f"gerado em {time.time() - t0:.1f} s: {res.nif_path}", flush=True)
    if a.texturas != "nenhuma":
        packed = compress.compress_folder(Path(a.out) / "textures" / "modbridge" / "avatar" / build.safe_name(a.name), a.texturas)
        print("texturas:", compress.summary(packed), flush=True)
    print(f"  subdivisão: {res.subdivision}")
    print(f"  escala {res.fit.scale:.2f} unid./m, frente {res.fit.forward}; pesos: {res.weights}")
    for s in res.shapes:
        print(f"  forma '{s.name}': {s.vertices} vért., {s.triangles} tri., {len(s.bones)} ossos, slots {s.slots}")
    for w in res.fit.warnings:
        print("  aviso:", w)
    sk = _skeleton(a.sex)
    ok = True
    for p in res.nif_paths:
        rep = validate.validate(p, sk, Path(a.out))
        ok = ok and rep.ok
        print(f"validação {p.name}:", "OK" if rep.ok else "FALHOU", {k: v for k, v in rep.facts.items() if k != "ossos"})
        for e in rep.errors[:30]:
            print("  erro:", e)
    print(f"manifesto: {res.manifest_path}\ntrecho ESP: {res.toml_path}")
    return 0 if ok else 1


def cmd_objeto(a) -> int:
    from . import objeto
    try:
        r = objeto.build(Path(a.model), Path(a.out), a.name, a.peso, a.material, a.max_texture, a.texturas)
    except ValueError as e:                   # objeto.ObjetoError e gltf.GltfError: a frase já diz o que fazer
        print("erro:", e, file=sys.stderr)
        return 1
    print(f"objeto: {r.nif_path} ({r.triangles} triângulos, {' x '.join(f'{x:.2f}' for x in r.size_m)} m)")
    return 0


def cmd_compress(a) -> int:
    from . import compress
    results = compress.compress_folder(Path(a.pasta), a.texturas, Path(a.out) if a.out else None)
    print(compress.summary(results))
    return 0


def cmd_validate(a) -> int:
    from . import validate
    rep = validate.validate(Path(a.nif), _skeleton(a.sex), Path(a.data_root) if a.data_root else None)
    print(json.dumps({"ok": rep.ok, "erros": rep.errors, **rep.facts}, ensure_ascii=False, indent=2))
    return 0 if rep.ok else 1


def cmd_bsa_list(a) -> int:
    from . import bsa
    with bsa.BSAReader(a.bsa) as r:
        for p in r.glob(a.prefix or ""):
            e = r.entry(p)
            print(f"{e.size:>10} {'C' if e.compressed else ' '} {p}")
    return 0


def cmd_preview(a) -> int:
    from . import preview
    if a.intersecao:
        print(json.dumps(preview.intersections(Path(a.nif), _skeleton(a.sex)), ensure_ascii=False, indent=1))
        return 0
    if a.medir:
        if a.nif.lower().endswith((".glb", ".gltf", ".vrm")):
            print(json.dumps(preview.measure_glb(Path(a.nif), _skeleton(a.sex)), ensure_ascii=False))
        else:
            print(json.dumps(preview.measure(Path(a.nif), _skeleton(a.sex), a.so), ensure_ascii=False))
        return 0
    out = preview.render(Path(a.nif), _skeleton(a.sex), Path(a.out) if a.out else None, full=a.completo,
                         torso=a.tronco, game=a.jogo, motion=a.movimento, feet=a.pes,
                         back_close=a.costas, mouth_close=a.boca)
    print("prévia:", out)
    return 0


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(prog="mb_avatar", description="Avatar baked do ModBridge para o Skyrim SE")
    sub = ap.add_subparsers(dest="cmd", required=True)
    b = sub.add_parser("build", help="glTF/VRM → .nif + texturas + manifesto")
    b.add_argument("model")
    b.add_argument("--name", required=True)
    b.add_argument("--sex", choices=("female", "male"), default="female")
    b.add_argument("--out", default=str(DEFAULT_OUT), help="raiz no formato da pasta Data (padrão: modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/dist/avatar)")
    b.add_argument("--exclude", action="append", help="nome de malha do glTF a ignorar (repetível)")
    b.add_argument("--exclude-bone", action="append",
                   help="nó do glTF: tira os triângulos presos à subárvore dele (repetível)")
    b.add_argument("--recolor", action="append",
                   help="MATERIAL=RRGGBB: recolore a textura difusa mantendo o detalhe (repetível)")
    b.add_argument("--max-texture", type=int, default=1024)
    b.add_argument("--target-tris", type=int, default=50000,
                   help="triângulos no total depois da subdivisão adaptativa (0 = não subdividir)")
    b.add_argument("--map", help="JSON {osso humanoide VRM: nome do nó} para glTF sem VRM")
    b.add_argument("--no-vanilla-weights", action="store_true", help="só os pesos do avatar (sem transferir do vanilla)")
    b.add_argument("--skirt", action="append", default=[],
                   help="MATERIAL=COLUNAS[:tipo]: saia/abas nos ossos de saia vanilla (colunas de FBLR; tipo saia|abas); "
                        "gera também <nome>.physics.json; repetível")
    b.add_argument("--tronco-uniforme", action="store_true",
                   help="tronco com uma escala vertical só (não achata busto/peito nem encurta o pescoço)")
    b.add_argument("--cabeca", type=float, default=1.0,
                   help="escala da cabeça com o cabelo, em torno da base do crânio (padrão 1)")
    b.add_argument("--ombros", type=float, default=1.0,
                   help="largura dos ombros em relação aos do esqueleto do jogo: 0,88 os traz para dentro (padrão 1)")
    b.add_argument("--espessura", type=float, default=1.0,
                   help="espessura do corpo em volta dos ossos: 0,85 afina quadril, ombros, braços e pernas (padrão 1)")
    b.add_argument("--boca", default="", metavar="MATERIAL",
                   help="material da pele do rosto: mandíbula, lábios, dentes e desenhos de boca, com <nome>.mouth.json "
                        "(só malha com os lábios separados, como a do MakeHuman)")
    b.add_argument("--skin-gloss", type=float, default=30.0, help="brilho do material skin (padrão 30, como as peles vanilla)")
    b.add_argument("--skin-specular", type=float, default=0.12,
                   help="especular do material skin (padrão 0,12; as peles vanilla dão ~0,06 efetivo)")
    b.add_argument("--material", action="append", default=[],
                   help="PADRAO=brilho,especular[,friso][,difusa]: shader do material cujo nome contém PADRAO "
                        "(friso: especular só onde a difusa é clara; difusa: multiplica a cor); repetível")
    b.add_argument("--own-weights", action="append", default=[], help="material (trecho do nome) que usa só os pesos do próprio modelo (roupa solta, cabelo); repetível")
    b.add_argument("--form-id", type=lambda x: int(x, 0), help="FormID do ARMO no ESP (ex.: 0x826); os ARMA usam os 2 seguintes")
    b.add_argument("--texturas", choices=("bc7", "bc1", "nenhuma"), default="bc7",
                   help="compressão dos .dds: bc7 (padrão), bc1 (cor opaca em BC1, o resto em BC7: menor) ou nenhuma")
    b.add_argument("--no-flip-green", action="store_true", help="não inverter o verde do mapa normal")
    b.set_defaults(fn=cmd_build)
    o = sub.add_parser("objeto", help="glTF de um objeto solto → .nif com colisão (item que se pega) + texturas + manifesto")
    o.add_argument("model")
    o.add_argument("--name", required=True)
    o.add_argument("--out", required=True, help="raiz no formato da pasta Data")
    o.add_argument("--peso", type=float, default=1.0)
    o.add_argument("--material", choices=("madeira", "metal", "pedra", "tecido", "vidro"), default="madeira")
    o.add_argument("--max-texture", type=int, default=1024)
    o.add_argument("--texturas", choices=("bc7", "bc1", "nenhuma"), default="bc7")
    o.set_defaults(fn=cmd_objeto)
    c = sub.add_parser("compress", help="comprime os .dds de uma pasta já gerada")
    c.add_argument("pasta")
    c.add_argument("--texturas", choices=("bc7", "bc1"), default="bc7")
    c.add_argument("--out", help="grava em outra pasta, com a mesma árvore (padrão: no lugar)")
    c.set_defaults(fn=cmd_compress)
    v = sub.add_parser("validate", help="relê e confere um .nif")
    v.add_argument("nif")
    v.add_argument("--sex", choices=("female", "male"), default="female")
    v.add_argument("--data-root", help="raiz para achar as texturas")
    v.set_defaults(fn=cmd_validate)
    l = sub.add_parser("bsa-list", help="lista um BSA")
    l.add_argument("bsa")
    l.add_argument("prefix", nargs="?")
    l.set_defaults(fn=cmd_bsa_list)
    p = sub.add_parser("preview", help="renderiza um PNG do .nif (repouso e pose de teste)")
    p.add_argument("nif")
    p.add_argument("--sex", choices=("female", "male"), default="female")
    p.add_argument("--out")
    p.add_argument("--completo", action="store_true", help="mais poses (braços abertos/erguidos), close do rosto e costas")
    p.add_argument("--jogo", action="store_true",
                   help="poses do jogo (espera, andar, passada, correr, sentar): frente, lado e costas com a física "
                        "da saia, e três-quartos sem física")
    p.add_argument("--movimento", action="store_true",
                   help="física da saia em movimento: passadas andando e correndo, virada rápida e parada")
    p.add_argument("--tronco", action="store_true", help="closes do tronco (frente, três-quartos, perfil; textura e cinza)")
    p.add_argument("--costas", action="store_true",
                   help="costas de perto com o mapa normal e luz lateral (emendas de normal/tangente/UV)")
    p.add_argument("--boca", action="store_true", help="closes da boca em cada formato (<nome>.mouth.json) e com os desenhos")
    p.add_argument("--pes", action="store_true", help="closes dos pés/calçado (frente, três-quartos, perfil; textura e cinza)")
    p.add_argument("--intersecao", action="store_true",
                   help="só imprime, por pose, %% dos vértices de cada peça por dentro da pele (pele atravessando)")
    p.add_argument("--medir", action="store_true", help="só imprime medidas do corpo (ombros, tórax, pescoço, busto…)")
    p.add_argument("--so", help="com --medir: só as formas cujo nome contém isto (ex.: skin)")
    p.set_defaults(fn=cmd_preview)
    a = ap.parse_args(argv)
    return a.fn(a)


if __name__ == "__main__":
    sys.exit(main())
