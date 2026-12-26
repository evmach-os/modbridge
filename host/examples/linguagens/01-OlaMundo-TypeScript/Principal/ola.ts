// O mesmo que geral/01-OlaMundo, em TypeScript. Mude a saudação e salve: a versão nova entra no ar sozinha.
const saudacao = "Olá, mundo! O ModBridge está no controle.";

export default component({
  async onStart(ctx) {
    // ctx.state sobrevive a recargas e reinícios; variáveis do arquivo, não.
    ctx.log.info(saudacao, "início nº", ctx.state.increment("inicios"));

    if (!ctx.session.hasCapability("player.chat")) {
      ctx.log.info("a sessão não tem player.chat: a saudação fica só no log.");
      return;
    }

    try {
      await ctx.session.player.chat(saudacao);
    } catch (erro) {
      // O jogador pode ainda não ter entrado no mundo.
      ctx.log.warn("não deu para falar no chat:", String(erro));
    }
  },

  onTick(ctx) {
    if (ctx.time.every("relatorio", 5000)) ctx.log.info("ainda aqui:", ctx.time.tickCount, "tiques");
  },

  onEvent(ctx, e) {
    if (e.type === "player.chat") ctx.log.info(`chat de ${e.sourceId}: ${e.data.message}`);
  },

  onStop(ctx) { ctx.log.info("tchau!"); },
});
