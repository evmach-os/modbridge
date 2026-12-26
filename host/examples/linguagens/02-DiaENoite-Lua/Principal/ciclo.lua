-- A cada 10 s avança um quarto do dia; a cada 3 avanços, troca o clima.
local INTERVALO = 10000

return component({
  onStart = function(ctx)
    if ctx.session.hasCapability("world.query", "world.time") then
      ctx.log.info("ciclo de dia e noite ligado.")
    else
      ctx.log.warn("a sessão não tem world.query + world.time: o ciclo fica parado.")
    end
  end,

  onTick = function(ctx)
    -- every é verdadeiro na primeira chamada: o primeiro tique só marca o começo.
    if not ctx.time.every("ciclo", INTERVALO) or ctx.time.tickCount == 1 then return end
    if not ctx.session.hasCapability("world.query", "world.time") then return end

    local mundo = ctx.session.world.get()
    ctx.actions.run("avancar-hora", { hora = mundo.timeOfDayMs, duracaoDoDia = mundo.dayLengthMs })
    if ctx.state.increment("avancos") % 3 == 0 then ctx.actions.run("trocar-clima") end
  end,
})
