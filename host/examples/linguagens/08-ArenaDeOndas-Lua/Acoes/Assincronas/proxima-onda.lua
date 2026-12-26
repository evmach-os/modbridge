local partida = require("Compartilhado.partida")
local RAIO = 8

return action("proxima-onda", function(ctx)
  if not partida.emAndamento() then
    ctx.log.warn('não há partida em andamento (rode a ação "iniciar-partida").')
    return
  end

  partida.fase, partida.onda, partida.criando = "lutando", partida.onda + 1, true
  local total, c = partida.onda + 1, partida.centro
  local deitado = ctx.session.capabilityParam("world.query", "up_axis") == "z"
  ctx.log.info(string.format("--- onda %d de %d: %d inimigos! ---", partida.onda, partida.ONDAS, total))
  for i = 1, total do
    local angulo = 2 * math.pi * i / total
    local a, b = math.cos(angulo) * RAIO, math.sin(angulo) * RAIO
    local onde = deitado and { x = c.x + a, y = c.y + b, z = c.z } or { x = c.x + a, y = c.y, z = c.z + b }
    local ok, inimigo = pcall(ctx.session.world.spawnEntity, partida.inimigo, onde, "Inimigo " .. i)
    if ok then
      partida.vivos[inimigo.id] = true
    else
      ctx.log.warn("não deu para criar um inimigo:", inimigo)
    end
    ctx.sleep(400)
  end
  partida.criando = false
end, { concurrency = "skip", description = "Cria a próxima onda de inimigos ao redor da arena." })
