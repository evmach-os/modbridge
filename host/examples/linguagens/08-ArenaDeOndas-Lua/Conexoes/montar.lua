local partida = require("Compartilhado.partida")

return component({
  onConnected = function(ctx)
    if not ctx.session.hasCapability("player.query", "world.spawn", "world.despawn", "events.entity") then
      ctx.log.warn("a arena precisa de player.query, world.spawn, world.despawn e events.entity: partida desligada.")
      return
    end

    local eu = ctx.session.player.getLocal()
    partida.jogador, partida.centro, partida.inimigo = eu.id, eu.position, "zombie"
    -- O tipo de inimigo muda de jogo para jogo: copia o de um NPC hostil que já exista.
    if ctx.session.hasCapability("npc.query") then
      for _, npc in ipairs(ctx.session.npcs.list()) do
        if npc.isHostile and npc.type ~= "" then partida.inimigo = npc.type end
      end
    end
    ctx.log.info("arena montada; inimigos do tipo " .. partida.inimigo)
    ctx.actions.run("iniciar-partida")
  end,

  onDisconnected = function(ctx)
    partida.limpar(ctx)
    partida.zerar("esperando")
  end,
})
