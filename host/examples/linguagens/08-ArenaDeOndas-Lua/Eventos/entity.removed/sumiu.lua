local partida = require("Compartilhado.partida")

-- Saiu do mundo sem morrer (longe demais, por exemplo): não conta ponto, mas a onda precisa andar.
return event("entity.removed", function(ctx, e) partida.vivos[e.sourceId] = nil end)
