-- No chat: "lembra que a mina fica ao norte" guarda; "o que sobre a mina?" procura.
local function responder(ctx, texto)
  ctx.log.info("Nina: " .. texto)
  if ctx.session.hasCapability("player.chat") then ctx.session.player.chat("Nina: " .. texto) end
end

return event("player.chat", function(ctx, e)
  local quem, nina = e.sourceId, ctx.memory("Nina")
  local texto = e.data.message or ""
  local guardar, procurar = texto:match("^lembra que (.+)$"), texto:match("^o que sobre (.-)%??$")

  if guardar then
    nina.remember({ text = guardar, kind = "recado", about = { quem }, importance = 0.8 })
    nina.adjust(quem, 0.1, "contou uma novidade")
    responder(ctx, "anotado!")
  elseif procurar then
    local achadas = nina.recall({ query = procurar, max = 1 })
    responder(ctx, achadas[1] and ("lembro que " .. achadas[1].text) or "não lembro de nada sobre isso.")
  end
end)
