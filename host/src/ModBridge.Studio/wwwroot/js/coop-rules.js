// As regras da sala em palavras simples: o que oferecer em cada jogo e o que mostrar a quem recebeu um convite.
// Só contas, sem tela: os testes ficam em host/tests/ModBridge.Studio.Ui/coop-rules.test.mjs.

import { gameName } from './game-filter.js';

/** Quantas pessoas, contando o host. */
export const SIZES = [
  { value: 2, text: 'Até 2 pessoas' },
  { value: 4, text: 'Até 4 pessoas' },
  { value: 8, text: 'Até 8 pessoas' },
];

/** O aviso do tamanho escolhido, ou vazio. */
export const sizeHint = (size) => (size > 4 ? 'Com mais de 4, quem abre a sala precisa de internet com bom envio (6 Mbit/s) ou rede a cabo.' : '');

/** O jogo divide combate e itens? Os que só dividem o progresso, não. */
export const dividesCombat = (support) => !support || support.combat !== false;

/** Quanto a mais, em porcentagem, para a tela: 1,15 é 15. Vazio = a conta da sala. */
export const extraLife = (health) => (Number.isFinite(health) ? Math.round((health - 1) * 100) : '');

/** O contrário: o que a pessoa escreveu, dentro do que a sala aceita. Nada escrito = a conta da sala. */
export const lifeOf = (percent) => (String(percent).trim() === '' || !Number.isFinite(Number(percent)) ? null : (100 + Math.min(400, Math.max(-50, Math.round(Number(percent))))) / 100);

// `needs`: o que o jogo precisa declarar para a escolha ter efeito.
const CHOICES = [
  {
    key: 'mechanics',
    fight: true,
    label: 'Mecânica dos inimigos',
    hint: 'ModBridge: cada tipo de inimigo age e cresce de um jeito. Simples: atacam o mais perto, e todos crescem igual',
    fuller: { needs: 'native', hint: 'ModBridge: cada tipo de inimigo age e cresce de um jeito. Nativa: as regras do próprio jogo para mais gente' },
    needs: ['foeHealth', 'target'],
    options: [
      { value: 'ModBridge', text: 'ModBridge' },
      { value: 'Simple', text: 'Simples', lacks: 'native' },
      { value: 'Native', text: 'Nativa do jogo', needs: 'native' },
    ],
  },
  {
    key: 'level',
    fight: true,
    label: 'Dificuldade do co-op',
    hint: 'Multiplica a mecânica escolhida. Difícil: inimigos com mais vida',
    // Só onde o jogo obedece às regras da luta.
    fuller: { needs: 'target', hint: 'Multiplica a mecânica escolhida. Difícil: mais vida e, na do ModBridge, inimigos que insistem mais e dividem a atenção' },
    needs: ['foeHealth', 'target'],
    options: [
      { value: 'Normal', text: 'Normal' },
      { value: 'Hard', text: 'Difícil' },
    ],
  },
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
  if (!dividesCombat(support)) return [];
  const has = (needs) => !needs || [needs].flat().some((n) => support && support[n]);
  return CHOICES.filter((c) => has(c.needs)).map((c) => ({ key: c.key, fight: Boolean(c.fight), label: c.label, hint: (c.fuller && has(c.fuller.needs) ? c.fuller.hint : c.hint) || '', options: c.options.filter((o) => has(o.needs) && !(o.lacks && has(o.lacks))) }));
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
  const helps = canHelpHost(support) && options.advance === 'HelpHost';
  if (support && support.progress && !helps) lines.push('Portas, atalhos e chefes: valem no mundo de cada um, que escolhe se quer');
  if (helps) lines.push('História: só a do host avança, e cada um ainda recebe os itens');
  else if (support && support.progress) {
    if (options.shareKarma) lines.push('Karma: o que um faz vale para todos');
    if (options.shareReputation) lines.push('Reputação: o que um faz vale para todos');
  }
  if (!dividesCombat(support)) return lines;
  lines.push(options.friendlyFire ? 'Fogo amigo: ligado' : 'Fogo amigo: desligado');
  if (options.playerDamage !== 1) lines.push(`Dano dos convidados: ${times(options.playerDamage)}`);
  if (options.enemyDamage !== 1) lines.push(`Dano dos inimigos nos convidados: ${times(options.enemyDamage)}`);
  if (support && support.foeHealth) {
    const extra = extraLife(options.foeLife);
    if (extra) lines.push(`Vida dos inimigos com mais gente: ${Math.abs(extra)}% a ${extra > 0 ? 'mais' : 'menos'}`);
  }
  if (support && support.difficulty) lines.push('Dificuldade: a de quem abriu a sala, para todos');
  return lines;
}

