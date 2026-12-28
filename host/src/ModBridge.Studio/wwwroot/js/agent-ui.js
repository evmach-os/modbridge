// Peças comuns dos painéis em que a IA trabalha (Criar mod, Programar e Blender): a caixa do pedido, que mostra a IA em uso, e o
// registro dos passos em tempo real. A IA se escolhe na tela IA e nas Opções do projeto, nunca aqui.

import { state, on } from './state.js';
import { h, clear, errorMessage } from './util.js';
import { go } from './pages.js';
import * as ai from './ai.js';
import * as projectAi from './project-ai.js';

const MAX_STEPS = 400;
const MARKS = { tool: '›', op: '·', compile: '»', error: '!', done: '✓', status: 'i', user: 'você', text: 'IA' };

/**
 * Caixa do pedido: texto, a IA em uso, Enviar e Parar. options: {key ('mod' | 'coding' | 'blender'), placeholder, extras, onSend, onStop}.
 * onSend({prompt, model}) roda até o fim; devolve false para o texto voltar à caixa (ex.: não foi enviado).
 */
export function composer({ key, placeholder, extras = [], onSend, onStop }) {
  let busy = false;
  let blocked = null;
  let sending = false;
  const text = h('textarea', {
    class: 'input ag-prompt',
    placeholder,
    attrs: { 'aria-label': 'Pedido para a IA' },
    onkeydown: (event) => {
      if (event.key === 'Enter' && (event.ctrlKey || event.metaKey)) {
        event.preventDefault();
        send();
      }
    },
  });
  const using = h('span', { class: 'ag-using' });
  const sendBtn = h('button', { type: 'button', class: 'btn primary', text: 'Enviar', title: 'Enviar (Ctrl+Enter)', onclick: () => send() });
  const stopBtn = h('button', { type: 'button', class: 'btn', text: 'Parar', hidden: true, onclick: () => onStop() });
  const motor = h('div', { class: 'ag-motor', hidden: true },
    h('span', { text: 'O motor-llm está fechado ou a IA está desligada.' }),
    h('button', { type: 'button', class: 'link-btn', text: 'Ligar a IA', onclick: () => go('ia') }));
  const el = h('div', { class: 'ag-composer' },
    text,
    h('div', { class: 'ag-row' }, using, extras, h('span', { class: 'ag-spacer' }), stopBtn, sendBtn),
    motor);

  /** O modelo a enviar: vazio só quando ninguém escolheu (responde o padrão do motor-llm). */
  function chosenModel() {
    const { model, from } = projectAi.modelInUse(key);
    return from === 'motor' ? '' : model;
  }

  function renderUsing() {
    const { model } = projectAi.modelInUse(key);
    clear(using);
    using.append(
      h('span', { class: 'ag-model ellipsis', text: `IA: ${projectAi.modelInUseText(key)}` }),
      model ? ai.onlineBadge(model) || h('span', { class: 'badge', text: 'local', title: 'O modelo roda no seu computador: nada sai dele.' }) : '',
      h('button', { type: 'button', class: 'link-btn', text: 'Trocar…', title: 'Abre a tela IA', onclick: () => go('ia') }));
  }

  async function send() {
    const prompt = text.value.trim();
    if (!prompt || busy || sending || blocked || sendBtn.disabled) return;
    sending = true;
    update();
    try {
      // Modelo online sem o aceite: abre o aceite existente; sem aceitar, nada é enviado.
      await projectAi.ready();
      const model = chosenModel();
      if (!(await ai.ensureOnlineConsent(model))) return;
      text.value = '';
      if ((await onSend({ prompt, model })) === false && !text.value) text.value = prompt;
    } finally {
      sending = false;
      update();
    }
  }

  function update() {
    const available = !!(state.ai && state.ai.enabled && state.ai.available);
    motor.hidden = available;
    stopBtn.hidden = !busy;
    sendBtn.hidden = busy;
    sendBtn.disabled = sending || !!blocked || !available;
    text.disabled = !!blocked;
    text.placeholder = blocked || placeholder;
  }

  on('ai', () => {
    renderUsing();
    update();
  });
  for (const event of ['aiOnline', 'settings', 'projectAi']) on(event, renderUsing);
  renderUsing();
  update();
  return {
    el,
    /** busy: trabalhando; blocked: motivo para não enviar (texto), ou nulo. */
    set(next) {
      busy = !!next.busy;
      blocked = next.blocked || null;
      if (next.placeholder) placeholder = next.placeholder;
      update();
    },
    /** O modelo em uso, para um pedido sem texto; nulo se o modelo é online e o aceite foi recusado. */
    async choice() {
      await projectAi.ready();
      const model = chosenModel();
      return (await ai.ensureOnlineConsent(model)) ? { model } : null;
    },
    focus() {
      text.focus();
    },
  };
}

/** Registro dos passos. add({kind, text, detail, ok, elapsedMs}). */
export function stepLog(emptyText) {
  const list = h('div', { class: 'ag-log', attrs: { role: 'log', 'aria-live': 'polite', 'aria-label': 'Passos da IA' } });
  const reset = () => {
    clear(list);
    list.appendChild(h('p', { class: 'muted ag-empty', text: emptyText }));
  };
  reset();
  return {
    el: list,
    clear: reset,
    add(step) {
      const empty = list.querySelector('.ag-empty');
      if (empty) empty.remove();
      const stick = step.kind === 'user' || list.scrollTop + list.clientHeight >= list.scrollHeight - 30;
      const bad = step.ok === false;
      const head = h('div', { class: 'ag-step-head' },
        h('span', { class: 'ag-mark', text: bad ? '!' : MARKS[step.kind] || '·' }),
        h('span', { class: 'ag-words', text: step.text }),
        step.elapsedMs >= 100 ? h('span', { class: 'muted ag-ms', text: `${(step.elapsedMs / 1000).toFixed(1)} s` }) : null);
      list.appendChild(h('div', { class: `ag-step ag-${step.kind}${bad ? ' ag-bad' : ''}` },
        step.detail ? h('details', { open: bad }, h('summary', null, head), h('pre', { class: 'ag-detail', text: step.detail })) : head));
      while (list.childElementCount > MAX_STEPS) list.firstElementChild.remove();
      if (stick) list.scrollTop = list.scrollHeight;
    },
  };
}

/** Mostra no registro o erro de um pedido. */
export function reportError(log, error) {
  log.add({ kind: 'error', text: errorMessage(error), ok: false });
}
