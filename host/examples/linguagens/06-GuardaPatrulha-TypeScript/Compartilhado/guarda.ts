// O que os arquivos do projeto dividem. Vale só para a versão carregada; o que precisa durar vai em ctx.state.
type Ponto = { x: number; y: number; z: number };

export const guarda = {
  id: null as string | null,
  jogador: null as string | null,
  casa: null as Ponto | null,
  ronda: [] as Ponto[],
  alarme: false,
};
