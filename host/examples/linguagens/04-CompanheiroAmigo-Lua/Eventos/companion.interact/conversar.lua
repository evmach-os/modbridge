local falas = { "Oi! Que bom te ver.", "Você de novo? Adoro companhia!", "Pode contar comigo para o que precisar." }

return event("companion.interact", function(ctx, e)
  local vez = ctx.state.increment("conversas")
  ctx.log.info(string.format("conversa nº %d com %s", vez, e.sourceId))
  if e.targetId == "" or not ctx.session.hasCapability("companion.control") then return end

  if e.sourceId ~= "" then ctx.session.companions.lookAtEntity(e.targetId, e.sourceId) end
  ctx.session.companions.say(e.targetId, falas[(vez - 1) % #falas + 1])
end)
