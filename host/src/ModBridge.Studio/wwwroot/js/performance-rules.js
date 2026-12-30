// As regras da tela Desempenho: os limites, o que se compara e como dizer o que não foi medido.

/** Os limites do ModBridge valem também num processador de 8 núcleos lógicos (os mesmos de measure/record.rs). */
const LIMIT = { percent: 2, cores: 8, memory: 256, answer: 8 };

export const number = (n, places = 1) => (n === null || n === undefined ? null : n.toLocaleString('pt-BR', { minimumFractionDigits: places, maximumFractionDigits: places }));
/** O que não foi medido diz isso, e nunca zero. */
export const told = (n, unit, places = 1) => (n === null || n === undefined ? 'não medido' : `${number(n, places)}${unit}`);

/** O que passou do limite neste segundo: {percent, memory, answer}. */
export function overLimits(now) {
  const small = now.cores === null || now.cores === undefined ? null : now.cores * 100 / LIMIT.cores;
  return { percent: small !== null && small > LIMIT.percent, memory: (now.memoryMb ?? 0) >= LIMIT.memory, answer: (now.answerMs ?? 0) > LIMIT.answer };
}

/** As linhas em que duas medidas se comparam: [nome, unidade, casas, valor]. Em todas, menos é melhor. */
const MEASURES = [
  ['Processador do ModBridge', '%', 2, (r) => r.parts.modBridge?.cpuPercent?.mean],
  ['Memória do ModBridge', ' MB', 0, (r) => r.parts.modBridge?.memoryMb?.mean],
  ['Resposta do bridge (99% abaixo de)', ' ms', 2, (r) => r.answers.bridge?.p99],
  ['Resposta do jogo (99% abaixo de)', ' ms', 2, (r) => r.answers.game?.p99],
  ['Conector, por quadro', ' ms', 2, (r) => r.games[0]?.connectorMs?.mean],
  ['Quadro do jogo, na média', ' ms', 1, (r) => r.games[0]?.frames?.mean],
  ['1% low', ' ms', 1, (r) => r.games[0]?.frames?.low1],
  ['0,1% low', ' ms', 1, (r) => r.games[0]?.frames?.low01],
  ['Pior quadro', ' ms', 1, (r) => r.games[0]?.frames?.worst],
  ['Processador do jogo', '%', 1, (r) => r.parts.game?.cpuPercent?.mean],
  ['Placa de vídeo, no jogo', '%', 0, (r) => r.parts.game?.gpuPercent?.mean],
];

/** Duas medidas, da mais velha para a mais nova: as linhas e o que impede a comparação. */
export function compare(a, b) {
  const [before, after] = a.at <= b.at ? [a, b] : [b, a];
  const rows = MEASURES.map(([name, unit, places, of]) => ({ name, unit, places, before: of(before) ?? null, after: of(after) ?? null })).filter((r) => r.before !== null || r.after !== null);
  const differs = [];
  const same = (what, of) => { if (JSON.stringify(of(before)) !== JSON.stringify(of(after))) differs.push(what); };
  same('o computador', (r) => r.machine);
  same('o jogo', (r) => r.games.map((g) => [g.game, g.version]));
  same('o que estava ligado', (r) => r.games.map((g) => g.scenes));
  return { before, after, rows, differs };
}
