local assistente = require("Compartilhado.assistente")
local NOME = "Assistente"

return component({
  onStart = function(ctx)
    assistente.modo = ctx.state.get("modo", "coletar")
    if not ctx.session.hasCapability("companion.spawn", "companion.control") then
      ctx.log.warn("a sessão não tem companion.spawn + companion.control: sem assistente.")
      return
    end

    local achado
    for _, c in ipairs(ctx.session.companions.list()) do
      if c.name == NOME then achado = c end
    end
    assistente.id = (achado or ctx.session.companions.spawn({ name = NOME })).id
    ctx.log.info(NOME .. " pronto; modo: " .. assistente.modo .. ". Interaja com ele para trocar.")
  end,

  onTick = function(ctx)
    if not assistente.id then return end
    if assistente.modo == "seguir" then
      if not ctx.commands.isRunning("seguir") then
        ctx.commands.run(ctx.commands.followPlayer({ npcOrCompanionId = assistente.id, minDistance = 2, maxDistance = 8 }), "seguir")
      end
      return
    end

    ctx.commands.cancel("seguir")
    if ctx.time.every("coleta", 3000) then ctx.actions.run("coletar") end
  end,

  onStop = function(ctx)
    if ctx.stopReason == "shutdown" and assistente.id then ctx.session.companions.despawn(assistente.id) end
  end,
})
