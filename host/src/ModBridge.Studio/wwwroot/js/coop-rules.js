// As regras da sala em palavras simples: o que oferecer em cada jogo e o que mostrar a quem recebeu um convite.
// Só contas, sem tela: os testes ficam em host/tests/ModBridge.Studio.Ui/coop-rules.test.mjs.

/** Quantas pessoas, contando o host. */
export const SIZES = [
  { value: 2, text: 'Até 2 pessoas' },
  { value: 4, text: 'Até 4 pessoas' },
  { value: 8, text: 'Até 8 pessoas' },
];

/** O aviso do tamanho escolhido, ou vazio. */
export const sizeHint = (size) => (size > 4 ? 'Com mais de 4, quem abre a sala precisa de internet com bom envio (6 Mbit/s) ou rede a cabo.' : '');

// `needs`: o que o jogo precisa declarar para a escolha ter efeito.
const CHOICES = [
  {
    key: 'loot',
    label: 'Itens de corpos e baús',
    needs: 'singleLoot',
    options: [
      { value: 'Each', text: 'Uma cópia para cada um' },
      { value: 'First', text: 'Quem pegar primeiro leva', needs: 'singleLoot' },
      { value: 'Raffle', text: 'Sorteio entre quem participou', needs: 'singleLoot' },
    ],
  },
  {
    key: 'money',
    label: 'Dinheiro',
    options: [
      { value: 'Each', text: 'O valor inteiro para cada um' },
      { value: 'Split', text: 'Dividido entre todos' },
      { value: 'First', text: 'Quem pegar primeiro leva', needs: 'singleLoot' },
    ],
  },
  {
    key: 'xp',
    label: 'Experiência',
    needs: 'experience',
    options: [
      { value: 'Fighters', text: 'Para todos que lutaram' },
      { value: 'Killer', text: 'Só para quem derrotou' },
    ],
  },
];

/** As listas de escolha que têm efeito neste jogo. */
export function choicesFor(support) {
  const has = (needs) => !needs || Boolean(support && support[needs]);
  return CHOICES.filter((c) => has(c.needs)).map((c) => ({ key: c.key, label: c.label, options: c.options.filter((o) => has(o.needs)) }));
}

/** O valor a marcar na lista: o guardado, ou o padrão se este jogo não o oferece. */
export function chosen(choice, options) {
  const value = options && options[choice.key];
  return choice.options.some((o) => o.value === value) ? value : choice.options[0].value;
}

/** As regras em frases curtas, só as que têm efeito. */
export function describeRules(options, support) {
  if (!options) return [];
  const lines = choicesFor(support).map((c) => `${c.label}: ${c.options.find((o) => o.value === chosen(c, options)).text.toLowerCase()}`);
  lines.push(options.friendlyFire ? 'Fogo amigo: ligado' : 'Fogo amigo: desligado');
  if (options.playerDamage !== 1) lines.push(`Dano dos convidados: ${times(options.playerDamage)}`);
  if (options.enemyDamage !== 1) lines.push(`Dano dos inimigos nos convidados: ${times(options.enemyDamage)}`);
  return lines;
}

const times = (n) => `${String(n).replace('.', ',')}x`;

/** O resumo de `coop/peek`: título, linhas e avisos. */
export function describeRoom(peek) {
  const facts = [peek.players >= peek.maxPlayers
    ? `Sala cheia: ${peek.players} de ${peek.maxPlayers} pessoas`
    : `${peek.players} de ${peek.maxPlayers} pessoas na sala`];
  if (peek.game) facts.unshift(`${peek.game} ${peek.gameVersion}`.trim());
  if (peek.modBridge) facts.push(`ModBridge ${peek.modBridge}`);
  return {
    title: `Sala de ${peek.hostName || 'um amigo'}`,
    facts,
    rules: describeRules(peek.options, peek.support),
    warnings: [...peek.differences],
  };
}
