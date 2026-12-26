import { partida } from "../../Compartilhado/partida";

export default action("encerrar-partida", (ctx, args) => {
  if (!partida.emAndamento()) {
    ctx.log.info("não há partida em andamento.");
    return;
  }

  partida.fase = "fim";
  const pontos = partida.pontos + (args.vitoria ? 50 : 0);
  const recorde: number = ctx.state.get("recorde", 0);
  if (pontos > recorde) ctx.state.set("recorde", pontos);
  ctx.log.info(`=== fim (${args.vitoria ? "vitória" : "derrota"}): ${pontos} ponto(s). Recorde: ${Math.max(pontos, recorde)} ===`);
  ctx.fire(partida.limpar);
}, { description: "Termina a partida: placar final e recorde." });
