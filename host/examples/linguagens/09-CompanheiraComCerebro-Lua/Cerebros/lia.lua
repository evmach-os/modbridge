local lia = require("Compartilhado.lia")

return component({
  brain = "lia",
  description = "A Lia conversa pelo chat e age com as ferramentas de companheiro.",
  everyMs = 0, -- 0 = só pensa quando algo acontece
  wakeOn = { "player.chat", "companion.interact" },
  system = "Você é Lia, companheira de aventura do jogador. Fale em português, em uma frase curta. "
    .. "Se ele pedir uma ação (seguir, parar, ir até um lugar), chame a ferramenta certa.",

  shouldThink = function() return lia.id ~= nil end,

  -- O que a IA pode fazer no jogo.
  tools = function(ctx) return ctx.companionTools(lia.id) end,

  -- O que a IA fica sabendo.
  perceive = function(ctx, p, cycle)
    local e = cycle.trigger.event
    local disse = e and e.type == "player.chat" and e.data.message
    p.conversation().prompt(disse and ('O jogador disse: "' .. disse .. '"') or "O jogador veio falar com você.")
  end,

  -- A resposta da IA. Sem decision, é um texto.
  act = function(ctx, fala)
    if fala ~= "" and ctx.session.hasCapability("companion.control") then ctx.session.companions.say(lia.id, fala) end
    ctx.log.info("Lia: " .. fala)
  end,

  -- Sem a IA (motor fechado, demora): uma frase pronta.
  fallback = function(ctx, cycle)
    return cycle.trigger.kind == "event" and "Tô aqui com você!" or nil
  end,
})
