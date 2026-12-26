interface Placar { total: number; causas: Record<string, number> }

// Cada morte no mundo chega aqui: e.sourceId = quem morreu, e.targetId = quem matou, e.data.cause = a causa.
export default event("entity.died", (ctx, e) => {
  const causa: string = e.data.cause || "desconhecida";
  const placar: Placar = ctx.state.get("placar", { total: 0, causas: {} });
  placar.total++;
  placar.causas[causa] = (placar.causas[causa] ?? 0) + 1;
  ctx.state.set("placar", placar);
  ctx.log.info(`${e.sourceId} caiu (${causa}). Total: ${placar.total}; por ${causa}: ${placar.causas[causa]}.`);
});
