// No chat: "lembra que a mina fica ao norte" guarda; "o que sobre a mina?" procura.
async function responder(ctx: Ctx, texto: string) {
  ctx.log.info("Nina: " + texto);
  if (ctx.session.hasCapability("player.chat")) await ctx.session.player.chat("Nina: " + texto);
}

export default event("player.chat", async (ctx, e) => {
  const quem = e.sourceId;
  const nina = ctx.memory("Nina");
  const texto: string = e.data.message ?? "";
  const guardar = texto.match(/^lembra que (.+)$/)?.[1];
  const procurar = texto.match(/^o que sobre (.+?)\??$/)?.[1];

  if (guardar) {
    nina.remember({ text: guardar, kind: "recado", about: [quem], importance: 0.8 });
    nina.adjust(quem, 0.1, "contou uma novidade");
    await responder(ctx, "anotado!");
  } else if (procurar) {
    const [achada] = nina.recall({ query: procurar, max: 1 });
    await responder(ctx, achada ? `lembro que ${achada.text}` : "não lembro de nada sobre isso.");
  }
});
