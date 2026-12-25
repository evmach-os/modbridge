# Verificação v0.4.0: suítes automáticas

Rodado em 21/12/2026, no Windows 11 (branch `main`, commits até `2ec9cde`), com outro agente testando o Skyrim no jogo
ao mesmo tempo. Ferramentas: Rust 1.99.0, .NET SDK 10.0.402, JDK 25.0.5 (Microsoft), Python 3.15.0 com Pillow 13.0.0.

Nada foi feito na pasta do jogo nem em `games/skyrim/plugin`. Os testes do mb-avatar só **leem** os BSA vanilla. Os
testes do motor-llm que usam modelo rodaram **só na CPU** (`CUDA_VISIBLE_DEVICES=""`), para não disputar a GPU com o
Skyrim. Não houve commit e nenhuma chave de API foi usada: os testes online do motor-llm usam o servidor HTTP falso.

Os tempos são de relógio, contados da rodada final de cada suíte.

## Resumo

| # | Suíte | Resultado final | Correções |
| --- | --- | --- | --- |
| 1a | Rust `cargo test --workspace` (bridge) | ✅ 348 passaram, 0 falharam, 9 ignorados | 2 testes desatualizados (contagem de capacidades) |
| 1b | Rust `cargo clippy … -D warnings` (bridge) | ❌ ~195 avisos (falha antiga, não é regressão da v0.4) | nenhuma (pede decisão) |
| 2 | .NET `dotnet test --solution host/ModBridge.sln` | ✅ 1326 passaram, 0 falharam, 5 pulados | 1 teste desatualizado e 1 instável |
| 3 | Minecraft `./gradlew build` | ✅ build OK (o mod não tem testes) | — |
| 4 | mb-esp: xUnit e `verify` | ✅ 30 de 30 passaram, o ESP confere | — |
| 5 | mb-avatar: unittest e `validate` | ✅ 28 de 28 passaram e 15 de 15 `.nif` OK | — |
| 6 | Papyrus `build-papyrus.ps1` | ✅ 5 de 5 compilam e `-Check` OK | — |
| 7 | motor-llm: cargo test, clippy, build e lint do painel e `rodar.ps1 -Acao testes` | ✅ (ver a seção 7) | 3 asserts de versão do protocolo e o ignore do ESLint |
| 8 | CI `.github/workflows/ci.yml` | ✅ ajustado | job `mb-avatar` novo |

---

## 1. Rust (bridge)

| Comando | Resultado | Contagens | Tempo |
| --- | --- | --- | --- |
| `cargo test --workspace` (1ª rodada) | ❌ parou no primeiro crate com falha | `mb-adapter-mock`: 73 passaram e 1 falhou | 57 s (com compilação) |
| `cargo test --workspace --no-fail-fast` (2ª rodada) | ❌ | `mock_e2e`: 14 passaram e 1 falhou | 48 s |
| `cargo test --workspace --no-fail-fast` (final) | ✅ | 348 passaram, 0 falharam, 9 ignorados (40 binários de teste) | 32 s |
| `cargo clippy --workspace --all-targets -- -D warnings` | ❌ | ~195 avisos (ver as falhas que ficaram) | ~1 min |

Os 9 ignorados são os testes manuais do `mb-media` (captura de tela e áudio, que precisam de janela ou dispositivo),
marcados com `#[ignore]`.

## 2. .NET (host)

Com `MODBRIDGE_BRIDGE_EXE=bridge/target/debug/modbridge-bridge.exe` (gerado pelo passo 1).

| Comando | Resultado | Contagens | Tempo |
| --- | --- | --- | --- |
| `dotnet test --solution host/ModBridge.sln` (1ª rodada) | ❌ | 1331 testes: 1324 passaram, 2 falharam, 5 pulados | 5 min 17 s |
| `dotnet test --project host/tests/ModBridge.IntegrationTests --filter-class …GameToolsTests --filter-class …PartnerSkyrimProfileTests` (3 vezes) | ✅ nas 3 | 17 de 17 passaram em cada uma | 15–16 s cada |
| `dotnet test --solution host/ModBridge.sln` (final) | ✅ | **1331 testes: 1326 passaram, 0 falharam, 5 pulados** | 4 min 32 s |

