import { partida } from "../../Compartilhado/partida";

// Saiu do mundo sem morrer (longe demais, por exemplo): não conta ponto, mas a onda precisa andar.
export default event("entity.removed", (ctx, e) => { partida.vivos.delete(e.sourceId); });
