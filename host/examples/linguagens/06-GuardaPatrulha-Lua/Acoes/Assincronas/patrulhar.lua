local guarda = require("Compartilhado.guarda")

-- Roda até alguém cancelar; "replace" troca a ronda antiga por uma nova.
return action("patrulhar", function(ctx, args)
  local indice = ctx.state.get("proximoPonto", 0)
  while guarda.id and #guarda.ronda > 0 do
    local alvo = guarda.ronda[indice % #guarda.ronda + 1]
    ctx.session.npcs.moveTo(guarda.id, alvo)

    -- Espera chegar, por até 15 s.
    for _ = 1, 60 do
      if not guarda.id or distance(ctx.session.npcs.get(guarda.id), alvo) <= 1.5 then break end
      ctx.sleep(250)
    end

    indice = indice + 1
    ctx.state.set("proximoPonto", indice % #guarda.ronda)
    ctx.sleep(args.pausaMs or 800)
  end
end, { concurrency = "replace", description = "O guarda percorre a ronda ao redor da casa dele." })