Tempo de cada assembly na rodada final:

| Assembly | Resultado | Tempo |
| --- | --- | --- |
| ModBridge.IntegrationTests | aprovado | 4 min 26 s |
| ModBridge.Mcp.Tests | aprovado | 17,5 s |
| ModBridge.Runtime.Tests | aprovado | 12,2 s |
| ModBridge.Studio.Tests | aprovado | 9,6 s |
| ModBridge.Ai.Tests | aprovado (4 pulados) | 6,8 s |
| MbEsp.Tests | aprovado | 5,2 s |
| ModBridge.Memory.Tests | aprovado | 4,4 s |

Pulados, todos esperados:

- `RealMotorTests` × 4: precisam do motor-llm de verdade aberto.
- `ControlApiTests.MissingCapability_ServerSide_ThrowsCapabilityMissing`: o mock declara todas as capacidades.

## 3. Minecraft

| Comando | Resultado | Contagens | Tempo |
| --- | --- | --- | --- |
| `JAVA_HOME=…jdk-25.0.5.103-hotspot ./gradlew build --stacktrace` | ✅ BUILD SUCCESSFUL (tudo UP-TO-DATE) | `:test NO-SOURCE` | 3,6 s |
| `./gradlew build --rerun-tasks --stacktrace` (compilação completa forçada) | ✅ BUILD SUCCESSFUL | 16 tarefas executadas; sem testes (`src/test` não existe) | 24 s |

## 4. mb-esp

| Comando | Resultado | Contagens | Tempo |
| --- | --- | --- | --- |
| `dotnet test --project tools/mb-esp/tests/MbEsp.Tests` | ✅ | 30 de 30 passaram | 7,6 s |
| `dotnet run --project tools/mb-esp/src/MbEsp/MbEsp.csproj -c Release -- verify games/skyrim/esp/ModBridge.esp.toml` | ✅ `games/skyrim/esp/ModBridge.esp confere com a descrição (SHA-256 d58875e8…887cae)` | — | 4,9 s |

O `MbEsp.Tests` também roda dentro da solução, no passo 2.

## 5. mb-avatar

| Comando (em `tools/mb-avatar`) | Resultado | Contagens | Tempo |
| --- | --- | --- | --- |
| `python -m unittest discover -s tests -t . -v` (com o jogo instalado, só leitura) | ✅ OK | 28 passaram, 0 falharam, 0 pulados | 29,5 s |
| A mesma suíte simulando uma máquina sem o jogo (`skyrim.find_game_dir` forçado a falhar) | ✅ OK | 28 testes, 11 pulados | 0,04 s |
| `python -m mb_avatar validate <nif> --sex <female\|male> --data-root ../../games/skyrim/dist/avatar` para os 15 `.nif` (5 avatares × principal, `_cabeca` e `_corpo`; `kael` é `male`) | ✅ | 15 de 15 com `"ok": true` e `"erros": []` | 22 s no total |

A simulação sem o jogo mostra o que o novo job do CI roda.

## 6. Papyrus

| Comando | Resultado | Tempo |
| --- | --- | --- |
| `games/skyrim/scripts/build-papyrus.ps1` | ✅ `nenhuma fonte mudou`; `hashes.txt` regravado sem diferença; `.pex` e ESP copiados para `games/skyrim/dist/Data` | 0,4 s |
| `games/skyrim/scripts/build-papyrus.ps1 -Check` | ✅ `hashes.txt confere com as fontes e os .pex` | 0,05 s |
| Compilação completa dos 5 `MB_*.psc` numa pasta temporária: mesmo `PapyrusCompiler.exe` de `plugin/.deps`, mesmos imports e flags do script, `-op` | ✅ `Batch compile of 5 files finished. 5 succeeded, 0 failed.` (0 erros e 0 avisos em cada) | 1,9 s |

Por que a compilação foi numa pasta temporária: o script só recompila o que mudou, e o `-Force` regravaria os `.pex`
versionados. O compilador não é determinístico, então isso geraria diff. Compilar numa pasta temporária prova que
todas as fontes compilam sem mexer em arquivos versionados.

## 7. motor-llm

