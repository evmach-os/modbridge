import { guarda } from "../Compartilhado/guarda";

const RAIO = 3;

export default component({
  async onConnected(ctx) {
    if (!ctx.session.hasCapability("npc.query", "npc.move_to")) {
      ctx.log.warn("a sessão não tem npc.query + npc.move_to: sem guarda e sem ronda.");
      return;
    }

    // O NPC pacífico mais perto do jogador vira o guarda.
    const eu = ctx.session.hasCapability("player.query") ? await ctx.session.player.getLocal() : null;
    const pacificos = (await ctx.session.npcs.list()).filter((n) => n.alive && !n.isHostile && n.position);
    const [escolhido] = eu ? pacificos.sort((a, b) => distance(a, eu) - distance(b, eu)) : pacificos;
    if (!escolhido) {
      ctx.log.warn("nenhum NPC pacífico por aqui para ser o guarda.");
      return;
    }

    // Em alguns jogos o eixo vertical é o z.
    const c = escolhido.position!;
    const deitado = ctx.session.capabilityParam("world.query", "up_axis") === "z";
    const ponto = (a: number, b: number) =>
      deitado ? { x: c.x + a, y: c.y + b, z: c.z } : { x: c.x + a, y: c.y, z: c.z + b };
    guarda.id = escolhido.id;
    guarda.casa = c;
    guarda.jogador = eu?.id ?? null;
    guarda.ronda = [ponto(RAIO, 0), ponto(0, RAIO), ponto(-RAIO, 0), ponto(0, -RAIO)];
    ctx.log.info(`guarda: ${escolhido.name} (${escolhido.id})`);
    await ctx.actions.run("patrulhar");
  },

  onDisconnected(ctx, motivo) {
    if (!guarda.id) return;
    ctx.log.info(`fim do turno do guarda (${motivo}).`);
    guarda.id = null;
  },
});
