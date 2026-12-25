// Painel "Programar": o motor-llm (modelo local, ou online com o aceite) lê e edita os scripts do projeto aberto, compila, vê
// os erros e corrige. Nada vai ao disco sozinho: as mudanças ficam como propostas com diff, e "Aplicar" grava com desfazer.
// RPCs coding/* (README, Ponte JS ↔ .NET); os passos chegam por coding/step.

import * as rpc from './rpc.js';
import { state, on } from './state.js';
import { icons } from './icons.js';
import { h, clear, errorMessage, basename, plural } from './util.js';
import * as dialogs from './dialogs.js';
import * as editor from './editor.js';
import * as project from './project.js';
import { composer, stepLog, reportError } from './agent-ui.js';

const SIGNS = { add: '+', del: '−', gap: '⋯' };

let hooks = { setCount: () => {} };
let ui = null;
let current = null;
/** Projeto do registro mostrado. */
let shownProject = null;
/** Arquivo mostrado no diff. */
let selected = null;

export function buildCodingPanel(panelHooks) {
  hooks = { ...hooks, ...panelHooks };
  const log = stepLog('Peça em português: "faça o companheiro avisar quando anoitecer", "corrija os erros", "explique este projeto". '
    + 'A IA lê os scripts, propõe as mudanças e confere se compilam. Você revisa o diff antes de gravar.');
  const box = composer({
    key: 'coding',
    placeholder: 'O que a IA deve fazer nos scripts deste projeto? (Ctrl+Enter envia)',
    onSend: send,
    onStop: () => rpc.request('coding/stop').catch((e) => reportError(log, e)),
  });
  const button = (text, onclick, title = '', extra = '') => h('button', { type: 'button', class: `btn small${extra}`, text, title, onclick });
  const files = h('div', { class: 'cd-files', attrs: { role: 'listbox', 'aria-label': 'Arquivos propostos' } });
  const diff = h('div', { class: 'cd-diff', attrs: { tabindex: '0', 'aria-label': 'Diferenças do arquivo' } });
  const summary = h('span', { class: 'cd-summary' });
  const undoBtn = button('Desfazer', () => change('coding/undo', undefined, 'Desfeito'));
  const discardBtn = button('Descartar', discard, 'Descarta todas as propostas');
  const applyOne = button('Aplicar este arquivo', () => change('coding/apply', { paths: [selected] }, 'Aplicado'));
  const applyBtn = button('Aplicar tudo', () => change('coding/apply', { paths: null }, 'Aplicado'), 'Grava as propostas no projeto', ' primary');
  const el = h('div', { class: 'panel-view ag-panel' },
    h('div', { class: 'ag-left' }, log.el, box.el),
    h('div', { class: 'ag-right' },
      h('div', { class: 'ag-bar' }, summary, h('span', { class: 'ag-spacer' }), undoBtn, discardBtn, applyOne, applyBtn),
      h('div', { class: 'cd-review' }, files, diff)));
  const tools = h('div', { class: 'tools' },
    h('button', { type: 'button', class: 'icon-btn', title: 'Nova conversa (as propostas ficam)', html: icons.newFile, onclick: newTalk }));

  ui = { log, box, files, diff, summary, applyBtn, applyOne, discardBtn, undoBtn };
  rpc.on('coding/step', (step) => log.add(step));
  // O painel "Criar mod" usa a mesma IA: ao terminar, as propostas e o desfazer mudaram.
  rpc.on('mod/changed', (mod) => { if (!mod.working) refresh(); });
  on('project', () => {
    // O evento também vem ao recarregar o mesmo projeto (arquivos novos): o registro fica.
    const directory = state.project ? state.project.directory : null;
    if (directory !== shownProject) {
      shownProject = directory;
      selected = null;
      log.clear();
    }

    refresh();
  });
  render();
  return { el, tools, onShow: refresh };
}

async function refresh() {
  try {
    current = state.project ? await rpc.request('coding/state') : null;
  } catch (error) {
    current = null;
    reportError(ui.log, error);
  }

  render();
}

