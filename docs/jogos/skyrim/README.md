# Skyrim Special Edition — como rodar

**Situação: em implementação – fase 8 (v0.4).** O instalador do Studio (jogo, versão, SKSE, arquivos do ModBridge,
`Plugins.txt`, `bAlwaysActive`, "Abrir com SKSE" e remoção) já existe e tem testes com pastas falsas; o plugin do
SKSE, os scripts Papyrus e o `ModBridge.esp` estão sendo feitos em paralelo, e nada disto foi verificado no jogo real
ainda (roteiros R1–R11 do [plano](../../propostas/PLANO-SKYRIM.md#12-verificação-no-jogo-real)). Até lá, o que funciona
de verdade é o input virtual e a captura do bridge, que não precisam de shim.

Esta página cobre só o que é específico do Skyrim. Para o resto, veja os guias gerais:

- [COMO-RODAR.md](../../COMO-RODAR.md): requisitos, bridge, host, Studio, logs e solução de problemas.
- [SCRIPTS.md](../../SCRIPTS.md) e [STUDIO.md](../../STUDIO.md): escrever e rodar scripts.
- Plano e escopo: [propostas/PLANO-SKYRIM.md](../../propostas/PLANO-SKYRIM.md). Contrato: [CONTRACTS.md §22](../../CONTRACTS.md).
- Desenho interno do shim (plugin, Papyrus, `ModBridge.esp`): [modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/README.md](https://github.com/evmach-os/modbridge-conectores/blob/main/conectores/theelderscrolls5skyrimspecialedition/README.md).

## Requisitos

| Item | Versão |
| --- | --- |
| Skyrim Special Edition | **Steam** (appid 489830), **1.7.104** (`SkyrimSE.exe` 1.7.104.0). Com ou sem o conteúdo Anniversary: o executável é o mesmo |
| SKSE64 | **2.3.1** (`skse64_1_7_104.dll`). O Studio instala com o seu aceite (abaixo) |
| ModBridge | O Studio e o bridge. Os arquivos do Skyrim **não vão nos pacotes prontos** (a licença do SKSE não autoriza expressamente redistribuir): [compile o plugin](https://github.com/evmach-os/modbridge-conectores/blob/main/conectores/theelderscrolls5skyrimspecialedition/README.md) e rode o Studio a partir do código, ou gere o seu pacote com `tools/publish.ps1 -ComSkyrim`, só para uso próprio |
| Outros mods | Nenhum. SkyUI, Address Library, frameworks de seguidor etc. **não** são usados; teste sem eles |

**Não suportado:** GOG, Epic, Microsoft Store / Game Pass, Skyrim VR e o Skyrim "Legendary" (32 bits). O SKSE só
acompanha a versão da Steam.

> **Regra do projeto.** O ModBridge só usa mods próprios. A exceção aceita para o Skyrim é o **SKSE64**, o loader de
> mods do jogo: é instalável num passo, não puxa outras dependências e só é instalado com o seu aceite.

## Instalar

1. Instale o Skyrim SE pela Steam e abra-o **uma vez** pelo launcher da Steam (cria o `Plugins.txt` e os INI em
   Documentos). Feche o jogo.
2. Abra o Studio → **Jogar**. O cartão do Skyrim mostra a pasta, a versão do jogo e a situação do SKSE.
3. **Instalar SKSE…** (se faltar). O Studio explica o que vai ser copiado e pede o seu aceite. Escolha a origem:
   - o **arquivo oficial** `skse64_2_03_01.7z` (baixe na [página do SKSE no Nexus](https://www.nexusmods.com/skyrimspecialedition/mods/30379);
     exige conta). O Studio acha o arquivo na pasta Downloads, ou você escolhe o `.7z`/`.zip` ou a pasta já extraída.
     O `.7z` é aberto pelo `tar.exe` do próprio Windows: não precisa do 7-Zip;
   - ou o **build do código-fonte oficial** do SKSE (tag `v2.3.1`) que vem dentro do ModBridge.

   O SKSE vai para a pasta do jogo (`skse64_loader.exe`, `skse64_1_7_104.dll`, `Data\Scripts\*.pex`). Não pede
   administrador e não altera o `SkyrimSE.exe`. Arquivos que já estavam lá são guardados e voltam ao desinstalar.
4. **Instalar** (alvo "Skyrim Special Edition (Steam) 1.7.104"). Copia para a pasta do jogo:

   ```
   Data\SKSE\Plugins\ModBridge.dll, ModBridge.toml
   Data\Scripts\MB_*.pex
   Data\ModBridge.esp                       (ativado no Plugins.txt como *ModBridge.esp)
   Data\Meshes\ModBridge\..., Data\Textures\ModBridge\...   (avatares, quando houver)
   ```

   Tudo o que o ModBridge copia fica anotado em `Data\SKSE\ModBridge\install.json` (o manifesto).
5. **Ligar bAlwaysActive=1** (recomendado). Sem isso o Skyrim pausa quando perde o foco, e o Studio na frente deixa o
   jogo parado. O Studio grava em `Documentos\My Games\Skyrim Special Edition\SkyrimCustom.ini`, seção `[General]`: esse
   arquivo é lido depois do `Skyrim.ini`, sobrepõe-o e nunca é reescrito pelo launcher (o `Skyrim.ini` volta ao padrão
   quando o launcher restaura as configurações).

## Abrir pelo SKSE

Sempre abra o jogo pelo botão **Abrir com SKSE** do Studio (ele roda o `skse64_loader.exe` da pasta do jogo). Pelo
launcher ou pela biblioteca da Steam o SKSE não carrega, e o ModBridge também não. Abrir pelo `skse64_loader.exe` também
não dispara a atualização automática da Steam.

Com o jogo aberto e um save carregado, o cartão passa a "Conectado" e `modbridge status` mostra a sessão `skyrim-1`
(quando o plugin estiver pronto: veja a situação no topo).

## Desligar no jogo

O `ModBridge.esp` dá ao personagem o poder menor **"ModBridge"**. Usá-lo abre uma caixa com **Ligar**, **Desligar** e
**Dispensar a companheira**. Desligar para as quests e os scripts do ModBridge e solta a companheira, que continua
como seguidora comum do jogo. Faça isso antes de desinstalar.

## Desinstalar

1. No jogo: poder "ModBridge" → **Desligar**, salve e saia.
2. No Studio: **Jogar** → Skyrim → **Remover**. O Studio:
   - apaga só os arquivos do manifesto e devolve os que tinham sido substituídos;
   - tira o `ModBridge.esp` do `Plugins.txt`;
   - desfaz o `bAlwaysActive` (volta ao valor de antes);
   - remove o SKSE **se foi o ModBridge que o instalou** e nenhum outro mod usa o SKSE (outros `.dll` em
     `Data\SKSE\Plugins`). Se houver, o SKSE fica.
3. Carregue o save: ele continua abrindo sem o mod. O jogo avisa que um plugin está faltando; confirme. Os scripts do
   ModBridge são mínimos (sem laço de `OnUpdate`), então não ficam rodando no save.

Arquivos copiados à mão (sem o manifesto, por exemplo pelo deploy de desenvolvimento) também são removidos, mas só os
que têm nome do ModBridge (`ModBridge.*`, `MB_*.pex`, `Meshes\ModBridge`, `Textures\ModBridge`).

## Versão desconhecida

Depois de uma atualização da Steam, o Studio mostra **"Skyrim X ainda não suportado (ModBridge suporta 1.7.104)"** e
não instala nada. O SKSE não carrega o plugin numa versão diferente, então o jogo abre normalmente, sem o ModBridge. O
caminho é esperar o SKSE e o ModBridge novos (novo SKSE → conferência das assinaturas → nova versão do ModBridge). Para
não ser pego de surpresa, abra o jogo pelo SKSE e, na Steam, deixe a atualização do Skyrim só "ao abrir o jogo".

## Limitações

- Só singleplayer e só a versão da Steam.
- A fala é legenda (sem voz sintetizada).
- Sem compatibilidade com frameworks de seguidor de terceiros.
- O build do SKSE que vem no ModBridge só traz os scripts Papyrus do SKSE se foi compilado numa máquina com o Creation
  Kit; sem eles, o Studio avisa e recomenda o arquivo oficial.
- O SHA-256 do `skse64_2_03_01.7z` oficial ainda não está fixado: o arquivo é conferido pelo conteúdo (loader +
  `skse64_1_7_104.dll` na versão 2.3.1).

## Para quem desenvolve

- `modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/scripts/fetch-deps.ps1`: baixa e compila o SKSE 2.3.1 e o `ianpatt/common` nos commits fixados
  (CMake do VS Build Tools 18 se não houver `cmake` no PATH) e monta `modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/plugin/.deps/skse-dist/` no layout
  do arquivo oficial. Com o Creation Kit instalado, compila também os scripts Papyrus do SKSE (usa uma cópia do
  `PapyrusCompiler` em `.deps` configurada para o .NET 4, sem precisar ligar o .NET 3.5).
- `modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/dist/`: saída do build do plugin, no layout da pasta do jogo (`Data\...`). É o que o instalador usa
  em desenvolvimento. O pacote do ModBridge não leva nada dele.
- Os testes do instalador (`host/tests/ModBridge.Runtime.Tests/SkseInstallerTests.cs`) usam pastas falsas: nunca
  tocam a instalação real.
