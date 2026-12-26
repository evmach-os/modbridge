export default component({
  onStart(ctx) {
    const nina = ctx.memory("Nina");
    ctx.log.info(`Nina acordou com ${nina.episodeCount} lembrança(s).`);
    nina.setFact("ultimoInicio", ctx.time.now);
  },
});
