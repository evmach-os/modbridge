local assistente = require("Compartilhado.assistente")

-- "skip": se ele ainda está ocupado, o pedido novo é ignorado.
return action("coletar", function(ctx, args)
  local id, companheiros = assistente.id, ctx.session.companions
  if not id then
    ctx.log.warn("o assistente ainda não chegou.")
    return
  end

  -- pcall: sem item por perto o jogo recusa o pedido, e isso não é erro do projeto.
  local ok, pegou = pcall(assistente.fazer, ctx, "pick_up", function()
    companheiros.pickUp({ companionId = id, radius = args.raio or 16 })
  end)
  if not ok then
    if ctx.time.every("nada", 30000) then ctx.log.info("nada para coletar por perto.") end
    return
  end
  if not pegou then
    ctx.log.warn("o assistente não conseguiu pegar o item.")
    return
  end

  ctx.log.info("item coletado; levando ao jogador...")
  if assistente.fazer(ctx, "give", function() companheiros.give(id) end) then
    ctx.log.info(string.format("entregue! (%d no total)", ctx.state.increment("entregues")))
    companheiros.say(id, "Aqui está!")
  end
end, { concurrency = "skip", description = "O assistente pega o item mais próximo e entrega ao jogador." })
