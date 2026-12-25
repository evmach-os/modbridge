// Peças comuns dos painéis em que a IA do motor-llm trabalha (Programar e Blender): a caixa do pedido com o perfil e o
// modelo, e o registro dos passos em tempo real.

import * as rpc from './rpc.js';
import { state, on } from './state.js';
import { h, clear, errorMessage, storageGet, storageSet } from './util.js';
import * as ai from './ai.js';

const MAX_STEPS = 400;
const MARKS = { tool: '›', op: '·', compile: '»', error: '!', done: '✓', status: 'i', user: 'você', text: 'IA' };

/**
 * Caixa do pedido: texto, perfil, modelo, Enviar e Parar. options: {key (localStorage), placeholder, extras, onSend, onStop}.
 * onSend({prompt, profile, model}) roda até o fim; devolve false para o texto voltar à caixa (ex.: não foi enviado).
 */
export function composer({ key, placeholder, extras = [], onSend, onStop }) {
  let busy = false;
  let blocked = null;
  let sending = false;
  let profiles = [];
  let shown = '';
  const saved = storageGet(`mb.${key}`, {}) || {};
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
  const profileSel = h('select', {
    class: 'input',
    title: 'Perfil de IA do projeto',
    attrs: { 'aria-label': 'Perfil de IA' },
    onchange: () => {
      remember();
      renderModels();
    },
  });
  const modelSel = h('select', { class: 'input', title: 'Modelo desta conversa', attrs: { 'aria-label': 'Modelo' }, onchange: remember });
  const badgeHost = h('span', { class: 'ag-online' });
  const sendBtn = h('button', { type: 'button', class: 'btn primary', text: 'Enviar', title: 'Enviar (Ctrl+Enter)', onclick: () => send() });
  const stopBtn = h('button', { type: 'button', class: 'btn', text: 'Parar', hidden: true, onclick: () => onStop() });
  const motor = h('div', { class: 'ag-motor', hidden: true },
    h('span', { text: 'O motor-llm está fechado ou a IA está desligada.' }),
    h('button', { type: 'button', class: 'link-btn', text: 'IA e modelos…', onclick: () => ai.openAiDialog() }));
  const el = h('div', { class: 'ag-composer' },
    text,
    h('div', { class: 'ag-row' }, profileSel, modelSel, badgeHost, extras, h('span', { class: 'ag-spacer' }), stopBtn, sendBtn),
    motor);

  function remember() {
    saved.profile = profileSel.value;
    saved.model = modelSel.value;
    storageSet(`mb.${key}`, { profile: saved.profile, model: saved.model });
    modelSel.title = `Modelo desta conversa: ${effectiveModel() || 'o padrão do motor-llm'}`;
    renderBadge();
  }

  function profileModel() {
    const profile = profiles.find((p) => p.name === profileSel.value);
    return (profile && profile.model) || '';
  }

  /** O modelo que vai responder: o escolhido, o do perfil ou o padrão. */
  function effectiveModel() {
    return modelSel.value || profileModel() || ai.defaultModelSetting() || (state.ai && state.ai.defaultModel) || '';
  }

  function renderBadge() {
    clear(badgeHost);
    badgeHost.appendChild(ai.onlineBadge(effectiveModel())
      || h('span', { class: 'badge', text: 'local', title: 'O modelo roda no seu computador: nada sai dele.' }));
  }

  function renderModels() {
    const names = new Set();
    const groups = { local: [], online: [], missing: [] };
    const add = (group, name, label) => {
      if (names.has(name)) return;
      names.add(name);
      groups[group].push([name, label]);
    };
    for (const m of (state.ai && state.ai.models) || []) {
      add(ai.isOnlineModel(m) ? 'online' : m.state === 'Ausente' ? 'missing' : 'local', m.name, ai.modelChoiceLabel(m));
    }
    // Os online só entram na lista do motor depois do aceite: os recomendados aparecem aqui, e Enviar abre o aceite.
    for (const provider of (state.aiOnline && state.aiOnline.providers) || []) {
      if (provider.hasKey) (provider.recommended || []).forEach((name) => add('online', name, `${name} (online)`));
    }

    // O nome do modelo vem primeiro: a caixa é estreita e cortaria o fim.
    const own = profileModel();
    const standard = own || ai.defaultModelSetting() || (state.ai && state.ai.defaultModel) || '';
    const first = standard ? `${standard} (${own ? 'do perfil' : 'padrão'})` : 'Padrão do motor-llm';
    // O status chega a cada segundo enquanto um modelo carrega: refazer a lista sem mudança fecharia a caixa aberta.
    const next = JSON.stringify([first, groups]);
    if (next !== shown) {
      shown = next;
      clear(modelSel);
      modelSel.appendChild(h('option', { value: '', text: first }));
      const group = (label, items, disabled) => {
        if (items.length) modelSel.appendChild(h('optgroup', { attrs: { label } }, items.map(([value, text]) => h('option', { value, text, disabled }))));
      };
      group('Neste computador', groups.local.length ? groups.local : [['', 'Nenhum modelo local: abra o motor-llm']], !groups.local.length);
      group('Online (os dados saem do computador)', groups.online, false);
      group('Ainda não baixados (baixe no motor-llm)', groups.missing, true);
    }

    modelSel.value = [...groups.local, ...groups.online].some(([name]) => name === saved.model) ? saved.model : '';
    modelSel.title = `Modelo desta conversa: ${effectiveModel() || 'o padrão do motor-llm'}`;
    renderBadge();
  }

  async function loadProfiles() {
    let chosen = '';
    try {
      const result = await rpc.request('ai/profiles');
      profiles = result.profiles || [];
      chosen = result.defaultProfile || '';
    } catch {
      profiles = [];
    }

    if (!profiles.length) profiles = [{ name: 'padrao', model: '' }];
    clear(profileSel);
    for (const p of profiles) profileSel.appendChild(h('option', { value: p.name, text: `Perfil ${p.name}` }));
    profileSel.value = [saved.profile, chosen, profiles[0].name].find((name) => profiles.some((p) => p.name === name));
    renderModels();
  }

  async function send() {
    const prompt = text.value.trim();
    if (!prompt || busy || sending || blocked || sendBtn.disabled) return;
    sending = true;
    update();
    try {
      // Modelo online sem o aceite: abre o aceite existente; sem aceitar, nada é enviado.
      if (!(await ai.ensureOnlineConsent(effectiveModel()))) return;
      text.value = '';
      if ((await onSend({ prompt, profile: profileSel.value, model: modelSel.value })) === false && !text.value) text.value = prompt;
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
    renderModels();
    update();
  });
  on('aiOnline', renderModels);
  on('settings', renderModels);
  on('project', loadProfiles);
  loadProfiles();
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
    /** O perfil e o modelo escolhidos, para um pedido sem texto; nulo se o modelo é online e o aceite foi recusado. */
    async choice() {
      return (await ai.ensureOnlineConsent(effectiveModel())) ? { profile: profileSel.value, model: modelSel.value } : null;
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
