// Testar uma IA: um pedido curto e a resposta (ai/test). Usado em "IA e modelos" (a padrão) e nos perfis do código.

import * as rpc from './rpc.js';
import { state, on, emit } from './state.js';
import { h, clear, errorMessage } from './util.js';
import { openConsentDialog } from './ai.js';

const RESULT = { ok: 'respondeu', fallback: 'a reserva respondeu', unavailable: 'motor fechado', timeout: 'demorou demais', rateLimited: 'limite de chamadas', error: 'erro' };

/** profile(): o perfil a testar. close(): fecha o diálogo (para "Ver a chamada"). Devolve {el, dispose()}. */
export function testBox({ profile, close, label = 'Testar' }) {
  let running = false;
  const prompt = h('input', {
    type: 'text',
    class: 'input grow',
    value: 'Diga em uma frase o que um jogador deveria fazer agora.',
    attrs: { 'aria-label': 'Pedido do teste' },
    onkeydown: (event) => {
      if (event.key !== 'Enter') return;
      event.preventDefault();
      event.stopPropagation();
      run();
    },
  });
  const button = h('button', { type: 'button', class: 'btn', text: label, onclick: () => run() });
  const screen = h('input', { type: 'checkbox' });
  const context = h('input', { type: 'checkbox' });
  const game = h('div', { class: 'row gap wrap' },
    h('label', { class: 'check inline' }, screen, h('span', { text: 'Com print do jogo' })),
    h('label', { class: 'check inline' }, context, h('span', { text: 'Com a situação do jogo' })));
  const result = h('div', { attrs: { 'aria-live': 'polite' } });

  const update = () => {
    button.disabled = running || !(state.ai && state.ai.enabled && state.ai.available);
    button.title = button.disabled && !running ? 'Abra o motor-llm para testar.' : '';
    button.textContent = running ? 'Testando…' : label;
    game.hidden = !state.session;
  };

  async function run() {
    if (button.disabled || !prompt.value.trim()) return;
    running = true;
    update();
    clear(result);
    try {
      show(await rpc.request('ai/test', {
        profile: profile(),
        prompt: prompt.value,
        withScreen: !!state.session && screen.checked,
        withContext: !!state.session && context.checked,
      }));
    } catch (error) {
      result.append(h('div', { class: 'error-text small', text: errorMessage(error) }));
    } finally {
      running = false;
      update();
    }
  }

  function show(r) {
    const ok = r.outcome === 'ok' || r.outcome === 'fallback';
    result.append(h('div', { class: `ai-card ${ok ? 'ai-ready' : 'ai-closed'}` },
      h('div', { class: 'row gap' },
        h('span', { class: `badge ${ok ? 'ok' : 'warn'}`, text: RESULT[r.outcome] || r.outcome }),
        h('span', { class: 'muted small grow', text: `${r.model || ''} · ${(r.elapsedMs / 1000).toFixed(1).replace('.', ',')} s` }),
        r.traceId ? h('button', { type: 'button', class: 'link-btn', text: 'Ver a chamada', onclick: () => { emit('aiShowCall', r.traceId); close(); } }) : null),
      r.text ? h('pre', { class: 'ai-pre', text: r.text }) : null,
      r.error ? h('div', { class: 'error-text small', text: r.error }) : null,
      r.outcome === 'fallback' && r.note ? h('div', { class: 'field-hint', text: r.note }) : null,
      r.consentRequired ? h('div', { class: 'row' }, h('button', {
        type: 'button', class: 'btn small primary', text: 'Ler e permitir os modelos online…', onclick: async () => { if (await openConsentDialog()) run(); },
      })) : null));
  }

  const off = [on('ai', update), on('session', update)];
  update();
  return { el: h('div', { class: 'ai-test' }, h('div', { class: 'row' }, prompt, button), game, result), dispose: () => off.forEach((stop) => stop()) };
}