const times = (n) => `${String(n).replace('.', ',')}x`;

const RESULTS = {
  Sent: 'contado aos amigos',
  Applied: 'vale no seu mundo também',
  Already: 'você já tinha',
  Waiting: 'esperando o jogo',
  Off: 'não entrou, por escolha sua',
  Refused: 'o jogo não aceitou',
  Missing: 'falta no save carregado',
  HostOnly: 'só no mundo do host',
  Different: 'você escolheu outro caminho',
  Quarantined: 'o jogo não guardou',
};

/** Dá para só ajudar o host? Não onde o mundo de todos precisa ser igual ao dele. */
export const canHelpHost = (support) => Boolean(support && support.progress && !support.hostBase);

/** Os assuntos que a pessoa pode desligar à parte; mundo e chefes já têm a própria linha. */
const TOPICS = { main: 'Missões principais', side: 'Missões secundárias', allies: 'Aliados', items: 'Itens de missão' };

/** O que oferecer além das duas linhas de sempre: só o que este jogo divide. */
export const topicsFor = (topics, support) => (canHelpHost(support) ? Object.keys(TOPICS).filter((t) => (topics || []).includes(t)).map((t) => ({ id: t, label: `Dividir ${TOPICS[t].toLowerCase()}` })) : []);

const MEMBERS = { out: 'fora do grupo', following: 'junto', waiting: 'esperando', hidden: 'em um esconderijo', carried: 'nas mãos do inimigo', down: 'no chão', dead: 'não sobreviveu' };

/** Os números que a sala soma e quem está com o grupo, uma linha para cada. */
export function describeShared(progress) {
  const signed = (n) => (n > 0 ? `+${n}` : String(n));
  return [...(progress.values || []).map((v) => ({ title: v.name, text: `${v.here}${v.changed ? `, ${signed(v.changed)} nesta campanha` : ''}` })),
    ...(progress.groups || []).filter((g) => g.members.length).map((g) => ({ title: g.name || 'Com o grupo', text: g.members.map((m) => (MEMBERS[m.state] ? `${m.name} (${MEMBERS[m.state]})` : m.name)).join(', ') }))];
}

/** As cenas que esperam alguém chegar. */
export const describeTogether = (scenes) => (scenes || []).filter((s) => s.missing.length).map((s) => `${s.by} chegou a uma cena. Falta ${s.missing.join(', ')}.`);

/** Uma linha do progresso dividido: o nome, quem fez e o que houve no save daqui. */
export function describeProgress(item) {
  const step = item.max > 1 ? `, etapa ${item.state} de ${item.max}` : '';
  return { title: `${item.name}${step}`, who: item.mine ? 'Você' : item.by || 'Um amigo', result: RESULTS[item.result] || '', wrong: item.result === 'Refused' || item.result === 'Quarantined' };
}

const STAGES = { Closed: 'jogo fechado', Menu: 'no menu', Loading: 'carregando', World: 'no mundo' };

// Pelo código (rede local ou VPN) não precisa dizer: foi a pessoa que montou o caminho.
const PATHS = { Direct: 'ligação direta', Relay: 'pelo servidor de passagem' };

/** Onde está o jogo de alguém e, no mundo, como ele está. */
export function describePlayer(p) {
  const playing = p.stage === 'World' && p.playing;
  return [p.host ? 'host' : '', STAGES[p.stage] || '', p.stage === 'World' && !p.playing && !p.problem ? 'ainda fora do mundo do host' : '',
    p.self ? '' : p.path === 'Direct' && p.ipv6 ? 'ligação direta (IPv6)' : PATHS[p.path] || '', p.look ? `como ${p.look}` : '', p.companion ? `com ${p.companion}` : '',
    !playing ? '' : p.downed ? 'caído' : `${Math.round(p.health * 100)}% de vida`, playing && !p.near ? 'longe do host' : ''].filter(Boolean).join(', ');
}

/** O resumo de `coop/peek`: título, linhas e avisos. */
export function describeRoom(peek) {
  const facts = [peek.players >= peek.maxPlayers
    ? `Sala cheia: ${peek.players} de ${peek.maxPlayers} pessoas`
    : `${peek.players} de ${peek.maxPlayers} pessoas na sala`];
  if (peek.game) facts.unshift(`${gameName(peek.game)} ${peek.gameVersion}`.trim());
  if (peek.modBridge) facts.push(`ModBridge ${peek.modBridge}`);
  const rules = describeRules(peek.options, peek.support);
  if (peek.byLink) rules.push('As regras e as versões do jogo aparecem quando o host aceitar você');
  return {
    title: `Sala de ${peek.hostName || 'um amigo'}`,
    facts,
    rules,
    warnings: [...peek.differences],
  };
}
