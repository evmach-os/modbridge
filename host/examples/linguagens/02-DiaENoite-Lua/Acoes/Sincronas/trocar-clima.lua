local climas = { "clear", "rain", "thunder" }

return action("trocar-clima", function(ctx)
  if not ctx.session.hasCapability("world.weather") then
    ctx.log.warn("a sessão não tem world.weather: o clima fica como está.")
    return
  end

  local clima = climas[ctx.state.increment("passo") % #climas + 1]
  ctx.log.info("clima: " .. clima)
  ctx.fire(function(ctx) ctx.session.world.setWeather({ weather = clima, duration = 5 * 60 * 1000 }) end)
end, { description = "Alterna o clima: limpo, chuva, tempestade." })
