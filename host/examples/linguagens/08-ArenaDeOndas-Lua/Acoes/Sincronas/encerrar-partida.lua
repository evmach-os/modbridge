local partida = require("Compartilhado.partida")

return action("encerrar-partida", function(ctx, args)
  if not partida.emAndamento() then
    ctx.log.info("não há partida em andamento.")
    return
  end

  partida.fase = "fim"
  local pontos = partida.pontos + (args.vitoria and 50 or 0)
  local recorde = ctx.state.get("recorde", 0)
  if pontos > recorde then ctx.state.set("recorde", pontos) end
  ctx.log.info(string.format("=== fim (%s): %d ponto(s). Recorde: %d ===", args.vitoria and "vitória" or "derrota", pontos, math.max(pontos, recorde)))
  ctx.fire(partida.limpar)
end, { description = "Termina a partida: placar final e recorde." })
