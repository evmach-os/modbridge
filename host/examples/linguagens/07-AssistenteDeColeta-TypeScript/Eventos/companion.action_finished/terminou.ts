import { assistente } from "../../Compartilhado/assistente";

export default event("companion.action_finished", (ctx, e) => {
  if (e.sourceId === assistente.id) assistente.terminou(e.data.action, e.data.success === true);
});
