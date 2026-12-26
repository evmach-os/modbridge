import { ONDAS, partida } from "../../Compartilhado/partida";

export default action("iniciar-partida", (ctx) => {
  if (!partida.centro) {
    ctx.log.warn("a arena ainda não foi montada (veja Conexoes/montar.ts).");
    return;
  }

  ctx.log.info(`=== partida nº ${ctx.state.increment("partidas")}: ${ONDAS} ondas. Prepare-se! ===`);
  ctx.fire(async (ctx) => {
    await partida.limpar(ctx);
    partida.zerar("lutando");
    await ctx.actions.run("proxima-onda");
  });
}, { description: "Zera o placar e começa uma partida nova." });
