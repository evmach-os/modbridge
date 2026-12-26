import { partida } from "../Compartilhado/partida";

export default component({
  async onConnected(ctx) {
    if (!ctx.session.hasCapability("player.query", "world.spawn", "world.despawn", "events.entity")) {
      ctx.log.warn("a arena precisa de player.query, world.spawn, world.despawn e events.entity: partida desligada.");
      return;
    }

    const eu = await ctx.session.player.getLocal();
    partida.jogador = eu.id;
    partida.centro = eu.position;
    // O tipo de inimigo muda de jogo para jogo: copia o de um NPC hostil que já exista.
    const npcs = ctx.session.hasCapability("npc.query") ? await ctx.session.npcs.list() : [];
    partida.inimigo = npcs.find((n) => n.isHostile && n.type)?.type ?? "zombie";
    ctx.log.info("arena montada; inimigos do tipo " + partida.inimigo);
    await ctx.actions.run("iniciar-partida");
  },

  async onDisconnected(ctx) {
    await partida.limpar(ctx);
    partida.zerar("esperando");
  },
});
