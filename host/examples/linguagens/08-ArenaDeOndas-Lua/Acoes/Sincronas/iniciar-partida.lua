local partida = require("Compartilhado.partida")

return action("iniciar-partida", function(ctx)
  if not partida.centro then
    ctx.log.warn("a arena ainda não foi montada (veja Conexoes/montar.lua).")
    return
  end

  ctx.log.info(string.format("=== partida nº %d: %d ondas. Prepare-se! ===", ctx.state.increment("partidas"), partida.ONDAS))
  ctx.fire(function(ctx)
    partida.limpar(ctx)
    partida.zerar("lutando")
    ctx.actions.run("proxima-onda")
  end)
end, { description = "Zera o placar e começa uma partida nova." })
