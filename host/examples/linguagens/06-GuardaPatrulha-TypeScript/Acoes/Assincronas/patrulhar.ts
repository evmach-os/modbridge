import { guarda } from "../../Compartilhado/guarda";

// Roda até alguém cancelar; "replace" troca a ronda antiga por uma nova.
export default action("patrulhar", async (ctx, args) => {
  let indice: number = ctx.state.get("proximoPonto", 0);
  while (guarda.id && guarda.ronda.length > 0) {
    const alvo = guarda.ronda[indice % guarda.ronda.length];
    await ctx.session.npcs.moveTo(guarda.id, alvo);

    // Espera chegar, por até 15 s.
    for (let i = 0; i < 60; i++) {
      if (!guarda.id || distance(await ctx.session.npcs.get(guarda.id), alvo) <= 1.5) break;
      await ctx.sleep(250);
    }

    indice++;
    ctx.state.set("proximoPonto", indice % guarda.ronda.length);
    await ctx.sleep(args.pausaMs ?? 800);
  }
}, { concurrency: "replace", description: "O guarda percorre a ronda ao redor da casa dele." });
