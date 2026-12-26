local guarda = require("Compartilhado.guarda")

local function tem(lista, id)
  for _, x in ipairs(lista or {}) do if x == id then return true end end
  return false
end

return event("perception.changed", function(ctx, e)
  if not guarda.jogador or e.sourceId ~= guarda.id then return end
  if tem(e.data.gained_seen, guarda.jogador) then
    ctx.actions.run("soar-alarme", { ligado = true })
  elseif tem(e.data.lost_seen, guarda.jogador) then
    ctx.actions.run("soar-alarme", { ligado = false })
  end
end)
