// O jogador fez um dos gestos criados em Principal/regras.ts.
export default event("vr.rule", async (ctx, e) => {
  const regra = e.data.rule;
  const s = ctx.session;
  ctx.log.info(`regra: ${regra} (${e.data.hand})`);
  if (!s.hasCapability("companion.spawn", "companion.control")) return;
  for (const amigo of await s.companions.list()) {
    if (regra === "chamar") await s.companions.follow(amigo.id, e.sourceId);
    else await s.companions.stop(amigo.id);
    ctx.log.info(`${amigo.name}: ${regra === "chamar" ? "vindo" : "parado"}`);
  }
});
