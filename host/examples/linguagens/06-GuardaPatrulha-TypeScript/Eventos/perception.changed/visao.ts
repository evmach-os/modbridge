import { guarda } from "../../Compartilhado/guarda";

export default event("perception.changed", async (ctx, e) => {
  if (!guarda.jogador || e.sourceId !== guarda.id) return;
  if (e.data.gained_seen?.includes(guarda.jogador)) await ctx.actions.run("soar-alarme", { ligado: true });
  else if (e.data.lost_seen?.includes(guarda.jogador)) await ctx.actions.run("soar-alarme", { ligado: false });
});
