local M = { id = nil, modo = "coletar" }
local fim = {} -- ação do companheiro → sucesso, preenchido pelo evento companion.action_finished

function M.terminou(acao, sucesso) fim[acao] = sucesso end

-- Faz o pedido e espera o companheiro terminar. Devolve se deu certo.
function M.fazer(ctx, acao, pedido)
  fim[acao] = nil
  pedido()
  for _ = 1, 200 do -- até 20 s
    if fim[acao] ~= nil then return fim[acao] end
    ctx.sleep(100)
  end
  return false
end

return M
