const ALERTA = 12; // metros

export default event("sound.played", async (ctx, e) => {
  const { sound, position, category = "sem categoria" } = e.data;
  const eu = ctx.session.hasCapability("player.query") ? await ctx.session.player.getLocal() : null;
  const longe = distance(eu, position); // infinito se faltar uma das posições

  ctx.log.info(`som ${sound} (${category}) a ${longe.toFixed(1)} m; total: ${ctx.state.increment("total")}`);
  if (category === "hostile" && longe <= ALERTA && ctx.session.hasCapability("player.look")) {
    await ctx.session.player.lookAt(position);
    ctx.log.info("perigo por perto: o jogador virou para o som.");
  }
});
