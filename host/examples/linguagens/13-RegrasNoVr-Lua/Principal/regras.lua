-- Uma vez basta: o jogo reconhece sozinho, e ao parar voltam os gestos padrão.
return component({
  onStart = function(ctx)
    local s = ctx.session
    if not s.hasCapability("vr.rules") then return ctx.log.info("este jogo não aceita regras de gestos no VR.") end
    local estado = s.vr.setRules({
      -- Mão nas costas e botão lateral.
      { name = "chamar", place = "back" },
      -- Segurar o lateral no peito, com qualquer mão.
      { name = "esperar", place = "chest", when = "hold" },
    })
    ctx.log.info("gestos prontos. Ações deste jogo: " .. table.concat(estado.actions, ", "))
  end,
})