async function send({ prompt, profile, model }) {
  // A IA lê o disco: o que está só no editor ficaria de fora e viraria conflito ao aplicar.
  const dirty = editor.dirtyTabs().length;
  if (dirty) {
    const save = await dialogs.confirmDialog({
      title: 'Salvar antes de pedir?',
      message: `Há ${plural(dirty, 'arquivo não salvo', 'arquivos não salvos')}. A IA lê os arquivos do disco.`,
      okLabel: 'Salvar tudo e enviar',
    });
    if (!save || !(await editor.saveAll())) return false;
  }

  ui.log.add({ kind: 'user', text: prompt });
  current = { changes: [], applied: [], ...current, busy: true };
  render();
  try {
    current = await rpc.request('coding/run', { prompt, profile, model });
    return true;
  } catch (error) {
    reportError(ui.log, error);
    await refresh();
    return false;
  } finally {
    render();
  }
}

async function change(method, params, verb) {
  try {
    const result = await rpc.request(method, params);
    current = result.state;
    await project.onExternalChanges({ paths: result.files });
    editor.scheduleProjectDiagnostics();
    ui.log.add({ kind: 'done', text: `${verb}: ${result.files.map(basename).join(', ')}.` });
  } catch (error) {
    dialogs.errorDialog('Programar', errorMessage(error));
  }

  render();
}

async function discard() {
  const ok = await dialogs.confirmDialog({
    title: 'Descartar propostas',
    message: 'As mudanças propostas e ainda não aplicadas se perdem.',
    okLabel: 'Descartar',
    danger: true,
  });
  if (!ok) return;
  try {
    current = await rpc.request('coding/discard', { paths: null });
  } catch (error) {
    reportError(ui.log, error);
  }

  render();
}

async function newTalk() {
  if (!state.project) return;
  try {
    current = await rpc.request('coding/reset');
    ui.log.clear();
  } catch (error) {
    reportError(ui.log, error);
  }

  render();
}

function render() {
  const s = current;
  const changes = (s && s.changes) || [];
  const busy = !!(s && s.busy);
  let blocked = null;
  if (!state.project) blocked = 'Abra um projeto: a IA programa nos scripts dele.';
  else if (s && s.readOnly) blocked = 'Este projeto usa um nativo (só leitura). Torne-o seu para a IA editar.';
  ui.box.set({ busy, blocked });
  if (!changes.some((c) => c.path === selected)) selected = changes.length ? changes[0].path : null;
  hooks.setCount(changes.length, 'info');

  clear(ui.summary);
  if (changes.length) {
    ui.summary.append(h('b', { text: plural(changes.length, 'arquivo proposto', 'arquivos propostos') }),
      h('span', { class: s.errors ? 'cd-bad' : 'cd-good', text: s.errors ? ` · ${plural(s.errors, 'erro')} de compilação` : ' · compila' }));
  } else {
    ui.summary.append(h('span', { class: 'muted', text: 'Nenhuma mudança proposta' }));
  }

  ui.applyBtn.disabled = busy || !changes.length;
  ui.discardBtn.disabled = ui.applyBtn.disabled;
  ui.applyOne.hidden = changes.length < 2;
  ui.applyOne.disabled = busy;
  const last = s && s.applied && s.applied[0];
  ui.undoBtn.disabled = busy || !last;
  ui.undoBtn.title = last ? `Desfaz: ${last.title} (${last.files.join(', ')})` : 'Nada aplicado para desfazer';

  clear(ui.files);
  ui.files.hidden = !changes.length;
  for (const c of changes) {
    ui.files.appendChild(h('button', {
      type: 'button',
      class: `cd-file${c.path === selected ? ' active' : ''}`,
      attrs: { role: 'option', 'aria-selected': c.path === selected ? 'true' : 'false' },
      title: c.path,
      onclick: () => {
        selected = c.path;
        render();
      },
    },
    h('span', { class: 'cd-name', text: c.path }),
    c.isNew ? h('span', { class: 'badge', text: 'novo' }) : null,
    h('span', { class: 'cd-good', text: `+${c.added}` }),
    h('span', { class: 'cd-bad', text: `−${c.removed}` })));
  }

  clear(ui.diff);
  const shown = changes.find((c) => c.path === selected);
  for (const line of (shown && shown.lines) || []) {
    ui.diff.appendChild(h('div', { class: `cd-line cd-${line.kind}` },
      h('span', { class: 'cd-no', text: line.oldLine || '' }),
      h('span', { class: 'cd-no', text: line.newLine || '' }),
      h('span', { class: 'cd-sign', text: SIGNS[line.kind] || ' ' }),
      h('span', { class: 'cd-code', text: line.text })));
  }
}
