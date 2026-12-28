// Qual IA responde: contas puras, sem tela (testadas em host/tests/ModBridge.Studio.Ui, com node --test).
// A ordem é uma só: a dos painéis de criar (se a pessoa escolheu uma) → a do projeto → a padrão do ModBridge → a do motor-llm.

/** Os painéis em que a IA trabalha para a pessoa. A chave também é a do localStorage antigo (mb.<chave>). */
export const AGENT_PANELS = { mod: 'Criar mod', coding: 'Programar', blender: 'Blender' };

const DEFAULT_PROFILE = 'padrao';
const text = (value) => (typeof value === 'string' ? value.trim() : '');

/** A IA pode responder agora: ligada, e com o motor aberto (a mesma regra que o .NET confere). status: state.ai. */
export function aiActive(status) {
  return !!(status && status.enabled && status.available);
}

/** {model, from}: from = 'agent' | 'project' | 'default' | 'motor' | 'none'. */
export function chooseModel({ agent = '', project = '', standard = '', motor = '' } = {}) {
  for (const [from, value] of [['agent', agent], ['project', project], ['default', standard], ['motor', motor]]) {
    if (text(value)) return { model: text(value), from };
  }

  return { model: '', from: 'none' };
}

/**
 * Escolhas antigas de cada painel ({profile, model}) → um modelo por painel. O perfil só trocava o modelo: vira o modelo dele.
 * profiles: resposta de ai/profiles, ou nulo sem projeto aberto. pending: falta um projeto aberto para saber o modelo de um perfil.
 */
export function migrateAgentModels(legacy, profiles) {
  const models = {};
  let pending = false;
  for (const key of Object.keys(AGENT_PANELS)) {
    const saved = (legacy && legacy[key]) || {};
    const profile = text(saved.profile);
    models[key] = text(saved.model);
    if (models[key] || !profile || profile === DEFAULT_PROFILE) continue;
    if (!profiles || !profiles.fromProject) {
      pending = true;
    } else if (profile !== text(profiles.defaultProfile)) {
      models[key] = text(((profiles.profiles || []).find((p) => p.name === profile) || {}).model);
    }
  }

  return { models, pending };
}

/** O modelo comum aos painéis, ou nulo se cada um tem o seu. */
export function commonAgentModel(models) {
  const values = Object.keys(AGENT_PANELS).map((key) => text(models && models[key]));
  return values.every((value) => value === values[0]) ? values[0] : null;
}

/** O painel Execução abre sozinho? Só quando há mais de um jogo para escolher, e nunca contra a escolha da pessoa. */
export function sidePanelOpens(saved, { sessions = 0, selected = false } = {}) {
  if (saved === 'open') return true;
  if (saved === 'closed') return false;
  return sessions > 1 && !selected;
}
