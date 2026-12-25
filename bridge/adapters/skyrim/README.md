# mb-adapter-skyrim — Skyrim Special Edition

Adaptador Rust do Skyrim SE (id de jogo `skyrim`, fase 8 / v0.4). O shim é o plugin SKSE
`ModBridge.dll` (`games/skyrim/`), que embute o `mb-shim` (`bridge/crates/mb-shim`) e fala o Game
Link (`127.0.0.1:47800`) com o bridge por **um só link** (`SIDE_BOTH`).

- Roteamento: `RouteTarget::Any` (o plugin atende tudo o que declarou).
- `CAPABILITIES`: tudo o que o Skyrim pode declarar (todas as capacidades de jogo menos
  `world.block`, `world.blocks` e `companion.dig`). O plugin declara no `Hello` só o que já
  implementa, por marco (ver [PLANO-SKYRIM](../../../docs/propostas/PLANO-SKYRIM.md) §5 e §11);
  enquanto isso, o que falta responde `UNAVAILABLE`.
- Convenções (CONTRACTS §22.8): metros (70 unidades = 1 m), eixo z para cima, RefID em hex
  (`"0x00012345"`), forma base `"Plugin.esm|0xLLLLLL"`. O crate tem os ajudantes
  `format_ref_id`, `parse_ref_id`, `parse_form_key`, `units_to_m` e `m_to_units`.
