# mb-esp — gerador do `ModBridge.esp`

Gera o plugin do Skyrim SE (`modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/esp/ModBridge.esp`, flag ESL) a partir de uma descrição em texto
(`modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/esp/ModBridge.esp.toml`). O `.esp` é binário (sem diff nem revisão); a descrição é o que se edita e
revisa. Decisão: [PLANO-SKYRIM §0 item 6](../../docs/propostas/PLANO-SKYRIM.md). Desenho dos registros e form ids:
[modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/README.md](https://github.com/evmach-os/modbridge-conectores/blob/main/conectores/theelderscrolls5skyrimspecialedition/README.md).

Console .NET 10 (`src/MbEsp`, executável `mb-esp`) + testes xUnit (`tests/MbEsp.Tests`), na solução do host
(`host/ModBridge.sln`). Sem dependências de pacote: o leitor de TOML (subconjunto), o gravador e o leitor de plugins são
próprios.

## Comandos

```
dotnet run --project tools/mb-esp/src/MbEsp -- <comando> ...

mb-esp build   <descrição.toml> [--out <arquivo.esp>] [--lock <vanilla.lock.toml>]
mb-esp verify  <descrição.toml> [--esp <arquivo.esp>] [--lock <vanilla.lock.toml>] [--data <pasta Data>]
mb-esp resolve <descrição.toml> [--data <pasta Data do Skyrim>] [--lock <vanilla.lock.toml>]
mb-esp dump    <plugin.esp|esm> [--type NPC_,QUST] [--edid <trecho>] [--hex]
```

| Comando | Faz |
| --- | --- |
| `build` | Gera o `.esp` (padrão: a descrição sem o `.toml`). Determinístico: mesma descrição + trava → mesmos bytes |
| `verify` | Gera em memória e compara com o `.esp` versionado (sai com 1 e mostra o primeiro byte diferente). É o passo do CI. Com `--data`, confere também a trava contra os masters instalados |
| `resolve` | Lê `Skyrim.esm`/`Update.esm` (os masters da descrição, na pasta `--data`, `SKYRIM_DATA` ou a da Steam) e grava a trava `vanilla.lock.toml` com cada EditorID vanilla usado → `Plugin|0xIDLOCAL|TIPO` |
| `dump` | Lista registros e subregistros (texto, hex curto, VMAD decodificado). Serve para o gerado e para os vanilla |

Fluxo ao mudar a descrição:

```powershell
dotnet run --project tools/mb-esp/src/MbEsp -- resolve modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/esp/ModBridge.esp.toml   # só se usou forma vanilla nova
dotnet run --project tools/mb-esp/src/MbEsp -- build   modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/esp/ModBridge.esp.toml
dotnet test --project tools/mb-esp/tests/MbEsp.Tests
```

A trava existe para o `build`/`verify` rodarem **sem o jogo** (o CI não tem o `Skyrim.esm`). Nada da Bethesda é
copiado: a trava só guarda form ids.

## Descrição (`*.esp.toml`)

Referência a uma forma, em qualquer campo: o EditorID de um registro da própria descrição; o EditorID de uma forma
vanilla (procurado na trava; o tipo esperado é conferido); ou um literal `"Skyrim.esm|0x000014"`. Os registros da
descrição têm `id` (local, `0x800`–`0xFFF`, a faixa de um ESL; fora disso é erro) e `edid`. No arquivo, o índice do
master próprio é o número de masters (`0x02` com `Skyrim.esm` + `Update.esm`).

| Seção | Registro | Campos |
| --- | --- | --- |
| `[plugin]` | `TES4` | `author`, `description`, `masters` (ordem = índice), `light` (ESL, padrão `true`) |
| `[[npc]]` | `NPC_` | `name`, `short_name`, `template`, `template_flags` (`traits`, `stats`, `factions`, `spells`, `ai_data`, `ai_packages`, `base_data`, `inventory`, `script`, `def_pack_list`, `attack_data`, `keywords`), `race`, `voice`, `class`, `flags` (`female`, `essential`, `unique`, `auto_calc`, `pc_level_mult`, `protected`...), `level`/`level_mult`, `calc_min`, `calc_max`, `speed_mult`, `disposition`, `bounds` (6 números), `factions` (`[[forma, rank], ...]`), `items` (`[[forma, qtd], ...]`), `outfit`, `skin` (WNAM), `packages`, `ai = { aggression, confidence, energy, morality, mood, assistance }`, `stats = { skill, health, magicka, stamina }`, `height`, `weight`, `script`/`properties` |
| `[[quest]]` + `[[quest.alias]]` | `QUST` | `name`, `flags` (`start_game_enabled`, `starts_enabled`, `run_once`, ...), `priority`, `type`, `script`, `properties`; alias: `id`, `name`, `flags` (`optional`, `allow_disabled`, `essential`, `protected`, ...), `forced` (referência forçada), `factions`, `packages`, `script`, `properties` |
| `[[package]]` | `PACK` | `pkdt`/`psdt` (12 bytes em hex, copiados de um pacote vanilla equivalente), `conditions`, `owner_quest`, `template` + `template_version`, `inputs` (`{ type = "Bool"/"Float"/"Int", value }`, `{ type = "SingleRef", ref }`, `{ type = "Location", location_type, ref, radius }`), `unam` (índices), `xnam` |
| `[[spell]]` | `SPEL` | `name`, `description`, `type` (`spell`, `power`, `lesser_power`, `ability`...), `equip_type`, `casting`, `delivery`, `cost`, `manual_cost`, `effects = [{ effect, magnitude, area, duration }]` |
| `[[magic_effect]]` | `MGEF` | `name`, `description`, `archetype` (`script`, `value_modifier`), `casting`, `delivery`, `flags` (`no_magnitude`, `no_area`, `painless`, `hide_in_ui`...), `script`/`properties` |
| `[[message]]` | `MESG` | `title`, `text`, `message_box` (padrão `true`), `display_time`, `buttons` |
| `[[static]]` | `STAT` | `marker` (flag "is marker"), `bounds`, `model`, `max_angle` |
| `[[misc]]` | `MISC` | item que se pega e larga: `name`, `model` (relativo a `Data\Meshes\`, com colisão), `bounds`, `value`, `weight` |
| `[[faction]]` | `FACT` | `name`, `flags` (`hidden`, `track_crime`, ...), `ranks` |
| `[[armor]]` | `ARMO` | `name`, `flags` (`non_playable`), `biped_slots` (30–61), `armor_type` (`light`, `heavy`, `clothing`), `race`, `addons`, `value`, `weight`, `armor_rating`, `description` |
| `[[armor_addon]]` | `ARMA` | `race`, `additional_races`, `biped_slots`, `armor_type`, `priority = { male, female }`, `weight_slider = { male, female }`, `male_model`, `female_model`, `male_model_1st`, `female_model_1st` (relativos a `Data\Meshes\`) |

Propriedades de script (`properties = { Nome = {...} }`, gravadas em ordem alfabética): `{ form = "..." }`,
`{ alias = N }` (alias da própria quest), `{ int = 1 }`, `{ float = 0.5 }`, `{ bool = true }`, `{ string = "..." }`.
Condições (`conditions = [{ function, form, op, value, or }]`): `GetFactionRank`, `GetInFaction`, `GetIsID`, `GetDead`;
operadores `==`, `!=`, `>`, `>=`, `<`, `<=`; sempre no sujeito.

Os trechos de avatar do `tools/mb-avatar` (`modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/dist/avatar/mb-avatar/<nome>.esp.toml`) já vêm neste formato
e são colados na descrição.

## Formato gravado

- Cabeçalho `TES4`: `HEDR` (versão 1.71, número de registros + grupos, próximo id livre), `CNAM`, `SNAM`, `MAST`+`DATA`
  por master; flag ESL `0x200`; versão de formulário 44.
- Grupos de topo na ordem do jogo (`FACT`, `MGEF`, `SPEL`, `ARMO`, `STAT`, `NPC_`, `QUST`, `PACK`, `ARMA`, `MESG`),
  registros por form id, carimbos de controle de versão zerados, sem compressão.
- Ordem dos subregistros de cada tipo conferida contra o `Skyrim.esm` (com o `dump`). `VMAD` versão 5, formato de
  objeto 2; na quest, a parte de fragmentos vai sem fragmentos (nome de arquivo vazio, como o CK grava) e com os
  scripts dos aliases.
- Textos em Windows-1252 (plugin não localizado). Caractere fora dele é erro.

## Pacotes (PACK)

Os pacotes são gerados a partir de templates vanilla (`FollowerPackageTemplate`, `HoldPosition`, `Sandbox`), com os
dados de entrada (`ANAM`/`CNAM`/`PTDA`/`PLDT`, `UNAM`, `XNAM`) e o `PKDT` copiados de pacotes vanilla equivalentes
(`PlayerFollowerPackage`, `dunGeirmundHoldPositionPackageStart32`, `DefaultSandboxCurrentLocation1024`), mais a
condição `GetFactionRank MB_OrderFaction`. Estão validados só no formato (testes e `dump`); a validação em jogo é da
frente do plugin.

## Leitor

`EspReader` lê qualquer ESM/ESP do Skyrim SE (registros comprimidos com zlib, `XXXX`, grupos aninhados) e pode pular
grupos inteiros (`CELL`, `WRLD`... no `resolve`). `Vmad.Decode` lê os VMAD das quests vanilla, inclusive fragmentos.
