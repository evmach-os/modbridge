# Origem

Partes deste crate foram adaptadas do crate `scripts` da [Evengia](https://github.com/evmach-os/evengia), commit `d7061d1`,
da mesma titular (Evmach Tecnologia Ltda). Os dois evoluem separados; correção de segurança feita num deve ser avaliada no outro.

| Aqui | Na Evengia | O que mudou |
| --- | --- | --- |
| `clock.rs` | `relogio.rs` | conta por trecho executado, não pela chamada inteira |
| `lua.rs`, `preamble.lua` | `lua.rs`, `preambulo.lua` | cada tarefa é uma corrotina que pausa; cancelamento |
| `js.rs`, `preamble.js` | `typescript.rs`, `preambulo.js` | tarefas `async`, erro depois do `await`, cancelamento |
