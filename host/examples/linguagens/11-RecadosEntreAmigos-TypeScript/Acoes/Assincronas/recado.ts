// Rode a ação "recado" com { texto: "..." }. Só chega a quem já está na sala e tem este mesmo projeto rodando.
export default action("recado", async (ctx, args) => {
  if (!ctx.coop.isConnected) {
    ctx.log.info("você não está numa sala de co-op (abra uma no painel Co-op do Studio).");
    return;
  }

  await ctx.coop.send("recado", { texto: args.texto ?? "oi!" });
  ctx.log.info("recado enviado para", ctx.coop.players.length - 1, "amigo(s).");
}, { description: "Manda um recado para os amigos da sala." });
