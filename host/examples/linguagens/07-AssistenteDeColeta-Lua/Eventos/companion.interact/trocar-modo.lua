local assistente = require("Compartilhado.assistente")

return event("companion.interact", function(ctx, e)
  if not assistente.id or e.targetId ~= assistente.id then return end
  assistente.modo = assistente.modo == "seguir" and "coletar" or "seguir"
  ctx.log.info("modo: " .. assistente.modo)
  if assistente.modo == "seguir" then ctx.actions.cancel("coletar") end
  ctx.session.companions.say(assistente.id, assistente.modo == "seguir" and "Certo, vou com você." or "Deixa comigo, vou catar tudo!")
end)
