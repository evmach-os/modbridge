# mb-avatar — avatar `baked` para o Skyrim SE

Gera o avatar da companheira a partir de um modelo humanoide **glTF/GLB ou VRM** (0.x e 1.0): ajusta ao esqueleto
vanilla do Skyrim, transfere os pesos do corpo vanilla (lido da instalação do usuário por um leitor de BSA próprio)
e escreve o `.nif` + texturas `.dds` + o trecho para o `ModBridge.esp`. Plano:
[PLANO-SKYRIM.md §10](../../docs/propostas/PLANO-SKYRIM.md); decisões do spike: [SPIKE.md](SPIKE.md).

Ferramenta de **autoria** (roda na máquina de quem gera o avatar). Nada dela entra no jogo além dos arquivos gerados.

## Requisitos

- Python 3.11+ (testado no 3.15). Só a biblioteca padrão, mais o **Pillow** para as texturas
  (`python -m pip install pillow`; testado com o 13.0.0) e, para a compressão BC7, o **etcpak** (MIT;
  `python -m pip install etcpak`, testado com o 0.9.15). Sem o etcpak, as texturas saem em BC1/BC3 pelo Pillow.
- Só para gerar Lucy (vestido e traje) e Kael: Blender 4.2+ (testado no 5.3.1, `winget install BlenderFoundation.Blender`) com a
  extensão MPFB2 e o pacote de assets CC0 do MakeHuman (passo a passo em [models/LICENSES.md](models/LICENSES.md)).
- Skyrim Special Edition instalado (testado no 1.7.104 da Steam). A pasta é achada sozinha (registro, bibliotecas da
  Steam, caminho padrão) ou por `MB_SKYRIM_DIR`. **Só leitura**: nada é gravado na pasta do jogo e nenhum arquivo da
  Bethesda é copiado para o repositório.

## Uso

Na pasta `tools/mb-avatar`:

```powershell
python authoring/build_examples.py             # os 5 avatares de exemplo (seed_san, twist, lucy, lucy_traje, kael) + prévias
python authoring/build_examples.py --out ..\..\..\modbridge-conectores\conectores\theelderscrolls5skyrimspecialedition\dist-avatar-r6 --sem-blender lucy kael   # só a conversão, outra pasta
python models/download.py                      # baixa os 2 modelos VRM (hash conferido) para models/cache/
python -m mb_avatar build models/cache/VRM1_Constraint_Twist_Sample.vrm --name twist --form-id 0x823
python -m mb_avatar build models/cache/Seed-san.vrm --name seed_san --form-id 0x820 --exclude robo_arm --exclude-bone robo_wire
python -m mb_avatar preview ..\..\..\modbridge-conectores\conectores\theelderscrolls5skyrimspecialedition\dist\avatar\meshes\modbridge\avatar\twist\twist.nif
python -m mb_avatar validate <arquivo.nif> --data-root ..\..\..\modbridge-conectores\conectores\theelderscrolls5skyrimspecialedition\dist\avatar
python -m mb_avatar objeto caneca.glb --name caneca --out saida --peso 0.5 --material metal   # objeto solto → item com colisão
python -m mb_avatar compress ..\..\..\modbridge-conectores\conectores\theelderscrolls5skyrimspecialedition\dist\avatar\textures     # comprime os .dds já gerados (no lugar)
python -m mb_avatar bsa-list "C:\...\Skyrim Special Edition\Data\Skyrim - Meshes0.bsa" "meshes\actors\character"
python -m unittest discover -s tests -t .      # testes (os que usam o jogo pulam sem ele)
```

