// Versão nova do ModBridge: o aviso no alto da janela, as opções em Ajustes e "ir para a versão X" do convite (updates/*).
// O texto de uma release vem de fora: vira só texto, nunca HTML nem link.

import * as rpc from './rpc.js';
import { h, clear, errorMessage, plural } from './util.js';
import { setRow, toggleRow, section } from './ui.js';
import * as dialogs from './dialogs.js';
import { barKind, megabytes, parseNotes } from './update-notes.js';

let now = null;
let mods = null; // jogos com o mod de outra versão; nulo = ainda não se perguntou
let working = false; // atualizando os mods
const listeners = new Set();

const button = (text, onclick, { primary = false, disabled = false } = {}) => h('button', { type: 'button', class: `btn small${primary ? ' primary' : ''}`, text, disabled, onclick });

async function ask(method, params) {
  try {
    set(await rpc.request(method, params));
    return true;
  } catch (error) {
    dialogs.toast(errorMessage(error), 'error', 7000);
    return false;
  }
}

function set(next) {
  now = next;
  if (now.outcome && !now.outcome.text && now.offerMods && mods === null) {
    mods = [];
    rpc.request('updates/mods').then((list) => { mods = list || []; notify(); }).catch(() => {});
  }

  notify();
}

const notify = () => listeners.forEach((listener) => listener(now));

export function initUpdates(bar) {
  const render = () => {
    clear(bar);
    const kind = barKind(now);
    bar.hidden = !kind;
    if (kind) bar.append(...content[kind](now));
  };
  listeners.add(render);
  rpc.on('updates/changed', set);
  rpc.request('updates/state').then(set).catch((error) => console.warn('updates/state', error));
}

const line = (...parts) => h('span', { attrs: { role: 'status' } }, parts);
const acts = (...buttons) => h('div', { class: 'acts' }, buttons);

const content = {
  new: (s) => [
    line(h('b', { text: `ModBridge ${s.newer.version} disponível. ` }), `Você está na ${s.current}.`),
    acts(button('O que mudou', () => showChanges(s)), button('Ignorar esta versão', () => ask('updates/ignore')), button('Depois', () => ask('updates/later')),
      button('Atualizar agora', () => start(s), { primary: true })),
  ],
  work: (s) => {
    const ready = s.phase === 'ready';
    const text = s.phase === 'downloading' ? `Baixando o ModBridge ${s.target}: ${megabytes(s.done)}${s.total ? ` de ${megabytes(s.total)}` : ''}`
      : s.phase === 'testing' ? `Conferindo o ModBridge ${s.target}…`
        : s.phase === 'closing' ? 'Fechando para trocar de versão…'
          : `ModBridge ${s.target} pronto. ${s.blocked || 'O programa fecha e abre de novo.'}`;
    return [
      line(text, s.phase === 'downloading' ? h('progress', { value: s.done, max: s.total || 1, attrs: { 'aria-label': 'Download' } }) : null),
      acts(s.phase === 'closing' ? null : button(ready ? 'Depois' : 'Cancelar', () => ask('updates/cancel')),
        ready ? button('Trocar agora', () => ask('updates/apply'), { primary: true, disabled: !!s.blocked }) : null),
    ];
  },
  error: (s) => [line(h('b', { text: 'A atualização parou. ' }), s.error), acts(button('Fechar', () => { set({ ...now, error: null }); }), button('Tentar de novo', () => ask('updates/start', { version: s.target }), { primary: true }))],
  outcome: (s) => {
    if (s.outcome.text) return [line(s.outcome.text), acts(button('Fechar', () => ask('updates/seen')))];
    const stale = mods || [];
    const open = stale.filter((m) => m.open);
    return [
      line(h('b', { text: `Agora você está no ModBridge ${s.current}. ` }),
        stale.length ? `O mod de ${stale.map((m) => m.name).join(', ')} é de outra versão e precisa acompanhar.${open.length ? ` Feche ${open.map((m) => m.name).join(' e ')} antes.` : ''}` : null),
      acts(button('Fechar', () => ask('updates/seen')),
        stale.length ? button(working ? 'Atualizando…' : `Atualizar ${plural(stale.length, 'mod', 'mods')}`, fixMods, { primary: true, disabled: working || open.length === stale.length }) : null),
    ];
  },
};

async function fixMods() {
  working = true;
  notify();
  try {
    const results = await rpc.request('updates/fixMods');
    const failed = results.filter((r) => !r.success);
    failed.forEach((r) => dialogs.toast(r.message, 'warning', 8000));
    mods = await rpc.request('updates/mods');
    if (!mods.length) {
      dialogs.toast('Os mods dos jogos estão na versão deste ModBridge.', 'success');
      await ask('updates/seen');
    }
  } catch (error) {
    dialogs.toast(errorMessage(error), 'error');
  } finally {
    working = false;
    notify();
  }
}

