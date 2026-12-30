import test from 'node:test';
import assert from 'node:assert/strict';
import { ALL, GENERIC, filterItems, galleryGames, gameName, gameOptions, initialChoice, learnGames } from '../../src/ModBridge.Studio/wwwroot/js/game-filter.js';

learnGames([['minecraft', 'Minecraft'], ['skyrim', 'Skyrim'], ['cyberpunk', 'Cyberpunk 2077'], ['vrchat', 'VRChat']].map(([id, name]) => ({ id, name, gallery: true })));

const items = [
  { id: 'ola', group: 'geral', games: [] },
  { id: 'vr', group: 'geral', games: ['cyberpunk'] },
  { id: 'noite', group: 'geral', games: ['minecraft', 'skyrim'] },
  { id: 'rua', group: 'cyberpunk', games: ['cyberpunk'] },
  { id: 'guarda', group: 'minecraft', games: ['minecraft'] },
  { id: 'parceiro', native: true, games: ['minecraft', 'skyrim'] },
];
const ids = (choice) => filterItems(items, choice).map((x) => x.id);

test('um jogo traz só o que funciona nele, com os feitos para ele antes', () => {
  assert.deepEqual(ids('cyberpunk'), ['rua', 'ola', 'vr']);
  assert.deepEqual(ids('minecraft'), ['guarda', 'ola', 'noite', 'parceiro']);
  assert.deepEqual(ids('vrchat'), ['ola']);
});

test('Qualquer jogo traz os que não são de um jogo; Todos traz tudo', () => {
  assert.deepEqual(ids(GENERIC), ['ola', 'vr', 'noite']);
  assert.equal(ids(ALL).length, items.length);
});

test('o jogo de um conector entra com o nome dele; o que tem exemplos aparece sempre', () => {
  assert.equal(gameName('novo'), 'novo');
  learnGames([{ id: 'novo', name: 'Jogo Novo', gallery: false }, { id: 'darksouls3', name: 'Dark Souls III', gallery: true }]);
  assert.equal(gameName('novo'), 'Jogo Novo');
  assert.deepEqual(galleryGames(), ['cyberpunk', 'darksouls3', 'minecraft', 'skyrim', 'vrchat']);
  assert.ok(gameOptions([{ games: ['novo'] }]).some((o) => o.label === 'Jogo Novo'));
});

test('Todos e Qualquer jogo vêm antes dos jogos', () => {
  assert.deepEqual(gameOptions([{ games: ['bg3'] }]).map((o) => o.label),
    ['Todos', 'Qualquer jogo', "Baldur's Gate 3", 'Cyberpunk 2077', 'Dark Souls III', 'Minecraft', 'Skyrim', 'VRChat']);
});

test('abre no jogo conectado; sem ele, na última escolha', () => {
  const options = gameOptions([]);
  assert.equal(initialChoice(options, 'skyrim', 'vrchat'), 'skyrim');
  assert.equal(initialChoice(options, null, 'vrchat'), 'vrchat');
  assert.equal(initialChoice(options, 'mock', 'apagado'), ALL);
});
