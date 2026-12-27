import test from 'node:test';
import assert from 'node:assert/strict';
import { ALL, GENERIC, filterItems, gameOptions, initialChoice, searchOptions } from '../../src/ModBridge.Studio/wwwroot/js/game-filter.js';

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

test('Genérico traz os que não são de um jogo; Todos traz tudo', () => {
  assert.deepEqual(ids(GENERIC), ['ola', 'vr', 'noite']);
  assert.equal(ids(ALL).length, items.length);
});

test('Todos e Genérico vêm antes dos jogos', () => {
  assert.deepEqual(gameOptions([{ games: ['bg3'] }]).map((o) => o.label),
    ['Todos', 'Genérico', "Baldur's Gate 3", 'Cyberpunk 2077', 'Minecraft', 'Skyrim', 'VRChat']);
});

test('digitar acha sem acento, sem maiúscula e no meio do nome', () => {
  const options = gameOptions([]);
  assert.deepEqual(searchOptions(options, 'GENERI').map((o) => o.value), [GENERIC]);
  assert.deepEqual(searchOptions(options, '2077').map((o) => o.value), ['cyberpunk']);
  assert.equal(searchOptions(options, 'c')[0].value, 'cyberpunk');
  assert.deepEqual(searchOptions(options, 'xyz'), []);
});

test('abre no jogo conectado; sem ele, na última escolha', () => {
  const options = gameOptions([]);
  assert.equal(initialChoice(options, 'skyrim', 'vrchat'), 'skyrim');
  assert.equal(initialChoice(options, null, 'vrchat'), 'vrchat');
  assert.equal(initialChoice(options, 'mock', 'apagado'), ALL);
});
