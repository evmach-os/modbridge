// Resultado dos 20 pedidos fixos (host/tests/pedidos-mods) por modelo: é o número que decide o modelo recomendado em "Criar mod".
// Preencha com o resumo que o host/tools/ModBridge.ModEval grava, depois de marcar o que funcionou no jogo. Enquanto está vazio, a
// tela diz que ainda não foi medido, em vez de recomendar no palpite.
//
// { model, tier: 'baixo' | 'medio' | 'alto' | 'online', simple, medium, hard } (quantos funcionaram, de 10, 7 e 3)

export const MEASURED = [];

const TIERS = ['baixo', 'medio', 'alto', 'online'];
/** O "pronto quando" do plano: 8 dos 10 simples sem edição manual. */
const ENOUGH = 8;

/** O modelo mais leve que resolve os pedidos simples; nulo se nenhum medido resolve. */
export function recommended() {
  return MEASURED
    .filter((m) => m.simple >= ENOUGH)
    .sort((a, b) => TIERS.indexOf(a.tier) - TIERS.indexOf(b.tier) || b.simple + b.medium + b.hard - (a.simple + a.medium + a.hard))[0] || null;
}

/** A frase da tela. */
export function recommendationText() {
  if (!MEASURED.length) return 'Ainda não medimos qual modelo cria mods melhor. Modelos maiores costumam errar menos.';
  const best = recommended();
  return best
    ? `Modelo recomendado: ${best.model}${best.tier === 'online' ? ' (online)' : ''}. Acertou ${best.simple} de 10 pedidos simples, ${best.medium} de 7 médios e ${best.hard} de 3 difíceis.`
    : 'Nenhum modelo medido acertou 8 dos 10 pedidos simples: espere precisar de ajustes.';
}