Opções do `build`: `--sex female|male` (esqueleto e corpo vanilla usados; padrão `female`), `--out` (padrão
`modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/dist/avatar`, ignorado pelo git), `--exclude <malha>` (repetível), `--exclude-bone <nó>` (tira os
triângulos presos a esse nó e aos filhos: cabos, hastes, acessórios), `--recolor MATERIAL=RRGGBB` (troca a cor da
textura mantendo o detalhe; ex. cabelo), `--own-weights` (materiais que usam só os pesos do próprio modelo, sem os do corpo vanilla: saias/abas soltas e cabelo), `--target-tris` (total depois da subdivisão; padrão 50 000, 0 = não
subdividir), `--form-id 0x826` (FormID do ARMO no trecho do ESP; os ARMA usam os 2 seguintes), `--max-texture`
(padrão 1024), `--map mapa.json` (glTF sem VRM: `{"hips": "NomeDoNó", ...}` com os nomes humanoides do VRM 1.0;
nomes Mixamo e Unreal/MPFB `game_engine` são reconhecidos sozinhos), `--texturas bc7|bc1|nenhuma` (padrão `bc7`; `bc1` deixa em BC1 os mapas de cor opacos), `--no-vanilla-weights`, `--no-flip-green`,
`--tronco-uniforme` (tronco com uma escala vertical só, do quadril ao pescoço; sem ela as juntas do MPFB são levadas
uma a uma às do Skyrim, o que achatava pescoço→busto de 18,8 para 15,1 unidades no corpo da Lucy),
`--cabeca N` (escala da cabeça com o cabelo em torno da base do crânio; as Lucys usam 1,12), `--espessura N` (espessura do corpo em volta dos ossos, sem mexer nas juntas; as Lucys usam 0,84), `--ombros N` (largura dos ombros, só na malha: os do esqueleto do jogo são largos; as Lucys usam 0,74),
`--skirt MATERIAL=COLUNAS[:tipo]` (repetível; ex. `saia=FBLR:saia`, `abas=BLR:abas`: a peça vai para os ossos de saia
vanilla — parte justa com os pesos da pele por baixo, parte solta nas cadeias `Skirt?Bone01..03` + coxa — e sai o
`<nome>.physics.json`; material que não existir no modelo é ignorado), `--boca MATERIAL` (material da pele do rosto: cinco ossos de boca, dentes,
interior escuro e cinco desenhos de boca escondidos; sai o `<nome>.mouth.json`, lido pelo plugin; só serve para malha com
os lábios separados, como a do MakeHuman; ver `mb_avatar/mouth.py`), `--skin-gloss` / `--skin-specular` (brilho e
especular do material de pele; padrão 30 / 0,12; o Kael de exemplo usa 20 / 0,5, como antes).

Opções do `preview`: `--completo` (mais poses, rosto e costas), `--tronco` (closes do tronco, com textura e em cinza),
`--boca` (a boca em cada formato, de frente, três-quartos e lado, e os desenhos), `--jogo` (espera, andar, passada larga, correr e sentar, de frente, lado e costas com a física da saia, mais
três-quartos sem física), `--movimento` (física em movimento: passadas andando e correndo, virada rápida de 120° e
parada; imprime o maior deslocamento da ponta e a maior penetração nas cápsulas), `--intersecao` (% dos vértices de
cada peça por dentro da pele, por pose), `--medir [--so MATERIAL]` (medidas do tronco; aceita também o .glb).

### Saída (raiz no formato da pasta `Data`)

```
modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/dist/avatar/
├── meshes/modbridge/avatar/<nome>/<nome>.nif           principal: tudo num ARMA (slots 30,31,32,33,37)
├── meshes/modbridge/avatar/<nome>/<nome>_cabeca.nif    alternativa: só cabeça+cabelo (30,31)
├── meshes/modbridge/avatar/<nome>/<nome>_corpo.nif     alternativa: só corpo/mãos/pés (32,33,37)
├── meshes/modbridge/avatar/<nome>/<nome>.physics.json   (com --skirt) cadeias de saia, rigidez, amortecimento, cápsulas
├── meshes/modbridge/avatar/<nome>/<nome>.mouth.json     (com --boca) ossos da boca e a pose de cada vogal
├── meshes/modbridge/avatar/<nome>/*.preview.png        (se rodar o preview)
├── textures/modbridge/avatar/<nome>/*.dds              difusa + normal (_n) por material
└── mb-avatar/<nome>.json                               manifesto: arquivos, formas, ossos, ajuste, pesos, licença do modelo
    mb-avatar/<nome>.esp.toml                           trecho para modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/esp/ModBridge.esp.toml
```

