const NOME = "Amigo";
let amigo: string | undefined;

export default component({
  async onStart(ctx) {
    if (!ctx.session.hasCapability("companion.spawn")) {
      ctx.log.warn("a sessão não tem companion.spawn: não há companheiro para chamar.");
      return;
    }

    // Depois de uma recarga ele já está no mundo: procura antes de criar outro.
    const salvo = ctx.state.get("amigo");
    const todos = await ctx.session.companions.list();
    amigo = (todos.find((c) => c.id === salvo || c.name === NOME) ?? (await ctx.session.companions.spawn({ name: NOME }))).id;
    ctx.state.set("amigo", amigo);
    ctx.log.info(`${NOME} está aqui (${amigo}).`);

    if (ctx.session.hasCapability("companion.control")) {
      ctx.commands.run(ctx.commands.followPlayer({ npcOrCompanionId: amigo, minDistance: 2, maxDistance: 8 }), "seguir");
    }
  },

  async onStop(ctx) {
    // Numa recarga ele fica; só vai embora quando o projeto termina.
    if (ctx.stopReason === "shutdown" && amigo) {
      await ctx.session.companions.despawn(amigo);
      ctx.state.remove("amigo");
    }
  },
});
