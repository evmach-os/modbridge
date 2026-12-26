local M = { ONDAS = 3 }

function M.zerar(fase)
  M.fase, M.onda, M.pontos, M.criando, M.vivos = fase, 0, 0, false, {}
end

function M.emAndamento() return M.fase == "lutando" or M.fase == "pausa" end

function M.restam()
  local n = 0
  for _ in pairs(M.vivos) do n = n + 1 end
  return n
end

-- Tira do mundo os inimigos que sobraram.
function M.limpar(ctx)
  local ids = M.vivos
  M.vivos = {}
  for id in pairs(ids) do pcall(ctx.session.world.despawn, id) end
end

M.zerar("esperando")
return M
