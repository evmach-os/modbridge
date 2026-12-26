const falas = ["Oi! Que bom te ver.", "Você de novo? Adoro companhia!", "Pode contar comigo para o que precisar."];

export default event("companion.interact", async (ctx, e) => {
  const vez = ctx.state.increment("conversas");
  ctx.log.info(`conversa nº ${vez} com ${e.sourceId}`);
  if (!e.targetId || !ctx.session.hasCapability("companion.control")) return;

  if (e.sourceId) await ctx.session.companions.lookAtEntity(e.targetId, e.sourceId);
  await ctx.session.companions.say(e.targetId, falas[(vez - 1) % falas.length]);
});
