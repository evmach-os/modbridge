local partida = require("Compartilhado.partida")

-- O jogador ataca sozinho o inimigo mais próximo, para a arena andar também no mock.
local function lutar(ctx)
  if not ctx.session.hasCapability("player.query", "player.attack") then return end
  local eu, alvo = ctx.session.player.getLocal(), nil
  for id in pairs(partida.vivos) do
    local inimigo = ctx.session.findEntity(id)
    if inimigo and inimigo.alive and (not alvo or distance(inimigo, eu) < distance(alvo, eu)) then alvo = inimigo end
  end
  if not alvo then return end

  if ctx.session.hasCapability("player.look") then ctx.session.player.lookAtEntity(alvo.id) end
  if distance(alvo, eu) <= 3.5 then
    ctx.session.player.attack(alvo.id)
  elseif ctx.session.hasCapability("player.movement") then
    ctx.session.player.setMovement({ forward = 1, duration = 500 })
  end
end

return component({
  onTick = function(ctx)
    if partida.fase == "pausa" then
      if ctx.time.now >= partida.proxima then ctx.actions.run("proxima-onda") end
      return
    end
    if partida.fase ~= "lutando" or partida.criando then return end

    if partida.restam() > 0 then
      if ctx.time.every("combate", 600) then
        local ok, erro = pcall(lutar, ctx) -- o alvo pode sumir no meio
        if not ok then ctx.log.debug("combate:", erro) end
      end
    elseif partida.onda >= partida.ONDAS then
      ctx.actions.run("encerrar-partida", { vitoria = true })
    else
      partida.fase, partida.proxima = "pausa", ctx.time.now + 5000
      ctx.log.info(string.format("onda %d vencida! Próxima em 5 s.", partida.onda))
    end
  end,
})
