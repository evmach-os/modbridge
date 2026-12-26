local assistente = require("Compartilhado.assistente")

return event("companion.action_finished", function(ctx, e)
  if e.sourceId == assistente.id then assistente.terminou(e.data.action, e.data.success == true) end
end)
