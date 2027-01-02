// As regras da sala em palavras (wwwroot/js/coop-rules.js). Rodar: node --test host/tests/ModBridge.Studio.Ui/
import test from 'node:test';
import assert from 'node:assert/strict';
import { SIZES, choicesFor, chosen, canHelpHost, describePlayer, describeProgress, describeRoom, describeRules, describeShared, describeTogether, topicsFor, extraLife, lifeOf, sizeHint } from '../../src/ModBridge.Studio/wwwroot/js/coop-rules.js';
import { learnGames } from '../../src/ModBridge.Studio/wwwroot/js/game-filter.js';

learnGames([{ id: 're4', name: 'Resident Evil 4 (remake)' }]);

const none = { singleLoot: false, experience: false, guestQuestItems: true };
const all = { singleLoot: true, experience: true, guestQuestItems: false };
const rules = { loot: 'Raffle', money: 'First', xp: 'Killer', friendlyFire: false, playerDamage: 1, enemyDamage: 1 };
const keys = (support) => choicesFor(support).map((c) => `${c.key}:${c.options.map((o) => o.value).join(',')}`);

test('só aparece a regra que o jogo declara', () => {
  assert.deepEqual(keys(none), ['money:Each,Split']);
  assert.deepEqual(keys(undefined), ['money:Each,Split']);
  assert.deepEqual(keys({ ...none, experience: true }), ['money:Each,Split', 'xp:Fighters,Killer']);
  assert.deepEqual(keys(all), ['loot:Each,First,Raffle', 'money:Each,Split,First', 'xp:Fighters,Killer']);
});

test('uma regra guardada que este jogo não tem volta ao padrão na lista', () => {
  assert.equal(chosen(choicesFor(none)[0], rules), 'Each');
  assert.equal(chosen(choicesFor(all)[1], rules), 'First');
  assert.equal(chosen(choicesFor(all)[0], undefined), 'Each');
});

test('as regras em frases, sem as que não valem', () => {
  assert.deepEqual(describeRules(rules, none), ['Dinheiro: o valor inteiro para cada um', 'Fogo amigo: desligado']);
  assert.deepEqual(describeRules({ ...rules, friendlyFire: true, enemyDamage: 1.5 }, all), [
    'Itens de corpos e baús: sorteio entre quem participou', 'Dinheiro: quem pegar primeiro leva', 'Experiência: só para quem derrotou',
    'Fogo amigo: ligado', 'Dano dos inimigos nos convidados: 1,5x']);
  assert.deepEqual(describeRules(null, all), []);
});

test('jogo que só divide o progresso não fala de combate nem de itens', () => {
  const only = { ...none, combat: false, bodies: false, progress: true };
  assert.deepEqual(keys(only), []);
  assert.equal(describeRules(rules, only).length, 1);
  assert.match(describeRules(rules, { ...none, combat: true, progress: true })[1], /Portas, atalhos e chefes/);
});

test('só ajudar o host não vale onde o mundo precisa ser igual ao dele', () => {
  const only = { ...none, combat: false, progress: true };
  const help = { ...rules, advance: 'HelpHost', shareKarma: true };
  assert.deepEqual([canHelpHost(only), canHelpHost({ ...only, hostBase: true }), canHelpHost(none)], [true, false, false]);
  assert.deepEqual(describeRules(help, only), ['História: só a do host avança, e cada um ainda recebe os itens']);
  assert.match(describeRules(help, { ...only, hostBase: true })[0], /Portas, atalhos e chefes/);
  assert.equal(describeRules({ ...help, advance: 'Together' }, only)[1], 'Karma: o que um faz vale para todos');
  assert.deepEqual(topicsFor(['side', 'karma', 'boss'], only), [{ id: 'side', label: 'Dividir missões secundárias' }]);
  assert.deepEqual(topicsFor(['side'], { ...only, hostBase: true }), []);
});

test('valores, grupo e cenas em palavras', () => {
  assert.deepEqual(describeShared({ values: [{ name: 'Karma', here: 12, changed: 5 }, { name: 'Fama', here: 3, changed: 0 }], groups: [{ name: '', members: [{ name: 'Ana', state: 'in' }, { name: 'Bia', state: 'down' }] }, { name: 'Vazio', members: [] }] }),
    [{ title: 'Karma', text: '12, +5 nesta campanha' }, { title: 'Fama', text: '3' }, { title: 'Com o grupo', text: 'Ana, Bia (no chão)' }]);
  assert.deepEqual(describeShared({}), []);
  assert.deepEqual(describeTogether([{ by: 'Ana', missing: ['Bia', 'Caio'] }, { by: 'Ana', missing: [] }]), ['Ana chegou a uma cena. Falta Bia, Caio.']);
});

