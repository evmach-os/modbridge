import { assistente } from "../Compartilhado/assistente";

const NOME = "Assistente";

export default component({
  async onStart(ctx) {
    assistente.modo = ctx.state.get("modo", "coletar");
    if (!ctx.session.hasCapability("companion.spawn", "companion.control")) {
      ctx.log.warn("a sessão não tem companion.spawn + companion.control: sem assistente.");
      return;
    }

    const achado = (await ctx.session.companions.list()).find((c) => c.name === NOME);
    assistente.id = (achado ?? (await ctx.session.companions.spawn({ name: NOME }))).id;
    ctx.log.info(`${NOME} pronto; modo: ${assistente.modo}. Interaja com ele para trocar.`);
  },

  async onTick(ctx) {
    if (!assistente.id) return;
    if (assistente.modo === "seguir") {
      if (!ctx.commands.isRunning("seguir")) {
        ctx.commands.run(ctx.commands.followPlayer({ npcOrCompanionId: assistente.id, minDistance: 2, maxDistance: 8 }), "seguir");
      }
      return;
    }

    ctx.commands.cancel("seguir");
    if (ctx.time.every("coleta", 3000)) await ctx.actions.run("coletar");
  },

  async onStop(ctx) {
    if (ctx.stopReason === "shutdown" && assistente.id) await ctx.session.companions.despawn(assistente.id);
  },
});
