local ALERTA = 12 -- metros

return event("sound.played", function(ctx, e)
  local som, categoria = e.data.sound, e.data.category or "sem categoria"
  local eu = ctx.session.hasCapability("player.query") and ctx.session.player.getLocal() or nil
  local longe = distance(eu, e.data.position) -- infinito se faltar uma das posições

  ctx.log.info(string.format("som %s (%s) a %.1f m; total: %d", som, categoria, longe, ctx.state.increment("total")))
  if categoria == "hostile" and longe <= ALERTA and ctx.session.hasCapability("player.look") then
    ctx.session.player.lookAt(e.data.position)
    ctx.log.info("perigo por perto: o jogador virou para o som.")
  end
end)
