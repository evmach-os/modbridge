return action("avancar-hora", function(ctx, args)
  if not ctx.session.hasCapability("world.time") then
    ctx.log.warn("a sessão não tem world.time: não dá para mudar a hora.")
    return
  end

  local dia = args.duracaoDoDia or 1200000
  local nova = ((args.hora or ctx.state.get("hora", 0)) + dia // 4) % dia
  ctx.state.set("hora", nova)
  ctx.log.info(string.format("hora: %d%% do dia", nova * 100 // dia))
  -- Uma ação síncrona não espera o jogo: ctx.fire deixa a chamada rodando.
  ctx.fire(function(ctx) ctx.session.world.setTime(nova) end)
end, { description = "Avança o relógio do mundo um quarto do dia." })
