import { partida } from "../../Compartilhado/partida";

export default event("entity.died", async (ctx, e) => {
  if (!partida.emAndamento()) return;
  if (e.sourceId === partida.jogador) {
    ctx.log.warn("o jogador caiu na arena!");
    await ctx.actions.run("encerrar-partida", { vitoria: false });
  } else if (partida.vivos.delete(e.sourceId)) {
    partida.pontos += e.targetId === partida.jogador ? 10 : 5;
    ctx.log.info(`inimigo abatido! ${partida.pontos} ponto(s); restam ${partida.vivos.size}.`);
  }
});