| Comando | Resultado | Contagens | Tempo |
| --- | --- | --- | --- |
| `cargo test --workspace --no-fail-fast` (debug, sem variáveis) | ❌ | 111 passaram, 5 falharam, 5 ignorados | 7 min 51 s |
| Os testes que usam modelo, de novo (`--release`, `MOTOR_MODELOS`/`MOTOR_MODELO` apontando para os modelos do protótipo, CPU) | ❌ e depois ✅ | 1ª rodada: `escolher_pelo_canal` falhou (`versao_protocolo` 3 ≠ 2). Depois da correção: 7 de 7, incluindo `contrato_ponta_a_ponta` | 2 min 38 s |
| `cargo test --workspace --release --no-fail-fast` (final, com os modelos, CPU) | ✅ | **116 passaram, 0 falharam, 5 ignorados** (27 binários; inclui os 15 testes `online::testes` com o servidor falso) | 9 min 28 s |
| `cargo clippy --workspace --all-targets -- -D warnings` | ✅ sem avisos | — | 1 min 14 s |
| `corepack pnpm --silent run build` (painel) | ✅ | — | 47 s |
| `corepack pnpm --silent run lint` (1ª rodada) | ❌ 5 erros e 11 avisos | erros só em `pacotes/ui/dist/*.d.ts` | 39 s |
| `corepack pnpm --silent run lint` (depois da correção) | ✅ 0 erros e 11 avisos | os avisos são regras configuradas como aviso (`react-refresh/only-export-components`) | 10 s |
| `.\rodar.ps1 -Acao testes` (com as mesmas variáveis de modelo e CPU) | ✅ saída 0 | `cargo test --release -p motor -p nucleo -p protocolo`: 116 passaram, 0 falharam, 5 ignorados; clippy `--release` (com o app) limpo; build dos `pacotes/**`, build e lint do painel OK (0 erros e 11 avisos) | 10 min 16 s (a GPU continuou escondida) |

Os 5 ignorados são 1 teste longo (`sessenta_segundos_a_dois_quadros_por_segundo`) e 4 que precisam de internet
(Hugging Face e busca web).

Sobre o `rodar.ps1`: ele **já está no layout atual** (`$raiz = $aqui`, workspace pnpm próprio,
`--filter './pacotes/**'`), então o script não precisou de correção. O caminho antigo que sobrou é o dos **modelos**
(ver as falhas que ficaram).

Os testes CUDA (`cuda.rs`, `cuda_modelo.rs`) aparecem como `ok`. Como a GPU estava escondida, eles provavelmente saíram
cedo, sem placa: **não foram verificados de fato** nesta rodada.

## 8. CI (`.github/workflows/ci.yml`)

| Job | Comando no CI | Bate com o que rodei? |
| --- | --- | --- |
| `todo-lint` | `git grep` + regex | ✅ rodei o mesmo laço localmente: 167 TODOs, todos no formato |
| `rust` | `cargo build --workspace` + `cargo test --workspace` | ✅ (o CI **não** roda clippy, por isso não quebra com os avisos do 1b) |
| `dotnet` | `dotnet build … -c Release` + `dotnet test --solution host/ModBridge.sln -c Release --no-build` com `MODBRIDGE_BRIDGE_EXE` do job `rust` | ✅ mesma solução, que já inclui o `MbEsp.Tests` (rodei em Debug) |
| `minecraft` | `./gradlew build --stacktrace` (Java 25 Microsoft) | ✅ |
| `skyrim` | `mb-esp verify` (Release) + `build-papyrus.ps1 -Check` | ✅ os dois comandos idênticos ao que rodei |
| `mb-avatar` | **novo**: `setup-python` 3.x, `pip install pillow`, `python -m unittest discover -s tests -t . -v` em `tools/mb-avatar` | ✅ sem o jogo no runner: 17 rodam e 11 pulam sozinhos (simulado acima) |

O job `skyrim` já existia e cobre o ESP e o Papyrus. Faltava o `mb-avatar`, que foi acrescentado. O `validate` dos
`.nif` fica fora do CI: `games/skyrim/dist/` está no `.gitignore` (os avatares vão no pacote, não no git), então os
`.nif` não existem no runner. Também atualizei o comentário da primeira linha do workflow, que lista o que o CI cobre.

---

