import { assistente } from "../../Compartilhado/assistente";

// "skip": se ele ainda está ocupado, o pedido novo é ignorado.
export default action("coletar", async (ctx, args) => {
  const id = assistente.id;
  const companheiros = ctx.session.companions;
  if (!id) {
    ctx.log.warn("o assistente ainda não chegou.");
    return;
  }

  let pegou: boolean;
  try {
    pegou = await assistente.fazer(ctx, "pick_up", () => companheiros.pickUp({ companionId: id, radius: args.raio ?? 16 }));
  } catch {
    // Sem item por perto o jogo recusa o pedido, e isso não é erro do projeto.
    if (ctx.time.every("nada", 30000)) ctx.log.info("nada para coletar por perto.");
    return;
  }
  if (!pegou) {
    ctx.log.warn("o assistente não conseguiu pegar o item.");
    return;
  }

  ctx.log.info("item coletado; levando ao jogador...");
  if (await assistente.fazer(ctx, "give", () => companheiros.give(id))) {
    ctx.log.info(`entregue! (${ctx.state.increment("entregues")} no total)`);
    await companheiros.say(id, "Aqui está!");
  }
}, { concurrency: "skip", description: "O assistente pega o item mais próximo e entrega ao jogador." });
