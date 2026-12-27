// A IA em uso: a do projeto aberto (project/ai) e a dos painéis de criar (localStorage). Eventos: projectAi.

import * as rpc from './rpc.js';
import { state, on, emit } from './state.js';
import { storageGet, storageSet } from './util.js';
import { AGENT_PANELS, chooseModel, migrateAgentModels } from './ai-choice.js';
import { defaultModelSetting } from './ai.js';

const KEY = 'mb.agentModels';
let loading = Promise.resolve();
/** Escolhas antigas ainda sem o projeto que diz o modelo do perfil: valem, mas não são gravadas. */
let provisional = null;

export function initProjectAi() {
  on('project', refresh);
  refresh();
}

/** Relê a IA do projeto aberto. */
export function refresh() {
  loading = load();
  return loading;
}

async function load() {
  const directory = state.project ? state.project.directory : null;
  let next = null;
  if (directory) {
    try {
      next = await rpc.request('project/ai');
    } catch (error) {
      console.warn('project/ai', error);
    }
  }

  if ((state.project ? state.project.directory : null) !== directory) return;
  state.projectAi = next;
  await migrate();
  emit('projectAi', next);
}

/** Uma vez só: as escolhas antigas dos painéis passam para a chave nova. As chaves antigas ficam onde estão. */
async function migrate() {
  if (storageGet(KEY, null)) return;
  const legacy = Object.fromEntries(Object.keys(AGENT_PANELS).map((key) => [key, storageGet(`mb.${key}`, null)]));
  let profiles = null;
  if (state.project) {
    try {
      profiles = await rpc.request('ai/profiles');
    } catch (error) {
      console.warn('ai/profiles', error);
    }
  }

  const { models, pending } = migrateAgentModels(legacy, profiles);
  if (pending) provisional = models;
  else storageSet(KEY, models);
}

/** Um modelo por painel ('' = a do projeto). */
export function agentModels() {
  return storageGet(KEY, null) || provisional || {};
}

/** A mesma IA para os três painéis ('' = a do projeto). */
export function setAgentModel(model) {
  storageSet(KEY, Object.fromEntries(Object.keys(AGENT_PANELS).map((key) => [key, model])));
  emit('projectAi', state.projectAi);
}

/** Grava a IA do projeto ('' = a padrão do ModBridge). */
export async function saveProjectModel(model) {
  state.projectAi = await rpc.request('project/saveAi', { model });
  emit('projectAi', state.projectAi);
}

/** A IA que responde agora. panel: 'mod' | 'coding' | 'blender', ou nada para a do projeto. */
export function modelInUse(panel) {
  return chooseModel({
    agent: panel ? agentModels()[panel] : '',
    project: state.projectAi && state.projectAi.model,
    standard: defaultModelSetting(),
    motor: state.ai && state.ai.defaultModel,
  });
}

/** Espera a leitura em andamento (antes de enviar um pedido). */
export function ready() {
  return loading;
}

const FROM = { agent: 'só para criar e programar', project: 'deste projeto', default: 'padrão', motor: 'padrão do motor-llm' };

/** "gemma-4-E4B-it (deste projeto)". */
export function modelInUseText(panel) {
  const { model, from } = modelInUse(panel);
  return model ? `${model} (${FROM[from]})` : 'nenhuma escolhida';
}
