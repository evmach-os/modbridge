-- Rode a ação "recado" com { texto = "..." }. Só chega a quem já está na sala e tem este mesmo projeto rodando.
return action("recado", function(ctx, args)
  if not ctx.coop.isConnected then
    ctx.log.info("você não está numa sala de co-op (abra uma no painel Co-op do Studio).")
    return
  end

  ctx.coop.send("recado", { texto = args.texto or "oi!" })
  ctx.log.info("recado enviado para", #ctx.coop.players - 1, "amigo(s).")
end, { description = "Manda um recado para os amigos da sala." })
