// Cópia de um projeto pronto que ficou para trás: o aviso no editor e a caixa "O que mudou" (natives/updatePlan, /compareFile,
// /update). Nada seu é trocado sem você marcar.

import * as rpc from './rpc.js';
import { state, on } from './state.js';
import { h, clear, basename, errorMessage, storageGet, storageSet } from './util.js';
import { section } from './ui.js';
import * as dialogs from './dialogs.js';
import * as editor from './editor.js';
import { languageFor } from './monaco-setup.js';

const LATER = 'mb.copyLater';
const laterKey = (p) => `${p.directory.toLowerCase()}|${p.newerOrigin}`;

/** O aviso acima do editor. onUpdated(info): o projeto depois da atualização. */
export function initCopyBanner(host, onUpdated) {
  const render = () => {
    clear(host);
    const p = state.project;
    host.hidden = !p || !p.newerOrigin || storageGet(LATER, []).includes(laterKey(p));
    if (host.hidden) return;
    host.append(
      h('span', null, h('b', { text: 'Sua cópia está desatualizada. ' }), `Ela nasceu da versão ${p.nativeOrigin.version}, e a atual é a ${p.newerOrigin}.`),
      h('div', { class: 'acts' },
        h('button', {
          type: 'button', class: 'btn small', text: 'Agora não', onclick: () => {
            storageSet(LATER, [...storageGet(LATER, []), laterKey(p)].slice(-50));
            render();
            dialogs.toast('O aviso volta na próxima versão.');
          },
        }),
        h('button', { type: 'button', class: 'btn small primary', text: 'Ver o que mudou', onclick: () => showUpdate(onUpdated) })));
  };
  render();
  on('project', render);
}

const GROUPS = [
  ['original', 'Só o original mudou', true],
  ['both', 'Você e o original mudaram', false],
  ['unknown', 'Diferentes do original', false],
  ['mine', 'Só você mudou', null],
];

async function showUpdate(onUpdated) {
  let plan;
  try {
    plan = await rpc.request('natives/updatePlan');
  } catch (error) {
    await dialogs.errorDialog('O que mudou', errorMessage(error));
    return;
  }

  const boxes = new Map();
  const row = (file, checked) => {
    const box = checked === null ? null : h('input', { type: 'checkbox', checked });
    if (box) boxes.set(file.path, box);
    const hint = checked === null ? 'Fica como está'
      : !file.inOriginal ? 'O original não tem mais este arquivo'
        : !file.inMine ? 'Arquivo novo'
          : file.change === 'original' ? '' : 'Marcado: usa o novo e guarda o seu ao lado';
    return h(box ? 'label' : 'div', { class: 'pick' }, box || h('span'),
      h('span', { class: 'set-text' }, h('span', { class: 'set-title', text: basename(file.path), title: file.path }), hint ? h('span', { class: 'set-hint', text: hint }) : null),
      file.inMine && file.inOriginal
        ? h('button', { type: 'button', class: 'link-btn', text: 'Comparar', onclick: (event) => { event.preventDefault(); compare(file.path); } })
        : h('span'));
  };
  const parts = GROUPS.map(([change, title, checked]) => {
    const files = plan.files.filter((f) => f.change === change);
    return files.length ? section(title, h('div', { class: 'picks' }, files.map((f) => row(f, checked)))) : null;
  });
  const body = h('div', { class: 'update-plan' },
    plan.hasBase ? null : h('p', { class: 'muted', text: 'Esta cópia é antiga e não guardou de onde partiu: não dá para saber quem mudou cada arquivo. Compare antes de marcar.' }),
    parts.some(Boolean) ? parts : h('p', { text: 'Os arquivos são iguais aos do original. Só as opções e o número da versão mudam.' }),
    h('p', { class: 'muted', text: 'Uma cópia do projeto é guardada antes. A memória não muda.' }));
  const ok = await dialogs.modal({
    title: `O que mudou da ${plan.fromVersion} para a ${plan.toVersion}`, body, width: 600, cancelValue: false,
    buttons: [{ label: 'Atualizar a cópia', value: true, primary: true }, { label: 'Cancelar', value: false }],
  });
  if (!ok || !(await editor.confirmDiscardAll('A cópia será atualizada.'))) return;
  try {
    const result = await rpc.request('natives/update', { paths: [...boxes].filter(([, box]) => box.checked).map(([path]) => path) });
    editor.closeAllTabs({ skipDocClose: true });
    await onUpdated(result.project);
    const aside = result.keptAside.length ? ` Os seus ficaram ao lado, com .meu no fim.` : '';
    dialogs.toast(`Cópia atualizada para a ${plan.toVersion}.${aside} O projeto anterior está em ${result.backupDirectory}`, 'success', 12000);
  } catch (error) {
    await dialogs.errorDialog('Atualizar a cópia', errorMessage(error));
  }
}

/** Os dois arquivos lado a lado, só leitura: o seu à esquerda, o original à direita. */
async function compare(path) {
  let pair;
  try {
    pair = await rpc.request('natives/compareFile', { path });
  } catch (error) {
    dialogs.toast(errorMessage(error), 'error');
    return;
  }

  const host = h('div', { class: 'compare-host' });
  let diff = null;
  const models = [];
  await dialogs.modal({
    title: basename(path),
    body: h('div', null, h('div', { class: 'compare-heads muted' }, h('span', { text: 'O seu' }), h('span', { text: 'O original' })), host),
    width: 1100,
    buttons: [{ label: 'Fechar', value: true, primary: true }],
    onOpen: () => {
      const monaco = window.monaco;
      const language = languageFor(path);
      models.push(monaco.editor.createModel(pair.mine || '', language), monaco.editor.createModel(pair.original || '', language));
      diff = monaco.editor.createDiffEditor(host, { readOnly: true, originalEditable: false, automaticLayout: true, minimap: { enabled: false }, scrollBeyondLastLine: false });
      diff.setModel({ original: models[0], modified: models[1] });
    },
  });
  if (diff) diff.dispose();
  models.forEach((m) => m.dispose());
}
