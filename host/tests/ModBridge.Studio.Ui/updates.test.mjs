import test from 'node:test';
import assert from 'node:assert/strict';
import { barKind, megabytes, parseNotes } from '../../src/ModBridge.Studio/wwwroot/js/update-notes.js';

test('o texto da release vira só texto', () => {
  const notes = "## What's Changed\r\n* Co-op: baú dividido by @alguem in https://github.com/evmach-os/modbridge/pull/9\n\n- **Nitidez** em `todo` DLSS\n<img src=x onerror=alert(1)>\n[clique](javascript:x)\n**Full Changelog**: https://github.com/x";
  assert.deepEqual(parseNotes(notes), [
    { kind: 'title', text: 'O que mudou' },
    { kind: 'item', text: 'Co-op: baú dividido' },
    { kind: 'item', text: 'Nitidez em todo DLSS' },
    { kind: 'text', text: '<img src=x onerror=alert(1)>' },
    { kind: 'text', text: 'clique' },
  ]);
  assert.deepEqual(parseNotes(null), []);
});

test('um aviso por vez, o mais importante primeiro', () => {
  const s = { phase: 'idle', tell: true, newer: { version: '0.9.0' } };
  assert.equal(barKind(null), null);
  assert.equal(barKind({ ...s, tell: false }), null);
  assert.equal(barKind(s), 'new');
  assert.equal(barKind({ ...s, error: 'x' }), 'error');
  assert.equal(barKind({ ...s, error: 'x', phase: 'downloading' }), 'work');
  assert.equal(barKind({ ...s, phase: 'ready', outcome: { from: '0.8.0', to: '0.9.0', text: '' } }), 'outcome');
  assert.equal(barKind({ ...s, tell: false, phase: 'checking' }), null);
});

test('tamanho em MB', () => assert.equal(megabytes(128023131), '122 MB'));
