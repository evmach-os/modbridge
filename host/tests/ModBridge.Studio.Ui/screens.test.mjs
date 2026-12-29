// Todas as telas, nos dois modos e temas e em três larguras: nada sai do lugar, desalinha ou dá erro. Precisa de um Edge ou
// Chrome e do Studio já compilado uma vez (o Monaco vem no build); sem eles, é pulado.

import { test } from 'node:test';
import assert from 'node:assert/strict';
import { browserPath, builtRoot, runScreens } from './screens.mjs';

const skip = browserPath() ? (builtRoot() ? false : 'compile o ModBridge.Studio antes') : 'nenhum Edge ou Chrome aqui';
const SIZES = [[820, 560], [1280, 820], [1920, 1080]];

test('telas', { skip, concurrency: 3 }, async (t) => {
  const cases = SIZES.flatMap(([width, height]) => ['studio', 'jogar'].flatMap((mode) => ['dark', 'light'].map((theme) => ({ width, height, mode, theme }))));
  await Promise.all(cases.map((options) => t.test(`${options.mode} ${options.width}x${options.height} ${options.theme}`, async () => {
    const { screens, errors } = await runScreens(options);
    assert.deepEqual(errors, []);
    assert.deepEqual(Object.entries(screens).filter(([, s]) => s.issues.length).map(([name, s]) => `${name}: ${s.issues.join('; ')}`), []);
  })));
});

// Um convite na linha de comando (link do navegador, ou a volta de uma troca de versão) é a primeira coisa que a pessoa vê. A pergunta
// da primeira abertura recarrega a página ao ser respondida, e o convite se perderia atrás dela.
test('convite antes da pergunta de primeira abertura', { skip, concurrency: 2 }, async (t) => {
  const invite = `modbridge://convite/${'a'.repeat(26)}/${'A'.repeat(22)}/v0.9.0`;
  const peek = { hostName: 'Bia', players: 1, maxPlayers: 4, game: 'Resident Evil 4 (remake)', gameVersion: '', modBridge: '0.9.0', options: null, support: {}, differences: [], gameId: 're4', roomVersion: '', byLink: true, link: '' };
  const updated = { current: '0.9.0', unavailable: null, checkedAtMs: null, newer: null, changes: [], tell: false, phase: 'idle', target: null, done: 0, total: 0, blocked: null, error: null, previous: '0.8.0', outcome: { from: '0.8.0', to: '0.9.0', text: '' }, offerMods: false, options: { check: true, auto: false, betas: false } };
  const read = `({ asks: document.querySelector('#modal-root .modal')?.textContent.includes('O que você quer abrir') || false, room: document.querySelector('.page')?.textContent.includes('Sala de Bia') || false, bar: document.querySelector('#update-bar').textContent })`;
  const pause = 'void 0';
  const look = async (name, init, more = {}, steps = []) => {
    const list = [[name, ...steps, pause, pause, pause, pause]];
    const { screens, errors } = await runScreens({ mode: 'studio', photos: process.env.MODBRIDGE_FOTOS || null, change: { 'app/init': init, 'coop/opened': { invite }, 'coop/peek': peek, amigos: { page: 'amigos' }, ...more }, list, read });
    assert.deepEqual(errors, []);
    assert.deepEqual(screens[name].issues, []);
    return screens[name].read;
  };

  await t.test('sem convite, a pergunta aparece', async () => assert.equal((await look('primeira-sem-convite', { askMode: true })).asks, true));
  await t.test('primeira abertura com convite', async () => {
    const { asks, room } = await look('primeira-com-convite', { askMode: true, startPage: 'amigos' });
    assert.deepEqual({ asks, room }, { asks: false, room: true });
  });
  await t.test('atualização com convite', async () => {
    const { asks, room, bar } = await look('atualizou-com-convite', { askMode: true, startPage: 'amigos' }, { 'updates/state': updated });
    assert.deepEqual({ asks, room }, { asks: false, room: true });
    assert.match(bar, /Agora você está no ModBridge 0\.9\.0/);
  });
  await t.test('o link chega com a pergunta aberta', async () => {
    const { asks, room } = await look('link-com-a-pergunta-aberta', { askMode: true }, {}, [pause, "testNotify('app/openPage', 'amigos')"]);
    assert.deepEqual({ asks, room }, { asks: false, room: true });
  });
});
