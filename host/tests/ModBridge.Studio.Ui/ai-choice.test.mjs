// Contas da escolha de IA e do painel Execução (wwwroot/js/ai-choice.js). Rodar: node --test host/tests/ModBridge.Studio.Ui/
import test from 'node:test';
import assert from 'node:assert/strict';
import { chooseModel, commonAgentModel, migrateAgentModels, sidePanelOpens } from '../../src/ModBridge.Studio/wwwroot/js/ai-choice.js';

const profiles = { fromProject: true, defaultProfile: 'parceiro', profiles: [{ name: 'padrao', model: '' }, { name: 'parceiro', model: 'e4b' }, { name: 'visao', model: 'e2b' }] };

test('a ordem é painel, projeto, padrão, motor', () => {
  assert.deepEqual(chooseModel({ agent: 'a', project: 'p', standard: 's', motor: 'm' }), { model: 'a', from: 'agent' });
  assert.deepEqual(chooseModel({ agent: ' ', project: 'p', standard: 's', motor: 'm' }), { model: 'p', from: 'project' });
  assert.deepEqual(chooseModel({ standard: 's', motor: 'm' }), { model: 's', from: 'default' });
  assert.deepEqual(chooseModel({ project: null, motor: 'm' }), { model: 'm', from: 'motor' });
  assert.deepEqual(chooseModel(), { model: '', from: 'none' });
});

test('migração: o modelo escolhido em cada painel continua o mesmo', () => {
  const legacy = { mod: { profile: 'padrao', model: 'online:x' }, coding: { profile: 'visao', model: '' }, blender: { profile: 'parceiro', model: '' } };
  // "parceiro" é o perfil padrão: segue a IA do projeto.
  assert.deepEqual(migrateAgentModels(legacy, profiles), { models: { mod: 'online:x', coding: 'e2b', blender: '' }, pending: false });
});

test('migração: sem projeto aberto, um perfil espera; um modelo não', () => {
  assert.equal(migrateAgentModels({ coding: { profile: 'visao' } }, null).pending, true);
  assert.equal(migrateAgentModels({ coding: { profile: 'visao' } }, { fromProject: false, profiles: [] }).pending, true);
  assert.deepEqual(migrateAgentModels({ coding: { profile: 'visao', model: 'z' } }, null), { models: { mod: '', coding: 'z', blender: '' }, pending: false });
});

test('migração: nada salvo, ou um perfil que não existe mais, fica com a do projeto', () => {
  const empty = { models: { mod: '', coding: '', blender: '' }, pending: false };
  assert.deepEqual(migrateAgentModels({ mod: null }, null), empty);
  assert.deepEqual(migrateAgentModels({ mod: { profile: 'sumiu' } }, profiles), empty);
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
