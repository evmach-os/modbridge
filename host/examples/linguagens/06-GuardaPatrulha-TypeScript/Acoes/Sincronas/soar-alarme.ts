import { guarda } from "../../Compartilhado/guarda";

export default action("soar-alarme", (ctx, args) => {
  const ligado = args.ligado !== false;
  const id = guarda.id;
  if (!id || guarda.alarme === ligado) return;
  guarda.alarme = ligado;

  if (ligado) {
    ctx.log.warn("ALARME! O guarda viu o jogador.");
    ctx.actions.cancel("patrulhar");
  } else {
    ctx.log.info("alarme desligado: o guarda volta à ronda.");
  }

  // O que espera o jogo vai no fire.
  ctx.fire(async (ctx) => {
    if (ctx.session.hasCapability("npc.say")) {
      await ctx.session.npcs.say(id, ligado ? "Alto lá! Quem vem aí?" : "Deve ter sido o vento...");
    }
    if (!ligado) await ctx.actions.run("patrulhar");
    else if (guarda.jogador && ctx.session.hasCapability("npc.look_at")) await ctx.session.npcs.lookAtEntity(id, guarda.jogador);
  });
}, { description: "Liga o alarme do guarda (ou desliga, com ligado = false)." });
