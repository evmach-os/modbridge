// Qual IA responde: contas puras, sem tela (testadas em host/tests/ModBridge.Studio.Ui, com node --test).
// A ordem é uma só: a dos painéis de criar (se a pessoa escolheu uma) → a do projeto → a padrão do ModBridge → a do motor-llm.

/** Os painéis em que a IA trabalha para a pessoa. */
export const AGENT_PANELS = { mod: 'Criar mod', coding: 'Programar', blender: 'Blender' };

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
