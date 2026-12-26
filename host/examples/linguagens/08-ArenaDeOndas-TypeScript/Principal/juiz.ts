import { ONDAS, partida } from "../Compartilhado/partida";

let proxima = 0;

/** O jogador ataca sozinho o inimigo mais próximo, para a arena andar também no mock. */
async function lutar(ctx: Ctx) {
  if (!ctx.session.hasCapability("player.query", "player.attack")) return;
  const eu = await ctx.session.player.getLocal();
  let alvo: EntityState | null = null;
  for (const id of [...partida.vivos]) {
    const inimigo = await ctx.session.findEntity(id);
    if (inimigo?.alive && (!alvo || distance(inimigo, eu) < distance(alvo, eu))) alvo = inimigo;
  }
  if (!alvo) return;

  if (ctx.session.hasCapability("player.look")) await ctx.session.player.lookAtEntity(alvo.id);
  if (distance(alvo, eu) <= 3.5) await ctx.session.player.attack(alvo.id);
  else if (ctx.session.hasCapability("player.movement")) await ctx.session.player.setMovement({ forward: 1, duration: 500 });
}

export default component({
  async onTick(ctx) {
    if (partida.fase === "pausa") {
      if (proxima === 0) proxima = ctx.time.now + 5000;
      if (ctx.time.now >= proxima) {
        proxima = 0;
        await ctx.actions.run("proxima-onda");
      }
      return;
    }
    if (partida.fase !== "lutando" || partida.criando) return;

    if (partida.vivos.size > 0) {
      if (!ctx.time.every("combate", 600)) return;
      try {
        await lutar(ctx);
      } catch (erro) {
        ctx.log.debug("combate:", String(erro)); // o alvo pode sumir no meio
      }
    } else if (partida.onda >= ONDAS) {
      await ctx.actions.run("encerrar-partida", { vitoria: true });
    } else {
      partida.fase = "pausa";
      ctx.log.info(`onda ${partida.onda} vencida! Próxima em 5 s.`);
    }
  },
});
