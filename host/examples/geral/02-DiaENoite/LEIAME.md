# 02 — Dia e noite

Ação principal + **ações síncronas**.

- `Principal/DayNightCycle.cs`: a cada 10 s lê o mundo e chama `ctx.Actions.Run("avancar-hora", args)`; a cada
  3 avanços, `ctx.Actions.Run("trocar-clima")`.
- `Acoes/Sincronas/AdvanceTime.cs` (`[Action("avancar-hora")]`): calcula a próxima hora e dispara
  `World.SetTimeAsync` com `ctx.Fire(...)`.
- `Acoes/Sincronas/ChangeWeather.cs` (`[Action("trocar-clima")]`): alterna o clima com `ctx.Fire(...)`.

O que mostra:

- ações síncronas: rodam na hora, dentro do tick de quem chamou, e **não usam `await`** — chamadas ao jogo vão
  com `ctx.Fire` (erros aparecem no log);
- argumentos de ação (`ActionArgs.Of(("hora", ...))` e `args.Get("hora", padrao)`);
- cada ação tem o seu próprio `ctx.State`;
- as ações aparecem no botão "Executar ação" do Studio (funcionam sem argumentos).

Capacidades: `world.query` + `world.time` (hora) e `world.weather` (clima). Sem elas, o projeto avisa no log e
fica parado.
