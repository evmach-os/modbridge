local lia = require("Compartilhado.lia")

return component({
  onStart = function(ctx)
    if not ctx.session.hasCapability("companion.spawn") then
      ctx.log.warn("a sessão não tem companion.spawn: sem a Lia.")
      return
    end
    for _, c in ipairs(ctx.session.companions.list()) do
      if c.name == "Lia" then lia.id = c.id end
    end
    lia.id = lia.id or ctx.session.companions.spawn({ name = "Lia" }).id
    ctx.log.info("Lia chegou. Fale com ela pelo chat.")
  end,

  onStop = function(ctx)
    if ctx.stopReason == "shutdown" and lia.id then ctx.session.companions.despawn(lia.id) end
  end,
})
