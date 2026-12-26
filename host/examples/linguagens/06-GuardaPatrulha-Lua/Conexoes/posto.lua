local guarda = require("Compartilhado.guarda")
local RAIO = 3

return component({
  onConnected = function(ctx)
    if not ctx.session.hasCapability("npc.query", "npc.move_to") then
      ctx.log.warn("a sessão não tem npc.query + npc.move_to: sem guarda e sem ronda.")
      return
    end

    -- O NPC pacífico mais perto do jogador vira o guarda.
    local eu = ctx.session.hasCapability("player.query") and ctx.session.player.getLocal() or nil
    local escolhido
    for _, npc in ipairs(ctx.session.npcs.list()) do
      if npc.alive and not npc.isHostile and (not escolhido or distance(npc, eu) < distance(escolhido, eu)) then escolhido = npc end
    end
    if not escolhido then
      ctx.log.warn("nenhum NPC pacífico por aqui para ser o guarda.")
      return
    end

    -- Em alguns jogos o eixo vertical é o z.
    local c = escolhido.position
    local deitado = ctx.session.capabilityParam("world.query", "up_axis") == "z"
    local function ponto(a, b)
      if deitado then return { x = c.x + a, y = c.y + b, z = c.z } end
      return { x = c.x + a, y = c.y, z = c.z + b }
    end
    guarda.id, guarda.casa, guarda.jogador = escolhido.id, c, eu and eu.id
    guarda.ronda = { ponto(RAIO, 0), ponto(0, RAIO), ponto(-RAIO, 0), ponto(0, -RAIO) }
    ctx.log.info("guarda: " .. escolhido.name .. " (" .. escolhido.id .. ")")
    ctx.actions.run("patrulhar")
  end,

  onDisconnected = function(ctx, motivo)
    if not guarda.id then return end
    ctx.log.info("fim do turno do guarda (" .. motivo .. ").")
    guarda.id = nil
  end,
})