## Correções feitas

1. **`bridge/adapters/mock/src/tests.rs:1890`**: `info.capabilities.len()` passou de 44 para **45**. O complemento
   do protocolo 1.9 (CONTRACTS §22.9, commit `effbcbf`) acrescentou `world.objects` às `GAME_CAPABILITIES`. O teste do
   próprio crate (`tests.rs:56`) e o do `mb-core` já esperavam 45. Saída antes da correção:
   ```
   thread 'tests::runs_as_core_session' panicked at adapters\mock\src\tests.rs:1890:5:
   assertion `left == right` failed
     left: 45
    right: 44
   ```
2. **`bridge/bridge-app/tests/mock_e2e.rs:178`**: `names.len()` passou de 44 para **45**, pelo mesmo motivo. A lista
   logo acima já conferia `"world.objects"` com o comentário "Complemento do 1.9".
   ```
   thread 'sessions_and_capabilities' panicked at bridge-app\tests\mock_e2e.rs:178:5:
     left: 45
    right: 44
   ```
3. **`host/tests/ModBridge.IntegrationTests/Ai/GameToolsTests.cs`**: a lista esperada das ferramentas do jogador ganhou
   `procurar_objetos`, entre `ativar` e `ver_arredores`. É a ferramenta nova da §22.9 (`GameToolset.Objects.cs`:
   "aparece para a companheira e para o jogador quando o jogo declara a capacidade").
   ```
   Assert.Equal() Failure: Collections differ at index 11
   Expected: "ver_arredores"
   Actual:   "procurar_objetos"
   ```
4. **motor-llm `nucleo/tests/escolher_modelo.rs:332`** e **`nucleo/tests/contrato.rs:148-149` e `:319`**:
   `versao_protocolo` passou de 2 para **3**, e o comentário foi atualizado. O commit `b0d302c` (provedores online)
   subiu `VERSAO_PROTOCOLO` para 3 de propósito, como está documentado em `docs/ONLINE.md` ("`VERSAO_PROTOCOLO` = 3")
   e em `docs/INTEGRACAO_MODBRIDGE.md`. O `contrato_ponta_a_ponta` passava só porque **pula em silêncio** sem o modelo
   `Qwen3.5-0.8B`. Com o modelo, teria falhado também.
   ```
   thread 'escolher_pelo_canal' panicked at nucleo\tests\escolher_modelo.rs:332:5:
   assertion `left == right` failed
     left: 3
    right: 2
   ```
5. **motor-llm `eslint.config.js`**: o ignore `'dist'` virou `'**/dist'`. Com o repo independente (pacotes em
   `pacotes/`), o lint passou a ler `pacotes/ui/dist/*.d.ts`, que é saída gerada e está no `.gitignore`, e dava
   5 erros (`no-unused-vars`, `no-explicit-any`). Nenhum erro estava em código-fonte.
6. **`.github/workflows/ci.yml`**: job novo `mb-avatar` e o comentário do cabeçalho atualizado.

## Falhas que ficaram

### A. `cargo clippy --workspace --all-targets -- -D warnings` (bridge): ~195 avisos

Não é regressão da v0.4. São lints do clippy do Rust 1.99 em código de várias versões. Por exemplo,
`engine.rs:124` vem do commit `3f85062`, e o CI nunca rodou clippy. A maior parte está em `adapters/mock` (130) e
`mb-media` (47). Corrigir tudo não é uma "regressão pequena", e uma parte pede decisão: o `result_large_err` pede para
pôr o erro num `Box` ou liberar o lint no workspace. Por isso nada foi mexido. Os avisos por tipo:

```
 65  the `Err`-variant returned from this function is very large (>= 632 bytes)   [clippy::result_large_err]
 23  this `if` statement can be collapsed                                         [collapsible_if]
 13  struct update has no effect, all the fields ... already been specified      [needless_update]
~55  using `clone` on type `Vec3`/`ProtocolVersion` which implements `Copy`        [clone_on_copy]
  4  using `chunks_exact` with a constant chunk size (use `as_chunks`)
  2  manual implementation of `.is_multiple_of()`
  4  deref which would be done by auto-deref
  …  field_reassign_with_default, double_ended_iterator_last, too_many_arguments (8/7)
```

