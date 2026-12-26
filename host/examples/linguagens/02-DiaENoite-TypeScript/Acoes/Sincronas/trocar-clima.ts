const climas = ["clear", "rain", "thunder"];

export default action("trocar-clima", (ctx) => {
  if (!ctx.session.hasCapability("world.weather")) {
    ctx.log.warn("a sessão não tem world.weather: o clima fica como está.");
    return;
  }

  const clima = climas[ctx.state.increment("passo") % climas.length];
  ctx.log.info("clima: " + clima);
  ctx.fire((ctx) => ctx.session.world.setWeather({ weather: clima, duration: 5 * 60 * 1000 }));
}, { description: "Alterna o clima: limpo, chuva, tempestade." });
