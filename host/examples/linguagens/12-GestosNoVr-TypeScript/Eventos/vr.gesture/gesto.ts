// Sem VR o evento não chega, e nada acontece.
export default event("vr.gesture", async (ctx, e) => {
  const { gesture: gesto, hand: mao } = e.data;
  const s = ctx.session;
  ctx.log.info(`gesto: ${gesto} (${mao}) ${e.targetId ?? ""}`);
  // Um toque curto: "entendi".
  if (s.hasCapability("vr.haptics")) await s.vr.haptics(mao, 0.4, 60);

  if (gesto !== "beckon" && gesto !== "stop") return;
  if (!s.hasCapability("companion.spawn", "companion.control")) return;
  for (const amigo of await s.companions.list()) {
    if (gesto === "beckon") await s.companions.follow(amigo.id, e.sourceId);
    else await s.companions.stop(amigo.id);
    ctx.log.info(`${amigo.name}: ${gesto === "beckon" ? "vindo" : "parado"}`);
  }
});
