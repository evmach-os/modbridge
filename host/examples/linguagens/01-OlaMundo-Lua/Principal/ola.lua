-- O mesmo que geral/01-OlaMundo, em Lua. Mude a saudação e salve: a versão nova entra no ar sozinha.
local saudacao = "Olá, mundo! O ModBridge está no controle."

return component({
  onStart = function(ctx)
    -- ctx.state sobrevive a recargas e reinícios; variáveis do arquivo, não.
    ctx.log.info(saudacao, "início nº", ctx.state.increment("inicios"))

    if not ctx.session.hasCapability("player.chat") then
      ctx.log.info("a sessão não tem player.chat: a saudação fica só no log.")
      return
    end

    -- pcall: o jogador pode ainda não ter entrado no mundo.
    local ok, erro = pcall(ctx.session.player.chat, saudacao)
    if not ok then ctx.log.warn("não deu para falar no chat:", erro) end
  end,

  onTick = function(ctx)
    if ctx.time.every("relatorio", 5000) then ctx.log.info("ainda aqui:", ctx.time.tickCount, "tiques") end
  end,

  onEvent = function(ctx, e)
    if e.type == "player.chat" then ctx.log.info("chat de " .. e.sourceId .. ": " .. tostring(e.data.message)) end
  end,

  onStop = function(ctx) ctx.log.info("tchau!") end,
})