Para testar em jogo, copie `meshes\` e `textures\` para o `Data\` de uma instalação de teste e acrescente o trecho
do ESP (ver [SPIKE.md §7](SPIKE.md)).

## Como funciona

| Etapa | Módulo | O que faz |
| --- | --- | --- |
| Instalação | `skyrim.py` | Acha o jogo; caminhos vanilla usados (`skeleton.nif`, `skeleton_female.nif`, `*body_1.nif`, `*hands_1.nif`, `*feet_1.nif`) |
| BSA | `bsa.py`, `lz4.py` | Leitor próprio de BSA v105 (e v104), LZ4 frame em Python puro; só leitura |
| NIF | `nif.py`, `nifio.py` | Leitor/escritor 20.2.0.7/12/100: `NiNode`, `BSTriShape`, `BSDynamicTriShape`, `BSDismemberSkinInstance`, `NiSkinData`, `NiSkinPartition` (formato SE), `BSLightingShaderProperty`, `BSShaderTextureSet`, `NiAlphaProperty`, extras de string/inteiro; demais blocos passam crus |
| Esqueleto | `skeleton.py` | Transformações de mundo dos ossos vanilla |
| Modelo | `gltf.py` | glTF/GLB/VRM → pose de repouso em coordenadas de mundo, pesos por nó, materiais, imagens, mapa humanoide, restrições `VRMC_node_constraint` |
| Ajuste | `fit.py`, `rig.py` | Eixos e escala; membros giram/esticam até as juntas do Skyrim (T-pose → pose do jogo); tronco só na vertical; clavícula translada |
| Pesos | `transfer.py` | Vanilla perto do corpo (mesma região), avatar mapeado longe, mistura entre 1,5 e 5 unidades; ≤ 4 influências |
| Subdivisão | `subdivide.py` | Tesselação de Phong adaptativa (divide as arestas mais longas, 1/2/3 por triângulo) até o alvo de triângulos; pesos, UV e normais interpolados; costuras de UV continuam fechadas |
| Montagem | `build.py` | Uma forma por material, partições por slot, vínculo = inverso do mundo do osso, shader padrão (com pele), DDS, manifesto, trecho do ESP |
| Texturas | `textures.py` | PNG/JPG → DDS B8G8R8A8 com mipmaps (escrito aqui; Pillow só decodifica/redimensiona); normal com verde invertido e alfa = máscara especular baixa |
| Compressão | `compress.py` | DDS B8G8R8A8 → BC7 (BC1/BC3), mip a mip, um processo por textura. Medido nos 5 exemplos: 371,3 MB → 92,9 MB em BC7 (-75%) e 69,7 MB com `bc1` (-81%). BC5 não serve: o sombreador lê o azul e o alfa do mapa normal |
| Conferência | `validate.py`, `preview.py` | Relê o `.nif` e confere; renderiza frente, lado e uma pose de teste com o skinning gravado (z-buffer, normais suaves por pixel, textura com mip, teste de alfa) |
| Autoria | `authoring/` (Blender) | `make_avatar.py` (etapas) + `specs.py` (corpo/rosto) + `garments.py` (roupas como malhas próprias: cópias do corpo recortadas por curvas, tecido simulado, sólidos com chanfro) + `hair.py` (cabelo em cartões/tubos) + `recipes.py`/`shaders.py` (materiais procedurais assados em cor, normal e oclusão) → GLB; `build_examples.py` gera os 5 exemplos |

## O que foi verificado (sem o jogo)

- **Leitor de BSA**: índice e hashes TES4 de `Meshes0/1`, `Misc` e `Textures0` (todos os hashes recalculados batem);
  LZ4, sem compressão e nomes embutidos.
- **NIF**: leitura estrita + regravação **byte a byte** dos esqueletos masculino/feminino e dos corpos, mãos e pés
  vanilla; convenções do SE (pele, matriz, tangente trocada, vertex desc) testadas contra eles (`tests/test_nif.py`).
- **Pipeline**: os dois modelos de teste (proporções diferentes) geram `.nif` que passam no `validate` (leitura
  estrita e regravação idêntica; ossos existem no esqueleto vanilla e são de deformação; nós com o mundo do
  esqueleto; vínculos = inverso do mundo; pesos ≤ 4 somando 1; partições com slots conhecidos cobrindo todos os
  triângulos; DDS existentes e do tamanho certo), nos esqueletos feminino e masculino.
- **Ajuste**: humanoide sintético em T-pose (gerado no teste) cai nos ossos do Skyrim (cada caixa a < 3 unidades do
  segmento do osso correspondente; tronco na altura certa).
- **Prévia**: repouso e pose de teste (braços erguidos, joelho dobrado, cabeça virada) renderizados a partir do `.nif`
  relido, para os dois modelos: malha acompanha os ossos, mangas com restrição "aim" seguem o braço.

- **Normais**: as normais gravadas são suaves por vértice (desvio mediano de 5–17° das normais de face); o aspecto
  facetado das primeiras prévias era só do renderizador da prévia (corrigido). Tangentes na convenção do SE
  (`tests/test_nif.py`).

| Avatar (FormID do ARMO) | Esqueleto | Triângulos (fonte → final) | Vértices | Formas | Ossos | Escala | Pesos (vanilla / mistura / avatar) |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `seed_san` (0x820), sem `robo_arm`/`robo_wire` | feminino | 41 692 → 49 294 | 34 420 | 15 | 56 | 87,7 unid./m | 8 749 / 10 928 / 14 743 |
| `twist` (0x823) | feminino | 36 470 → 49 518 | 31 717 | 13 | 56 | 86,1 unid./m | 5 577 / 4 699 / 21 441 |
| `lucy` (0x826), vestido | feminino | 91 736 → 91 736 | 59 654 | 13 | 68 | 82,5 unid./m | 13 223 / 5 686 / 40 745 |
| `lucy_traje` (0x82C) | feminino | 46 116 → 54 289 | 37 254 | 11 | 60 | 82,5 unid./m | 13 663 / 5 656 / 17 935 |
| `kael` (0x829) | masculino | 41 830 → 54 222 | 36 593 | 13 | 66 | 55,2 unid./m | 14 292 / 7 276 / 15 025 |

Os três `.nif` de cada um (principal, `_cabeca`, `_corpo`) passam no `validate`. Prévias:
`modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/dist/avatar/meshes/modbridge/avatar/<nome>/<nome>.preview.png`.

O ajuste desfaz as dobras que ele mesmo cria: quando o ombro anda até a junta do jogo, uma roupa rígida (o casaco do Kael)
podia virar do avesso; `fit._unfold` alarga a transição e `fit._follow` leva junto as camadas vizinhas.

## O que NÃO foi verificado (precisa do jogo)

Nada foi carregado no Skyrim: se o `.nif` aparece, se a pele troca com `SetSkin`, se a cabeça vanilla some, como fica
em animação, iluminação e mapa normal. Roteiro e riscos em [SPIKE.md §6–7](SPIKE.md).

## Avatares de exemplo

- **Seed-san** e **Twist**: amostras oficiais do VRM. No Seed-san o braço robótico e o cabo dele saem
  (`--exclude robo_arm --exclude-bone robo_wire`): o cabo estava preso ao peito via mochila e, antes do estiramento
  limitado ao segmento do osso (`fit.BoneMap`), era empurrado até o chão (a "haste" sob os pés). A mão esquerda dele
  tem a manopla do próprio modelo; o ajuste é simétrico (ângulos iguais nos dois lados) e, na pose de teste com o
  punho dobrado, ela deforma junto com a mão — não é erro do ajuste.
- **Lucy**, **Lucy (traje)** e **Kael**: originais, gerados por script (MPFB2 + assets CC0 do MakeHuman; roupas,
  cabelo, maquiagem e texturas procedurais). Mesmo corpo/rosto/cabelo nas duas Lucy. Lucy: adulta, ampulheta
  atlética (alvos de cintura, quadril, glúteos, busto e tônus), busto redondo de corpete, rosto feito a partir de uma
  referência de frente aprovada (`docs/propostas/lucy`, gerada por IA; `authoring/face.py` leva a malha às proporções
  dela e projeta a pele), olhos azul-acinzentados, cabelo prateado em rabo de cavalo alto até o meio das costas, franja
  repartida e duas mechas compridas emoldurando o rosto, prendedor prateado com esmalte escuro. Vestido (`lucy`), da
  referência aprovada (`docs/propostas/lucy/vestido-opcao-A.png`): cetim preto de gola oriental, vivo prata em curva da
  gola às axilas com três alamares, decote em gota e costas em losango, manga-capa; saia de um tecido só, justa no
  quadril: na frente vai ao meio da coxa, com barra em diagonal e fenda bordada; pelos lados desce em cascata e atrás
  chega à panturrilha, em ondas, com forro branco (parte solta nos ossos de saia: é ela que balança); meia escura opaca da cintura à bota, luvas longas e botas até o joelho numa superfície só
  (`boot_loft`, bico fino; salto baixo, porque o pé do Skyrim é plano). Traje
  (`lucy_traje`): macacão técnico preto/grafite com painéis, frisos prateados, reforços em ombros, quadris e joelhos,
  cinto fino, luvas e botas. Kael: corpo de fisiculturista (ombros/peito largos, cintura em V), cabelo
  loiro-acinzentado repartido do lado esquerdo, volume no topo, laterais curtas e franja varrendo a testa acima das
  sobrancelhas; casaco longo de couro marrom
  escuro com gola alta, lapelas, ombros estruturados e abas separadas que afinam para baixo com cantos arredondados; camisa preta, colete com botões,
  calça com joelheiras, coldre na frente da coxa e alças com fivelas, botas e luvas sem dedos.
  Limites honestos: ver "Limitações conhecidas".

## Redistribuição

Os `.nif` gerados contêm nomes e transformações de ossos do esqueleto vanilla e pesos transferidos do corpo vanilla
(calculados localmente a partir da instalação do usuário). Isso é o que qualquer mod de roupa/corpo do Skyrim
contém; nenhum arquivo da Bethesda é copiado inteiro. As fontes dos quatro avatares permitem redistribuição
(créditos em [models/LICENSES.md](models/LICENSES.md); só o Seed-san exige crédito).

## Limitações conhecidas

- Cabeça rígida (sem piscar, fala ou expressões); morphs do VRM são ignorados.
- Ombros/axilas vêm da T-pose por LBS: podem afinar um pouco; cabelo longo segue cabeça/pescoço (sem física).
- Lucy/Kael: o esqueleto vanilla não tem ossos de seio/glúteo (nem física); as formas vêm só dos pesos de
  tronco/pelve/coxa e se mantêm, mas não balançam. Saia e abas: a parte justa segue a pele (pelve + coxas), a solta
  fica nas 4 cadeias de saia vanilla (12 ossos) + coxa; a física (plugin) só mexe na barra. Sentada, a coxa ainda
  pode aparecer no alto da saia; as passadas da prévia são desenhadas à mão (os .hkx do jogo não são lidos). Cabelo em cartões com alfa (pode serrilhar de perto; o rabo de cavalo é fino
  visto de trás). Salto baixo da bota afunda ~1 cm no chão.
  Texturas procedurais assadas (sem fotos): de perto parecem limpas demais.
- O tronco é ajustado só na vertical; o volume fica como o do modelo.
- Materiais: só a textura base (× cor base) e o mapa normal; MToon/sombreamento toon, emissão e transparência
  avançada não são convertidos (máscara e mistura de alfa viram `NiAlphaProperty`).
- Acessor glTF esparso e malhas com > 65 535 vértices por material
  não são suportados.
- Escala das mãos no esqueleto feminino e o verde do mapa normal estão marcados como riscos (SPIKE.md §6).

## Modelos e créditos

Fonte, hash e licença de tudo: [models/LICENSES.md](models/LICENSES.md). O Seed-san exige crédito ("Seed-san model
by VirtualCast, Inc."); Lucy e Kael usam fontes CC0, mais a imagem de referência do rosto da Lucy (gerada por IA, sem crédito obrigatório).
