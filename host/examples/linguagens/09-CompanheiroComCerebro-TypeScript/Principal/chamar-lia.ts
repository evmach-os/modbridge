import { lia } from "../Compartilhado/lia";

export default component({
  async onStart(ctx) {
    if (!ctx.session.hasCapability("companion.spawn")) {
      ctx.log.warn("a sessão não tem companion.spawn: sem a Lia.");
      return;
    }
    const achada = (await ctx.session.companions.list()).find((c) => c.name === "Lia");
    lia.id = (achada ?? (await ctx.session.companions.spawn({ name: "Lia" }))).id;
    ctx.log.info("Lia chegou. Fale com ela pelo chat.");
  },

  async onStop(ctx) {
    if (ctx.stopReason === "shutdown" && lia.id) await ctx.session.companions.despawn(lia.id);
  },
});
