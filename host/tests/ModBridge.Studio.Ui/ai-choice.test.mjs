// Contas da escolha de IA e do painel Execução (wwwroot/js/ai-choice.js). Rodar: node --test host/tests/ModBridge.Studio.Ui/
import test from 'node:test';
import assert from 'node:assert/strict';
import { chooseModel, commonAgentModel, sidePanelOpens } from '../../src/ModBridge.Studio/wwwroot/js/ai-choice.js';

test('a ordem é painel, projeto, padrão, motor', () => {
  assert.deepEqual(chooseModel({ agent: 'a', project: 'p', standard: 's', motor: 'm' }), { model: 'a', from: 'agent' });
  assert.deepEqual(chooseModel({ agent: ' ', project: 'p', standard: 's', motor: 'm' }), { model: 'p', from: 'project' });
  assert.deepEqual(chooseModel({ standard: 's', motor: 'm' }), { model: 's', from: 'default' });
  assert.deepEqual(chooseModel({ project: null, motor: 'm' }), { model: 'm', from: 'motor' });
  assert.deepEqual(chooseModel(), { model: '', from: 'none' });
});

test('a IA comum dos painéis', () => {
  assert.equal(commonAgentModel({ mod: 'x', coding: 'x', blender: 'x' }), 'x');
  assert.equal(commonAgentModel({}), '');
  assert.equal(commonAgentModel({ mod: 'x' }), null);
});

test('o painel Execução começa fechado e respeita a escolha', () => {
  assert.equal(sidePanelOpens(null), false);
  assert.equal(sidePanelOpens(null, { sessions: 1 }), false);
  assert.equal(sidePanelOpens(null, { sessions: 2 }), true);
  assert.equal(sidePanelOpens(null, { sessions: 2, selected: true }), false);
  assert.equal(sidePanelOpens('closed', { sessions: 2 }), false);
  assert.equal(sidePanelOpens('open'), true);
});
