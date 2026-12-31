# Modelos do mb-avatar — fontes, licenças e créditos

Os modelos **não são versionados** (10 MB cada): `download.py` baixa para `models/cache/` (ignorado pelo git) e
confere o SHA-256 fixado. Os arquivos gerados a partir deles (`modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/dist/avatar/`) também ficam fora do git.

Os dois são amostras oficiais do repositório da especificação VRM
(<https://github.com/vrm-c/vrm-specification/tree/master/samples>), sob a
[VRM Public License 1.0](https://vrm.dev/licenses/1.0/). Os termos efetivos de cada modelo VRM ficam nos metadados
do próprio arquivo (`VRMC_vrm.meta`), conferidos abaixo (lidos dos arquivos com o hash fixado).

| Arquivo | Autor / copyright | SHA-256 | Termos (meta do VRM) | Proporções |
| --- | --- | --- | --- | --- |
| `Seed-san.vrm` | VirtualCast, Inc. | `624d0d55…5329b23` | `avatarPermission: everyone`, `commercialUsage: corporation`, `allowRedistribution: true`, `modification: allowModificationRedistribution`, **`creditNotation: required`** | 1,58 m; quadril a 0,80 m; pés descalços, mochila com haste |
| `VRM1_Constraint_Twist_Sample.vrm` | (c) 2022 pixiv Inc. | `12c2b97e…f0f2631a2` | `avatarPermission: everyone`, `commercialUsage: corporation`, `allowRedistribution: true`, `modification: allowModificationRedistribution`, `creditNotation: unnecessary`, `allowAntisocialOrHateUsage: false` | 1,62 m; quadril a 0,91 m; ossos auxiliares com restrições (aim/roll) |

**Crédito obrigatório (Seed-san):** qualquer distribuição do avatar gerado a partir do Seed-san tem de creditar
"Seed-san model by VirtualCast, Inc." (o manifesto `mb-avatar/<nome>.json` gerado carrega autor e licença).

**Uso no ModBridge:** os avatares de exemplo (Seed-san, Twist, Lucy, Lucy com traje, Kael) vão no pacote como exemplo (decisão do
projeto); a licença dos dois VRM permite modificar e redistribuir. Atenção: todo `.nif` gerado contém nomes/transformações
de ossos do esqueleto vanilla e pesos transferidos do corpo vanilla (calculados na máquina de quem gera, a partir da
instalação do jogo) — ver o README, "Redistribuição".

## Lucy, Lucy (traje) e Kael (avatares originais do ModBridge)

Gerados por `authoring/make_avatar.py` (Blender sem interface + extensão MPFB2). Nenhum arquivo deles é versionado:
o GLB vai para `models/cache/generated/` e a saída para `modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/dist/avatar/`. Personagens originais (nomes,
roupas e silhueta definidos em `authoring/specs.py`); nada de nomes, logos ou peças-assinatura de personagens
existentes.

| Fonte | O que vem dela | Licença | Verificação |
| --- | --- | --- | --- |
| MPFB2 2.0.18 (extensão do Blender, Joel Palmius / MakeHuman Community) | ferramenta: malha-base, alvos de forma (gênero, idade, músculo…), rig `game_engine` com pesos | código GPL-3.0-or-later; **saída sem restrição**: LICENSE.md do MPFB, seção D ("the MakeHuman team makes no claim whatsoever over output such as: Exports to files…") e FAQ do MakeHuman ("The exported models end up being licensed CC0") | `blender_manifest.toml` instalado; <https://github.com/makehumancommunity/mpfb2/blob/master/LICENSE.md> |
| `makehuman_system_assets_cc0.zip` (pacote oficial de assets do MakeHuman), SHA-256 `b542127a8e25547c7c29c19f2d1d2adb9a664c80396ecd694095dbc8028a0107` | pele `young_caucasian_female` / `young_caucasian_male`, alvos de forma do corpo e do rosto, olhos `high-poly` (textura `grey` na Lucy / `bluegreen` no Kael), sobrancelhas `eyebrow010` / `eyebrow001`, cílios `eyelashes01`, sapato `shoes03` (só no Kael: a malha, como pé da bota; o material é trocado. Desde a rodada 6 a bota da Lucy é uma superfície feita por script em volta do pé e da perna, sem malha de sapato). **Cabelo não vem do pacote** (é gerado por script) | **CC0 1.0** — os 94 itens de `packs/makehuman_system_assets.json` dizem `"license": "CC0"`, autor `makehuman_system`; cabeçalho dos `.mhclo`: "explicitly released as CC0 in september 2020" (Data Collection AB, Joel Palmius, Jonas Hauquier) | baixado de <http://files.makehumancommunity.org/asset_packs/makehuman_system_assets/makehuman_system_assets_cc0.zip>; conferido no próprio zip |
| `authoring/garments.py`, `hair.py`, `recipes.py`, `shaders.py` (este repositório) | todas as roupas como malhas próprias (corpete/vestido, saia e cauda, alamares, meia, traje, camisa, colete, calça, casaco, abas, gola, lapelas, luvas, botas, cinto, fivelas, coldre, alças, placas), cabelo em cartões/tubos (rabo de cavalo, franjas, mechas), ornamento prateado, maquiagem leve (máscaras de vértice) e todas as texturas de tecido/couro/metal/fios (nós procedurais do Blender assados em cor, normal e oclusão; semente fixa) | código do ModBridge | — |

O `<nome>.physics.json` (saia da Lucy, abas do Kael) é gerado pelo mb-avatar a partir da própria malha (cápsulas medidas no
corpo ajustado) e dos nomes dos ossos de saia do esqueleto vanilla (`SkirtF/B/L/RBone01..03`); não copia nada de arquivo
da Bethesda.

O rosto da Lucy (`authoring/rostos/lucy.jpg`: proporções e pele) vem de uma imagem de referência gerada para o ModBridge com o
**Z-Image-Turbo** (Tongyi-MAI, pesos Apache 2.0), rodado neste computador pelo stable-diffusion.cpp (MIT). É um rosto inventado: não
retrata uma pessoa real nem uma personagem existente.

Nenhum asset CC-BY foi usado: **não há crédito obrigatório** para Lucy e Kael. Crédito de cortesia sugerido:
"Lucy e Kael: gerados com MPFB2 e assets CC0 do MakeHuman". Os créditos ficam também no GLB (`asset.extras`) e no
manifesto `mb-avatar/<nome>.json` (`modelo_meta`).

Para gerar de novo: instalar o Blender (`winget install BlenderFoundation.Blender`), a extensão
(`blender -b --online-mode --command extension install blender_org.mpfb --enable`), extrair o zip acima na pasta de
dados do usuário do MPFB (`%APPDATA%\Blender Foundation\Blender\<versão>\extensions\.user\blender_org\mpfb\data`) e
rodar `python authoring/build_examples.py lucy lucy_traje kael`.
