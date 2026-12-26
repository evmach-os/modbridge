-- O conteúdo vem do computador do amigo: trate como dado e confira antes de usar.
return event("coop.message", function(ctx, e)
  if e.data.name ~= "recado" or type(e.data.value) ~= "table" then return end
  ctx.log.info(e.data.player .. " disse: " .. tostring(e.data.value.texto))
end)
