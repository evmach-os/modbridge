local NOME = "Amigo"
local amigo

return component({
  onStart = function(ctx)
    if not ctx.session.hasCapability("companion.spawn") then
      ctx.log.warn("a sessão não tem companion.spawn: não há companheiro para chamar.")
      return
    end

    -- Depois de uma recarga ele já está no mundo: procura antes de criar outro.
    for _, c in ipairs(ctx.session.companions.list()) do
      if c.id == ctx.state.get("amigo") or c.name == NOME then amigo = c.id end
    end
    amigo = amigo or ctx.session.companions.spawn({ name = NOME }).id
    ctx.state.set("amigo", amigo)
    ctx.log.info(NOME .. " está aqui (" .. amigo .. ").")

    if ctx.session.hasCapability("companion.control") then
      ctx.commands.run(ctx.commands.followPlayer({ npcOrCompanionId = amigo, minDistance = 2, maxDistance = 8 }), "seguir")
    end
  end,

  onStop = function(ctx)
    -- Numa recarga ele fica; só vai embora quando o projeto termina.
    if ctx.stopReason == "shutdown" and amigo then
      ctx.session.companions.despawn(amigo)
      ctx.state.remove("amigo")
    end
  end,
})
