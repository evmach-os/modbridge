type Fase = "esperando" | "lutando" | "pausa" | "fim";

export const ONDAS = 3;

export const partida = {
  fase: "esperando" as Fase,
  jogador: "",
  centro: null as Vec3 | null,
  inimigo: "zombie",
  onda: 0,
  pontos: 0,
  criando: false,
  vivos: new Set<string>(),

  zerar(fase: Fase) {
    Object.assign(partida, { fase, onda: 0, pontos: 0, criando: false, vivos: new Set<string>() });
  },

  emAndamento: () => partida.fase === "lutando" || partida.fase === "pausa",

  /** Tira do mundo os inimigos que sobraram. */
  async limpar(ctx: Ctx) {
    const ids = [...partida.vivos];
    partida.vivos.clear();
    for (const id of ids) {
      try { await ctx.session.world.despawn(id); } catch { /* já tinha sumido */ }
    }
  },
};
