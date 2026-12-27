-- Sem VR o evento não chega, e nada acontece.
return event("vr.gesture", function(ctx, e)
  local gesto, mao, s = e.data.gesture, e.data.hand, ctx.session
  ctx.log.info(string.format("gesto: %s (%s) %s", gesto, mao, e.targetId or ""))
  -- Um toque curto: "entendi".
  if s.hasCapability("vr.haptics") then s.vr.haptics(mao, 0.4, 60) end

  if gesto ~= "beckon" and gesto ~= "stop" then return end
  if not s.hasCapability("companion.spawn", "companion.control") then return end
  for _, amigo in ipairs(s.companions.list()) do
    if gesto == "beckon" then s.companions.follow(amigo.id, e.sourceId) else s.companions.stop(amigo.id) end
    ctx.log.info(amigo.name .. ": " .. (gesto == "beckon" and "vindo" or "parado"))
  end
end)
