-- Cada morte no mundo chega aqui: e.sourceId = quem morreu, e.targetId = quem matou, e.data.cause = a causa.
return event("entity.died", function(ctx, e)
  local causa = e.data.cause or "desconhecida"
  local placar = ctx.state.get("placar", { total = 0, causas = {} })
  placar.total = placar.total + 1
  placar.causas[causa] = (placar.causas[causa] or 0) + 1
  ctx.state.set("placar", placar)
  ctx.log.info(string.format("%s caiu (%s). Total: %d; por %s: %d.", e.sourceId, causa, placar.total, causa, placar.causas[causa]))
end)
