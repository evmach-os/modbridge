import { assistente } from "../../Compartilhado/assistente";

export default event("companion.interact", async (ctx, e) => {
  if (!assistente.id || e.targetId !== assistente.id) return;
  assistente.modo = assistente.modo === "seguir" ? "coletar" : "seguir";
  ctx.log.info("modo: " + assistente.modo);
  if (assistente.modo === "seguir") ctx.actions.cancel("coletar");
  await ctx.session.companions.say(assistente.id, assistente.modo === "seguir" ? "Certo, vou com você." : "Deixa comigo, vou catar tudo!");
});