/** Começa a baixar a mais nova; numa cópia que não se atualiza sozinha, diz por quê. */
async function start(s) {
  if (s.unavailable) await dialogs.errorDialog('Atualizar o ModBridge', s.unavailable);
  else await ask('updates/start', {});
}

async function showChanges(s) {
  const blocks = (s.changes.length ? s.changes : [s.newer]).map((release) => h('section', { class: 'sec' },
    h('h2', { text: `${release.version}, de ${new Date(release.at).toLocaleDateString('pt-BR')}` }),
    parseNotes(release.notes).map((part) => h('p', { class: `note-${part.kind}`, text: part.text }))));
  const go = await dialogs.modal({
    title: 'O que mudou', body: h('div', { class: 'update-notes' }, blocks), width: 620, cancelValue: false,
    buttons: [{ label: 'Atualizar agora', value: true, primary: true }, { label: 'Fechar', value: false }],
  });
  if (go) await start(s);
}

/**
 * Troca para uma versão publicada, mesmo mais antiga (o convite de um amigo em outra versão). Pergunta antes; o ModBridge fecha, troca e reabre com
 * o convite. Devolve true se começou, false se a pessoa desistiu ou não deu (o motivo já foi mostrado).
 */
export async function goToVersion(version, { reason = '', invite = null } = {}) {
  let found;
  try {
    found = await rpc.request('updates/find', { version });
  } catch (error) {
    await dialogs.errorDialog('Trocar de versão', errorMessage(error));
    return false;
  }

  const ok = await dialogs.modal({
    title: `Ir para o ModBridge ${found.version}?`,
    body: h('div', null,
      reason === 'coop' ? h('p', { text: 'Para jogar juntos, os dois precisam da mesma versão.' }) : null,
      h('p', { text: `São ${megabytes(found.size)}. O ModBridge fecha, troca e abre de novo${invite ? ' nesta sala' : ''}. Seus mods, ajustes e saves ficam.` }),
      found.older ? h('p', { class: 'warning-text', text: 'Ela é mais antiga que a sua: o que é novo na sua some até você atualizar de novo, e a versão atual fica guardada em Ajustes.' }) : null),
    width: 480, cancelValue: false,
    buttons: [{ label: found.older ? 'Voltar para ela' : 'Atualizar', value: true, primary: true }, { label: 'Agora não', value: false }],
  });
  return ok ? ask('updates/start', { version: found.version, invite }) : false;
}

/** A parte "Atualização" de Ajustes. Continua certa enquanto a tela estiver aberta; chame stop() ao sair. */
export function updateSettings() {
  const root = h('div');
  const options = (patch) => ask('updates/options', { ...now.options, ...patch });
  const render = () => {
    if (!now) return;
    const focus = root.contains(document.activeElement) ? document.activeElement.getAttribute('aria-label') || document.activeElement.textContent : null;
    clear(root);
    const checking = now.phase === 'checking';
    const checked = now.checkedAtMs ? `Conferido em ${new Date(now.checkedAtMs).toLocaleString('pt-BR', { dateStyle: 'short', timeStyle: 'short' })}` : 'Ainda não conferido';
    const o = now.options;
    root.append(section('Atualização',
      setRow(now.newer ? `ModBridge ${now.newer.version} disponível` : 'Versão nova', `${checked}. ${now.newer ? '' : now.checkedAtMs ? 'Você está em dia.' : ''}`.trim(), h('div', { class: 'acts' },
        now.newer ? button('O que mudou', () => showChanges(now)) : null,
        button(checking ? 'Conferindo…' : 'Ver se há versão nova', () => ask('updates/check'), { disabled: checking }))),
      toggleRow('Conferir ao abrir', 'Lê a lista de versões no GitHub. Não manda nada seu', o.check, (v) => options({ check: v })),
      toggleRow('Atualizar sozinho', now.unavailable || 'Baixa e troca quando você fechar o ModBridge', o.auto, (v) => options({ auto: v }), { disabled: !!now.unavailable || !o.check }),
      toggleRow('Receber versões de teste', 'As betas saem antes e podem ter defeitos', o.betas, (v) => options({ betas: v })),
      now.previous && !now.unavailable ? setRow('Voltar para a versão anterior', `A ${now.previous} está guardada`, button('Voltar', back)) : null));
    if (focus) [...root.querySelectorAll('button, input')].find((e) => (e.getAttribute('aria-label') || e.textContent) === focus)?.focus();
  };
  render();
  listeners.add(render);
  return { root, stop: () => listeners.delete(render) };
}

async function back() {
  const ok = await dialogs.confirmDialog({
    title: `Voltar para o ModBridge ${now.previous}?`, okLabel: 'Voltar',
    message: `O ModBridge fecha, troca e abre de novo. A ${now.current} fica guardada, e os seus mods, ajustes e saves não mudam.`,
  });
  if (ok) await ask('updates/back');
}