test('a vida extra e a dificuldade só aparecem onde o jogo as cumpre', () => {
  const tough = { ...rules, foeLife: 1.15 };
  assert.equal(describeRules(tough, none).length, 2);
  const lines = describeRules(tough, { ...none, foeHealth: true, difficulty: true }).slice(-2);
  assert.deepEqual(lines, ['Vida dos inimigos com mais gente: 15% a mais', 'Dificuldade: a de quem abriu a sala, para todos']);
  for (const foeLife of [1, null]) assert.ok(!describeRules({ ...tough, foeLife }, { ...none, foeHealth: true }).some((l) => /Vida dos/.test(l)));
  assert.match(describeRules({ ...tough, foeLife: 0.8 }, { ...none, foeHealth: true }).at(-1), /20% a menos/);
  assert.ok(describeRules({ ...rules, level: 'Hard' }, { ...none, foeHealth: true }).includes('Dificuldade do co-op: difícil'));
});

test('a mecânica nativa só onde o jogo tem uma', () => {
  const values = (support) => choicesFor({ ...none, ...support }).find((c) => c.key === 'mechanics')?.options.map((o) => o.value);
  assert.equal(values({}), undefined);
  assert.ok(choicesFor({ ...none, target: true }).some((c) => c.key === 'level'), 'difícil também onde a vida é a do jogo');
  assert.deepEqual(values({ target: true }), ['ModBridge', 'Simple']);
  assert.deepEqual(values({ foeHealth: true, native: true }), ['ModBridge', 'Native']);
});

test('a porcentagem da tela vai e volta sem perder nada', () => {
  assert.equal(extraLife(undefined), '');
  for (const p of [-50, 0, 15, 30, 400]) assert.equal(extraLife(lifeOf(p)), p);
  assert.deepEqual([lifeOf('x'), lifeOf(''), lifeOf(9999), lifeOf(-90)], [null, null, 5, 0.5]);
});

test('cada linha do progresso diz quem fez e o que houve no save', () => {
  const door = { name: 'Porta do porão', by: 'Bia', mine: false, state: 1, max: 1, result: 'Applied' };
  assert.deepEqual(describeProgress(door), { title: 'Porta do porão', who: 'Bia', result: 'vale no seu mundo também', wrong: false });
  assert.deepEqual(describeProgress({ ...door, name: 'Alavanca', max: 2, mine: true, result: 'Sent' }), { title: 'Alavanca, etapa 1 de 2', who: 'Você', result: 'contado aos amigos', wrong: false });
  assert.equal(describeProgress({ ...door, by: '', result: 'Refused' }).wrong, true);
});

test('o convite mostra jogo, pessoas, versão, regras e o que difere', () => {
  const peek = { hostName: 'Ana', players: 2, maxPlayers: 8, game: 'Skyrim Special Edition', gameVersion: '1.6', modBridge: '0.9.0', options: rules, support: none, differences: ['x'] };
  assert.deepEqual(describeRoom(peek), {
    title: 'Sala de Ana', facts: ['Skyrim Special Edition 1.6', '2 de 8 pessoas na sala', 'ModBridge 0.9.0'],
    rules: ['Dinheiro: o valor inteiro para cada um', 'Fogo amigo: desligado'], warnings: ['x'],
  });
  assert.equal(describeRoom({ ...peek, game: 're4' }).facts[0], 'Resident Evil 4 (remake) 1.6');
  const early = describeRoom({ hostName: '', players: 4, maxPlayers: 4, game: '', gameVersion: '', modBridge: '', options: null, support: none, differences: [] });
  assert.deepEqual(early, { title: 'Sala de um amigo', facts: ['Sala cheia: 4 de 4 pessoas'], rules: [], warnings: [] });
});

test('o tamanho padrão não traz aviso; o de 8, sim', () => {
  assert.deepEqual(SIZES.map((s) => s.value), [2, 4, 8]);
  assert.equal(sizeHint(4), '');
  assert.notEqual(sizeHint(8), '');
});

test('cada pessoa mostra onde está o jogo dela', () => {
  const p = { host: false, look: '', companion: '', downed: false, health: 0.5, near: false, playing: false, problem: null };
  assert.equal(describePlayer({ ...p, stage: 'Closed' }), 'jogo fechado');
  assert.equal(describePlayer({ ...p, stage: 'World' }), 'no mundo, ainda fora do mundo do host');
  assert.equal(describePlayer({ ...p, stage: 'World', playing: true }), 'no mundo, 50% de vida, longe do host');
});

test('quem veio por link diz por onde chega, e a sala do link avisa o que ainda não sabe', () => {
  const p = { host: false, look: '', companion: '', stage: 'Menu', playing: false, problem: null };
  assert.equal(describePlayer({ ...p, path: 'Relay' }), 'no menu, pelo servidor de passagem');
  assert.equal(describePlayer({ ...p, path: 'Invite' }), 'no menu');
  const room = describeRoom({ hostName: '', players: 1, maxPlayers: 4, game: 'Jogo', gameVersion: '', modBridge: '0.8.0', options: null, support: none, differences: [], byLink: true });
  assert.deepEqual(room.rules, ['As regras e as versões do jogo aparecem quando o host aceitar você']);
});
