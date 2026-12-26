local partida = require("Compartilhado.partida")

return event("entity.died", function(ctx, e)
  if not partida.emAndamento() then return end
  if e.sourceId == partida.jogador then
    ctx.log.warn("o jogador caiu na arena!")
    ctx.actions.run("encerrar-partida", { vitoria = false })
  elseif partida.vivos[e.sourceId] then
    partida.vivos[e.sourceId] = nil
    partida.pontos = partida.pontos + (e.targetId == partida.jogador and 10 or 5)
    ctx.log.info(string.format("inimigo abatido! %d ponto(s); restam %d.", partida.pontos, partida.restam()))
  end
end)
