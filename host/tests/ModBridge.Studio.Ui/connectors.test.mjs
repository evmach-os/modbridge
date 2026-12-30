import test from 'node:test';
import assert from 'node:assert/strict';
import { connectorState, mustPrepare } from '../../src/ModBridge.Studio/wwwroot/js/connector-rules.js';

const fresh = { needed: true, installed: null, offer: '1.0.0', phase: 'idle' };
const without = { state: 'gameFound', targets: [{ id: 'game' }] };
const withMod = { state: 'installed', targets: [{ id: 'game', installedModFile: 'x' }] };

test('jogo achado e sem o mod: preparar', () => {
  assert.equal(connectorState(fresh, without), 'prepare');
  assert.equal(connectorState(fresh, { state: 'loaderMissing', targets: [] }), 'prepare');
  assert.equal(connectorState(fresh, { state: 'notDetected', targets: [] }), null);
  assert.equal(connectorState({ ...fresh, phase: 'downloading' }, without), 'preparing');
});

test('o mod que um ModBridge antigo instalou continua valendo, e a versão nova é só uma oferta', () => {
  assert.equal(mustPrepare(fresh, withMod), false);
  assert.equal(connectorState(fresh, withMod), 'update');
  assert.equal(connectorState({ ...fresh, offer: null }, withMod), null); // sem internet: nada a oferecer, nada a perder
});

test('em dia, compilado aqui ou sem conector: nada a dizer', () => {
  assert.equal(connectorState({ needed: false, installed: '1.0.0', offer: null, phase: 'idle' }, withMod), null);
  assert.equal(connectorState(null, withMod), null);
});
