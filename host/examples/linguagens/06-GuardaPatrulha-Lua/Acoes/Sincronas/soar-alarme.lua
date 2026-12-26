local guarda = require("Compartilhado.guarda")

return action("soar-alarme", function(ctx, args)
  local ligado = args.ligado ~= false
  if not guarda.id or guarda.alarme == ligado then return end
  guarda.alarme = ligado

  if ligado then
    ctx.log.warn("ALARME! O guarda viu o jogador.")
    ctx.actions.cancel("patrulhar")
  else
    ctx.log.info("alarme desligado: o guarda volta à ronda.")
  end

  -- O que espera o jogo vai no fire.
  ctx.fire(function(ctx)
    if ctx.session.hasCapability("npc.say") then
      ctx.session.npcs.say(guarda.id, ligado and "Alto lá! Quem vem aí?" or "Deve ter sido o vento...")
    end
    if not ligado then
      ctx.actions.run("patrulhar")
    elseif guarda.jogador and ctx.session.hasCapability("npc.look_at") then
      ctx.session.npcs.lookAtEntity(guarda.id, guarda.jogador)
    end
  end)
end, { description = "Liga o alarme do guarda (ou desliga, com ligado = false)." })
