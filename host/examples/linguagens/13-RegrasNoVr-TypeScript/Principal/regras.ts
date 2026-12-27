// Uma vez basta: o jogo reconhece sozinho, e ao parar voltam os gestos padrão.
export default component({
  async onStart(ctx) {
    const s = ctx.session;
    if (!s.hasCapability("vr.rules")) return ctx.log.info("este jogo não aceita regras de gestos no VR.");
    const estado = await s.vr.setRules([
      // Mão nas costas e botão lateral.
      { name: "chamar", place: "back" },
      // Segurar o lateral no peito, com qualquer mão.
      { name: "esperar", place: "chest", when: "hold" },
    ]);
    ctx.log.info(`gestos prontos. Ações deste jogo: ${estado.actions.join(", ")}`);
  },
});
