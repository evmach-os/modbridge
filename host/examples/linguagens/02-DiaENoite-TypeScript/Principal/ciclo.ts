// A cada 10 s avança um quarto do dia; a cada 3 avanços, troca o clima.
const INTERVALO = 10000;

export default component({
  onStart(ctx) {
    if (ctx.session.hasCapability("world.query", "world.time")) ctx.log.info("ciclo de dia e noite ligado.");
    else ctx.log.warn("a sessão não tem world.query + world.time: o ciclo fica parado.");
  },

  async onTick(ctx) {
    // every é verdadeiro na primeira chamada: o primeiro tique só marca o começo.
    if (!ctx.time.every("ciclo", INTERVALO) || ctx.time.tickCount === 1) return;
    if (!ctx.session.hasCapability("world.query", "world.time")) return;

    const mundo = await ctx.session.world.get();
    await ctx.actions.run("avancar-hora", { hora: mundo.timeOfDayMs, duracaoDoDia: mundo.dayLengthMs });
    if (ctx.state.increment("avancos") % 3 === 0) await ctx.actions.run("trocar-clima");
  },
});
