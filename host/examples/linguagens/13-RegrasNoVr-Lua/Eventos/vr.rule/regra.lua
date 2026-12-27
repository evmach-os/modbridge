-- O jogador fez um dos gestos criados em Principal/regras.lua.
return event("vr.rule", function(ctx, e)
  local regra, s = e.data.rule, ctx.session
  ctx.log.info(string.format("regra: %s (%s)", regra, e.data.hand))
  if not s.hasCapability("companion.spawn", "companion.control") then return end
  for _, amigo in ipairs(s.companions.list()) do
    if regra == "chamar" then s.companions.follow(amigo.id, e.sourceId) else s.companions.stop(amigo.id) end
    ctx.log.info(amigo.name .. ": " .. (regra == "chamar" and "vindo" or "parado"))
  end
end)
