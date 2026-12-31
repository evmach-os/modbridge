// As regras da sala em palavras (wwwroot/js/coop-rules.js). Rodar: node --test host/tests/ModBridge.Studio.Ui/
import test from 'node:test';
import assert from 'node:assert/strict';
import { SIZES, choicesFor, chosen, describePlayer, describeProgress, describeRoom, describeRules, extraLife, lifeOf, sizeHint } from '../../src/ModBridge.Studio/wwwroot/js/coop-rules.js';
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

test('a vida extra e a dificuldade só aparecem onde o jogo as cumpre', () => {
  const tough = { ...rules, enemyHealth: 1.15 };
  assert.equal(describeRules(tough, none).length, 2);
  const lines = describeRules(tough, { ...none, foeHealth: true, difficulty: true }).slice(2);
  assert.deepEqual(lines, ['Vida dos inimigos com mais gente: 15% a mais', 'Dificuldade: a de quem abriu a sala, para todos']);
  assert.equal(describeRules({ ...tough, enemyHealth: 1 }, { ...none, foeHealth: true }).length, 2);
  assert.match(describeRules({ ...tough, enemyHealth: 0.8 }, { ...none, foeHealth: true })[2], /20% a menos/);
});

test('a porcentagem da tela vai e volta sem perder nada', () => {
  assert.equal(extraLife(undefined), 15);
  for (const p of [-50, 0, 15, 30, 400]) assert.equal(extraLife(lifeOf(p)), p);
  assert.deepEqual([lifeOf('x'), lifeOf(9999), lifeOf(-90)], [1, 5, 0.5]);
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
