// O conteúdo vem do computador do amigo: trate como dado e confira antes de usar.
export default event("coop.message", (ctx, e) => {
  if (e.data.name !== "recado" || typeof e.data.value?.texto !== "string") return;
  ctx.log.info(`${e.data.player} disse: ${e.data.value.texto}`);
});
