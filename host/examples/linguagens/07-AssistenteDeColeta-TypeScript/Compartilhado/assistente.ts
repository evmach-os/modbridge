const fim = new Map<string, boolean>(); // ação do companheiro → sucesso, preenchido pelo evento companion.action_finished

export const assistente = {
  id: null as string | null,
  modo: "coletar" as "coletar" | "seguir",

  terminou(acao: string, sucesso: boolean) { fim.set(acao, sucesso); },

  /** Faz o pedido e espera o companheiro terminar. Devolve se deu certo. */
  async fazer(ctx: Ctx, acao: string, pedido: () => Promise<unknown>): Promise<boolean> {
    fim.delete(acao);
    await pedido();
    for (let i = 0; i < 200; i++) { // até 20 s
      if (fim.has(acao)) return fim.get(acao)!;
      await ctx.sleep(100);
    }
    return false;
  },
};
