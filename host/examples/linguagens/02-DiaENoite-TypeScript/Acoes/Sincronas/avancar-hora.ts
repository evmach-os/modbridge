export default action("avancar-hora", (ctx, args) => {
  if (!ctx.session.hasCapability("world.time")) {
    ctx.log.warn("a sessão não tem world.time: não dá para mudar a hora.");
    return;
  }

  const dia: number = args.duracaoDoDia ?? 1200000;
  const nova: number = ((args.hora ?? ctx.state.get("hora", 0)) + Math.floor(dia / 4)) % dia;
  ctx.state.set("hora", nova);
  ctx.log.info(`hora: ${Math.floor((nova * 100) / dia)}% do dia`);
  // Uma ação síncrona não espera o jogo: ctx.fire deixa a chamada rodando.
  ctx.fire((ctx) => ctx.session.world.setTime(nova));
}, { description: "Avança o relógio do mundo um quarto do dia." });