Primeiros erros com `-D warnings`:

```
error: deref which would be done by auto-deref        --> crates\mb-core\src\capability.rs:222:67
error: using `clone` on type `ProtocolVersion` which implements the `Copy` trait --> crates\mb-core\src\engine.rs:124:36
error: could not compile `mb-core` (lib) due to 4 previous errors
```

Sugestão: rodar `cargo clippy --fix` (resolve cerca de 100 automaticamente) e decidir sobre o `result_large_err`.
Depois disso, dá para pôr o clippy no job `rust` do CI.

### B. Instável: `PartnerSkyrimProfileTests.SkyrimProfile_RunsTheCompanionAgainstTheMock`

Falhou 1 vez na 1ª rodada completa do .NET. Passou 3 de 3 vezes rodando só a classe, e passou na rodada completa
seguinte. Na falha, o `interact` com o baú foi interrompido: antes, a companheira estava atacando um Zumbi do mock
(`OnPartnerSight`) e o modo voltou para ocioso. É uma corrida entre o `!abrir mock:chest` e o combate ou a
movimentação do cérebro, no mock compartilhado por várias classes de teste.

```
[OnPartnerActionFinished] o parceiro terminou attack: ok.
[OnFoeDefeated] Bento derrubou mock-npc-4 (1 nesta execução).
[PartnerBrain] Bento #2: chegando → ocioso (modo escolhido pelo dono).
[OnPartnerActionFinished] o parceiro terminou interact: interrompida (interrupted).
[OnChatCommand] usar o objeto: não deu (interrupted) — Fui interrompida antes de usar isso.
  em …PartnerSkyrimProfileTests.SkyrimProfile_RunsTheCompanionAgainstTheMock() em …\PartnerMultiGameTests.cs:208
```

### C. motor-llm: testes que dependem de modelo falham (em vez de pular) quando o modelo não está no repo novo

Os testes procuram os modelos em `<repo>/portable/dados/modelos`, que **não existe** no repo novo. Os modelos ficaram
na pasta de modelos do motor. Sem variáveis
de ambiente, falham 5 testes: `referencia`, `comparacao_modelo::rodada_curta` e os 3 do `escolher_modelo`.

```
thread 'motor_bate_com_a_referencia_oficial' panicked at motor\tests\referencia.rs:34:5:
rode antes: .\rodar.ps1 -Acao referencia -Modelo …
thread 'rodada_curta' panicked at nucleo\tests\comparacao_modelo.rs:24:68:
called `Result::unwrap()` on an `Err` value: Os { code: 3, kind: NotFound, message: "O sistema não pode encontrar o caminho especificado." }
```

Com `MOTOR_MODELOS` e `MOTOR_MODELO` apontando para os modelos do protótipo, todos passam (seção 7). Pede decisão:

- mover ou ligar os modelos para `motor-llm/portable/dados/modelos`; ou
- fazer esses testes pularem sem o modelo, como já faz o `contrato.rs`.

O `contrato.rs`, por sua vez, esconde falhas quando pula em silêncio, como aconteceu com a versão do protocolo.

## Arquivos alterados

- modbridge: `bridge/adapters/mock/src/tests.rs`, `bridge/bridge-app/tests/mock_e2e.rs`,
  `host/tests/ModBridge.IntegrationTests/Ai/GameToolsTests.cs`, `.github/workflows/ci.yml` e este arquivo.
- motor-llm: `nucleo/tests/escolher_modelo.rs`, `nucleo/tests/contrato.rs`, `eslint.config.js`.
- `games/skyrim/papyrus/hashes.txt` foi regravado pelo script com o mesmo conteúdo (sem diff na hora). As outras
  mudanças que aparecem no `git status` são do outro agente (teste do Skyrim no jogo), feitas depois da minha rodada
  do Papyrus: `games/skyrim/plugin/src/*.cpp`, `games/skyrim/papyrus/{source,compiled}/MB_ControlQuest.*` com o
  `hashes.txt`, `games/skyrim/tools/ModBridge.SkyrimE2E/Program.cs` e `games/skyrim/plugin/comprovacao/v04/`. O
  resultado da seção 6 vale para as fontes do commit `2ec9cde`.
