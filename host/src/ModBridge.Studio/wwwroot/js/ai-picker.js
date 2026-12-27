// O seletor de IA, igual em todo lugar: a escolha vazia, os modelos deste computador, os online, os que falta baixar e "Outro…".
// Um modelo online sem o aceite abre o aceite; recusou, a escolha volta.

import { state, on } from './state.js';
import { h, clear } from './util.js';
import { ensureOnlineConsent, isOnlineModel, isOnlineName, modelChoiceLabel, ONLINE_NOTICE, onlineBadge, providerLabel, providerOf, sameModel } from './ai.js';

const OTHER = '__outro__';

/**
 * first(): texto da escolha vazia. suggestions: nomes que o projeto sugere. onTouch(): mexeu (a cada tecla). onChange(valor): escolheu.
 * Devolve {el, value(), set(valor), dispose()}.
 */
export function modelPicker({ value = '', first, suggestions = [], label = 'IA', onTouch = () => {}, onChange = () => {} }) {
  let current = String(value || '').trim();
  let typing = false;
  let shown = '';
  const select = h('select', { class: 'input grow', attrs: { 'aria-label': label }, onchange: () => choose(select.value) });
  const typed = h('input', {
    type: 'text',
    class: 'input grow',
    spellcheck: false,
    hidden: true,
    placeholder: 'ex.: gemma-4-E4B-it ou anthropic:claude-haiku-5-5',
    attrs: { 'aria-label': 'Nome do modelo', maxlength: 200 },
    oninput: onTouch,
    onchange: () => commit(typed.value.trim()),
  });
  const badge = h('div', { class: 'ai-pick-badge' });
  const hint = h('span', { class: 'field-hint', hidden: true });

  function choose(next) {
    typing = next === OTHER;
    typed.hidden = !typing;
    onTouch();
    if (typing) {
      typed.value = current;
      typed.focus();
    } else {
      commit(next);
    }
  }

  async function commit(next) {
    if (next === current) return;
    if (!(await ensureOnlineConsent(next))) {
      typing = false;
      typed.hidden = true;
      fill(true);
      return;
    }

    current = next;
    fill(true);
    onChange(current);
  }

  function groups() {
    const list = { local: [], online: [], missing: [], suggested: [] };
    const names = [];
    const add = (group, name, text) => {
      if (names.some((n) => sameModel(n, name))) return;
      names.push(name);
      list[group].push([name, text]);
    };
    const available = !!(state.ai && state.ai.available);
    for (const m of (available && state.ai.models) || []) {
      add(isOnlineModel(m) ? 'online' : m.state === 'Ausente' ? 'missing' : 'local', m.name, modelChoiceLabel(m));
    }

    // Os online só entram na lista do motor depois do aceite: os recomendados aparecem antes, e escolher um abre o aceite.
    for (const provider of (state.aiOnline && state.aiOnline.providers) || []) {
      if (provider.hasKey) (provider.recommended || []).forEach((name) => add('online', name, `${name} (${providerLabel(provider.id)})`));
    }

    for (const name of suggestions) if (name) add('suggested', name, available ? `${name} (o motor não tem este modelo)` : name);
    if (current && !typing) add('suggested', current, available ? `${current} (o motor não tem este modelo)` : `${current} (motor fechado)`);
    return list;
  }

  function fill(force) {
    const list = groups();
    // O status chega a cada segundo enquanto um modelo carrega: refazer a lista sem mudança fecharia a caixa aberta.
    const next = JSON.stringify([first(), list, current, typing]);
    if (!force && next === shown) return;
    shown = next;
    clear(select);
    select.append(h('option', { value: '', text: first() }));
    const group = (title, items, disabled) => {
      if (items.length) select.append(h('optgroup', { attrs: { label: title } }, items.map(([name, text]) => h('option', { value: name, text, disabled }))));
    };
    group('Neste computador', list.local);
    group(`Online (${ONLINE_NOTICE})`, list.online);
    group('Outros', list.suggested);
    group('Falta baixar no motor-llm', list.missing.filter(([name]) => !sameModel(name, current)), true);
    // O escolhido continua à vista mesmo sem estar baixado.
    group('Escolhido, falta baixar', list.missing.filter(([name]) => sameModel(name, current)));
    select.append(h('option', { value: OTHER, text: 'Outro (digitar o nome)…' }));
    const match = [...select.options].find((o) => o.value !== OTHER && sameModel(o.value, current));
    select.value = typing ? OTHER : match ? match.value : '';

    clear(badge);
    const online = isOnlineName(current) ? onlineBadge(current) : null;
    if (online) badge.append(online);
    badge.hidden = !online;
    const closed = !(state.ai && state.ai.available);
    hint.textContent = closed ? 'O motor-llm está fechado: a lista se completa quando ele abrir.'
      : isOnlineName(current) && state.aiOnline && state.aiOnline.supported && !state.aiOnline.accepted
        ? `Falta permitir os modelos online: ${providerLabel(providerOf(current))} não responde sem isso.` : '';
    hint.hidden = !hint.textContent;
  }

  fill(true);
  const off = ['ai', 'aiOnline', 'settings'].map((event) => on(event, () => fill(false)));
  return {
    el: h('div', { class: 'option-ai-model' }, h('div', { class: 'row' }, select, typed), badge, hint),
    value: () => (typing ? typed.value.trim() : current),
    set(next) {
      current = String(next || '').trim();
      typing = false;
      typed.hidden = true;
      fill(true);
    },
    dispose: () => off.forEach((stop) => stop()),
  };
}
