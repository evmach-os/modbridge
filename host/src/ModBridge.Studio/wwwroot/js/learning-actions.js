// Ações do reflexo no painel "Aprendizado" (learning-panel.js): modo treino, pontos de restauração, exportar/importar,
// reprocessar, zerar e o editor pequeno de um peso (célula do mapa da aba Pesos). Tudo pelos RPCs learning/*
// (docs/propostas/APRENDIZADO-3-NIVEIS.md §9.3). O Studio só tem o seletor de PASTA (dialog/pickFolder): exportar pede
// a pasta + o nome do arquivo; importar, o caminho do arquivo (a pasta pelo seletor, o nome digitado).

import * as rpc from './rpc.js';
import { icons } from './icons.js';
import { h, clear, errorMessage, storageGet, storageSet, basename, dirname } from './util.js';
import * as dialogs from './dialogs.js';
import { signed, dateTime, count, inputText, parseNumber, lockText, featureText } from './learning-views.js';

/** Extensão sugerida para a exportação (o conteúdo é decidido pelo .NET; o nome é livre). */
const EXPORT_EXTENSION = '.aprendizado';
const MAX_SNAPSHOTS = 200;

/** Mensagem de erro de um RPC learning/* (método que esta versão do Studio ainda não tem = frase própria). */
export function rpcError(error, method) {
  if (error && error.code === 'methodNotFound') {
    return `Este Studio ainda não tem "${method}" (aprendizado dos reflexos). Atualize o ModBridge.`;
  }

  return errorMessage(error);
}

/** {ok: false} vira erro; o resto passa. */
function checkOk(result, what) {
  if (result && result.ok === false) {
    throw new Error(result.error || result.message || `${what}: não foi possível.`);
  }

  return result;
}

function joinPath(folder, file) {
  if (!folder || !file) return '';
  return `${folder.replace(/[\\/]+$/, '')}\\${file}`;
}

function stamp() {
  const d = new Date();
  const p = (n) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}-${p(d.getHours())}${p(d.getMinutes())}`;
}

function safeName(name) {
  return String(name || 'reflexo').replace(/[<>:"/\\|?*\s]+/g, '-');
}

function snapshotCheck(label) {
  const input = h('input', { type: 'checkbox', checked: true });
  return {
    input,
    el: h('label', { class: 'check inline', title: 'Dá para voltar a ele em "Restauração…"' }, input, h('span', { text: label })),
  };
}

async function snapshotBefore(name, label) {
  checkOk(await rpc.request('learning/snapshots/create', { name, label }), 'Ponto de restauração');
}

// ---------------------------------------------------------------- modo treino

/** learning/training/set. Devolve true se gravou. */
export async function setTraining(name, on) {
  try {
    checkOk(await rpc.request('learning/training/set', { name, on }), 'Modo treino');
    dialogs.toast(on
      ? `Modo treino ligado em "${name}": explora mais para aprender mais rápido (nunca em perigo crítico).`
      : `Modo treino desligado em "${name}".`, 'success', 3500);
    return true;
  } catch (error) {
    dialogs.toast(rpcError(error, 'learning/training/set'), 'error', 6000);
    return false;
  }
}

// ---------------------------------------------------------------- pontos de restauração

/** Diálogo "Pontos de restauração": criar com rótulo, voltar e apagar. onChanged: o reflexo mudou (voltou a um ponto). */
export async function openSnapshots(name, { onChanged } = {}) {
  let list = null;
  let error = '';
  let busy = false;

  const listEl = h('div', { class: 'lr-snapshots' });
  const labelInput = h('input', { type: 'text', class: 'input', placeholder: 'Ex.: antes de mudar os impactos', spellcheck: false, maxLength: 80 });
  const createBtn = h('button', { type: 'button', class: 'btn primary', text: 'Criar ponto', onclick: () => create() });
  labelInput.addEventListener('keydown', (event) => {
    if (event.key === 'Enter') {
      event.preventDefault();
      create();
    }
  });

  const render = () => {
    clear(listEl);
    if (error) listEl.appendChild(h('div', { class: 'error-text small lr-snapshot-msg', text: error }));
    if (!list) {
      listEl.appendChild(h('div', { class: 'muted small lr-snapshot-msg', text: 'Carregando…' }));
      return;
    }

    if (!list.length) {
      listEl.appendChild(h('div', { class: 'muted small lr-snapshot-msg', text: 'Nenhum ponto de restauração ainda.' }));
      return;
    }

    for (const snap of list.slice(0, MAX_SNAPSHOTS)) listEl.appendChild(row(snap));
  };

  const row = (snap) => h('div', { class: 'lr-snapshot' },
    h('div', { class: 'lr-snapshot-main' },
      h('span', { class: 'lr-name ellipsis', text: snap.label || '(sem rótulo)', title: snap.label || undefined }),
      h('span', { class: 'muted small' },
        `${dateTime(snap.at)} · ${count(snap.decisions, 'decisão', 'decisões')}`,
        snap.includesMotor ? h('span', { class: 'badge ok lr-gap', text: 'com o motor', title: 'Inclui o arquivo da tarefa do nível 2 (motor-llm)' }) : null)),
    h('button', { type: 'button', class: 'btn small', text: 'Voltar a este…', disabled: busy, onclick: () => restore(snap) }),
    h('button', { type: 'button', class: 'icon-btn', title: 'Apagar este ponto', html: icons.trash, disabled: busy, onclick: () => remove(snap) }));

  const load = async () => {
    try {
      const result = await rpc.request('learning/snapshots', { name });
      list = Array.isArray(result) ? result : [];
      error = '';
    } catch (e) {
      list = list || [];
      error = rpcError(e, 'learning/snapshots');
    }

    render();
  };

  const run = async (work) => {
    if (busy) return;
    busy = true;
    createBtn.disabled = true;
    try {
      await work();
      error = '';
    } catch (e) {
      error = errorMessage(e);
    } finally {
      busy = false;
      createBtn.disabled = false;
    }

    await load();
  };

  const create = () => run(async () => {
    const label = labelInput.value.trim() || `Ponto de ${new Date().toLocaleString('pt-BR')}`;
    try {
      checkOk(await rpc.request('learning/snapshots/create', { name, label }), 'Criar ponto');
    } catch (e) {
      throw new Error(rpcError(e, 'learning/snapshots/create'));
    }

    labelInput.value = '';
    dialogs.toast(`Ponto de restauração "${label}" criado.`, 'success');
  });

  const restore = async (snap) => {
    const ok = await dialogs.confirmDialog({
      title: 'Voltar ao ponto de restauração',
      message: `Voltar o reflexo "${name}" ao ponto "${snap.label || '(sem rótulo)'}" (${dateTime(snap.at)})? O que ele aprendeu depois disso se perde (crie um ponto antes, se quiser guardar).${snap.includesMotor ? ' A tarefa do motor (nível 2) também volta.' : ''}`,
      okLabel: 'Voltar a este ponto',
      danger: true,
    });
    if (!ok) return;
    await run(async () => {
      try {
        checkOk(await rpc.request('learning/snapshots/restore', { name, id: snap.id }), 'Voltar ao ponto');
      } catch (e) {
        throw new Error(rpcError(e, 'learning/snapshots/restore'));
      }

      dialogs.toast(`O reflexo "${name}" voltou ao ponto "${snap.label || '(sem rótulo)'}".`, 'success');
      if (onChanged) onChanged();
    });
  };

  const remove = async (snap) => {
    const ok = await dialogs.confirmDialog({
      title: 'Apagar ponto de restauração',
      message: `Apagar o ponto "${snap.label || '(sem rótulo)'}" (${dateTime(snap.at)})? O aprendizado atual não muda.`,
      okLabel: 'Apagar',
      danger: true,
    });
    if (!ok) return;
    await run(async () => {
      try {
        checkOk(await rpc.request('learning/snapshots/delete', { name, id: snap.id }), 'Apagar ponto');
      } catch (e) {
        throw new Error(rpcError(e, 'learning/snapshots/delete'));
      }
    });
  };

  render();
  load();
  await dialogs.modal({
    title: `Pontos de restauração — ${name}`,
    width: 640,
    body: h('div', { class: 'form' },
      h('p', { class: 'modal-detail', text: 'Uma cópia do que o reflexo aprendeu (pesos, contagens e histórico; com o nível 2 ativo, também a tarefa do motor). Crie um antes de mexer nos impactos, reprocessar ou zerar, para poder voltar.' }),
      h('div', { class: 'field' },
        h('span', { class: 'field-label', text: 'Novo ponto' }),
        h('div', { class: 'row' }, labelInput, createBtn)),
      h('div', { class: 'field' },
        h('span', { class: 'field-label', text: 'Pontos guardados' }),
        listEl)),
    // Sem botão principal: Enter no rótulo cria o ponto (não fecha o diálogo).
    buttons: [{ label: 'Fechar', value: null }],
  });
}

// ---------------------------------------------------------------- exportar / importar

/** Exportar: pasta (seletor do Studio) + nome do arquivo → learning/export {path}. */
export async function exportLearning(name) {
  let folder = storageGet('mb.learningExportDir', '');
  let exported = '';
  const fileInput = h('input', { type: 'text', class: 'input', value: `${safeName(name)}-${stamp()}${EXPORT_EXTENSION}`, spellcheck: false });
  const folderInput = h('input', { type: 'text', class: 'input', readOnly: true, value: folder, placeholder: 'Escolha uma pasta…' });
  const preview = h('div', { class: 'field-hint' });
  const update = () => {
    const path = joinPath(folder, fileInput.value.trim());
    preview.textContent = path ? `Será gravado em: ${path}` : 'Escolha a pasta e o nome do arquivo.';
  };

  fileInput.addEventListener('input', update);
  update();

  const pick = async () => {
    try {
      const chosen = await rpc.request('dialog/pickFolder', { title: 'Onde gravar a exportação do aprendizado?', initialDirectory: folder || null });
      if (chosen) {
        folder = chosen;
        folderInput.value = chosen;
        update();
      }
    } catch (error) {
      dialogs.toast(errorMessage(error), 'error');
    }
  };

  const body = h('div', { class: 'form' },
    h('p', { class: 'modal-detail', text: 'Um arquivo com o que o reflexo aprendeu (modelo, histórico e ajustes) e, com o nível 2 ativo, a tarefa do motor. Serve para guardar, levar para outro computador ou importar em outro projeto com o mesmo reflexo.' }),
    h('div', { class: 'field' },
      h('span', { class: 'field-label', text: 'Pasta' }),
      h('div', { class: 'row' }, folderInput, h('button', { type: 'button', class: 'btn', text: 'Escolher…', onclick: pick }))),
    h('label', { class: 'field' }, h('span', { class: 'field-label', text: 'Nome do arquivo' }), fileInput),
    preview);

  const path = await dialogs.modal({
    title: `Exportar o aprendizado — ${name}`,
    body,
    width: 580,
    buttons: [
      {
        label: 'Exportar',
        primary: true,
        validate: async () => {
          const file = fileInput.value.trim();
          if (!folder) return 'Escolha a pasta.';
          if (!file || /[<>:"/\\|?*]/.test(file)) return 'Informe um nome de arquivo válido (sem \\ / : * ? " < > |).';
          const target = joinPath(folder, file);
          try {
            checkOk(await rpc.request('learning/export', { name, path: target }), 'Exportar');
          } catch (error) {
            return rpcError(error, 'learning/export');
          }

          exported = target;
          return true;
        },
        value: () => exported,
      },
      { label: 'Cancelar', value: null },
    ],
  });

  if (path) {
    storageSet('mb.learningExportDir', folder);
    storageSet('mb.learningLastFile', path);
    dialogs.toast(`Aprendizado de "${name}" exportado para ${path}.`, 'success', 5000);
  }
}

/** Importar: caminho do arquivo (pasta pelo seletor + nome) → learning/import {path}; ponto de restauração antes. */
export async function importLearning(name, { onChanged } = {}) {
  const pathInput = h('input', {
    type: 'text',
    class: 'input',
    value: storageGet('mb.learningLastFile', ''),
    placeholder: `C:\\…\\${safeName(name)}-${stamp()}${EXPORT_EXTENSION}`,
    spellcheck: false,
  });
  const snap = snapshotCheck('Criar um ponto de restauração antes ("antes de importar")');

  const pick = async () => {
    const current = pathInput.value.trim();
    try {
      const chosen = await rpc.request('dialog/pickFolder', {
        title: 'Pasta do arquivo exportado',
        initialDirectory: dirname(current) || storageGet('mb.learningExportDir', '') || null,
      });
      if (chosen) {
        pathInput.value = joinPath(chosen, basename(current) || `${safeName(name)}${EXPORT_EXTENSION}`);
        pathInput.focus();
        const dot = pathInput.value.lastIndexOf('\\') + 1;
        pathInput.setSelectionRange(dot, pathInput.value.length);
      }
    } catch (error) {
      dialogs.toast(errorMessage(error), 'error');
    }
  };

  let done = false;
  await dialogs.modal({
    title: `Importar o aprendizado — ${name}`,
    width: 600,
    body: h('div', { class: 'form' },
      h('p', { class: 'modal-message', text: `Importar substitui o que o reflexo "${name}" aprendeu (pesos, contagens e histórico) e, se o arquivo trouxer, a tarefa do motor (nível 2).` }),
      h('div', { class: 'field' },
        h('span', { class: 'field-label', text: 'Arquivo' }),
        h('div', { class: 'row' }, pathInput, h('button', { type: 'button', class: 'btn', text: 'Escolher pasta…', onclick: pick })),
        h('span', { class: 'field-hint', text: 'O seletor escolhe a pasta; complete com o nome do arquivo que "Exportar…" gravou.' })),
      snap.el),
    buttons: [
      {
        label: 'Importar',
        primary: true,
        validate: async () => {
          const path = pathInput.value.trim();
          if (!path || !/^[A-Za-z]:[\\/]|^\\\\/.test(path) || /[\\/]$/.test(path)) return 'Informe o caminho completo do arquivo (ex.: C:\\Pasta\\arquivo).';
          try {
            if (snap.input.checked) await snapshotBefore(name, 'antes de importar');
            checkOk(await rpc.request('learning/import', { name, path }), 'Importar');
          } catch (error) {
            return rpcError(error, 'learning/import');
          }

          storageSet('mb.learningLastFile', path);
          done = true;
          return true;
        },
        value: true,
      },
      { label: 'Cancelar', value: null },
    ],
  });

  if (done) {
    dialogs.toast(`Aprendizado importado em "${name}".`, 'success', 4000);
    if (onChanged) onChanged();
  }
}

// ---------------------------------------------------------------- reprocessar / zerar

function reprocessText(result) {
  const r = result || {};
  const decisions = typeof r.decisions === 'number'
    ? `${count(r.decisions, 'decisão reprocessada', 'decisões reprocessadas')}`
    : 'Histórico reprocessado';
  let motor;
  if (r.motorSent === true) motor = 'as recompensas novas foram para o motor (nível 2).';
  else if (typeof r.motorSent === 'number' && r.motorSent > 0) motor = `${count(r.motorSent, 'recompensa enviada', 'recompensas enviadas')} ao motor (nível 2).`;
  else motor = 'nada foi para o motor (nível 2 fora do ar ou não usado por este reflexo).';
  return `${decisions}; ${motor}\nOs pesos foram reaprendidos a partir do bom senso com a tabela de impactos atual.`;
}

/** Reprocessar (confirma; ponto de restauração antes; mostra o resultado). */
export async function reprocess(name, { onChanged } = {}) {
  const snap = snapshotCheck('Criar um ponto de restauração antes ("antes de reprocessar")');
  let result = null;
  const ok = await dialogs.modal({
    title: `Reprocessar — ${name}`,
    width: 540,
    cancelValue: false,
    body: h('div', { class: 'form' },
      h('p', { class: 'modal-message', text: 'Recalcula a recompensa de cada decisão do histórico com a tabela de impactos atual, reaprende os pesos do zero a partir do bom senso e manda ao motor (nível 2) as recompensas novas de cada decisão.' }),
      h('p', { class: 'modal-detail', text: 'Use depois de mudar um impacto. Com um histórico grande pode levar alguns segundos.' }),
      snap.el),
    buttons: [
      {
        label: 'Reprocessar',
        primary: true,
        validate: async () => {
          try {
            if (snap.input.checked) await snapshotBefore(name, 'antes de reprocessar');
            result = (await rpc.request('learning/reprocess', { name })) || {};
          } catch (error) {
            return rpcError(error, 'learning/reprocess');
          }

          return true;
        },
        value: true,
      },
      { label: 'Cancelar', value: false },
    ],
  });
  if (!ok || !result) return;
  if (onChanged) onChanged();
  await dialogs.modal({
    title: 'Reprocessado',
    width: 480,
    body: h('p', { class: 'modal-message', text: reprocessText(result) }),
    buttons: [{ label: 'OK', value: true, primary: true }],
  });
}

/** Zerar (confirma; "também no motor"; ponto de restauração antes). */
export async function resetLearning(name, { onChanged } = {}) {
  const motor = h('input', { type: 'checkbox' });
  const snap = snapshotCheck('Criar um ponto de restauração antes ("antes de zerar")');
  let done = false;
  await dialogs.modal({
    title: `Zerar o aprendizado — ${name}`,
    width: 540,
    body: h('div', { class: 'form' },
      h('p', { class: 'modal-message', text: `Apagar o que o reflexo "${name}" aprendeu (pesos, contagens e histórico)? Ele volta a decidir só pelo bom senso (os pesos iniciais).` }),
      h('label', { class: 'check inline', title: 'Zera também a tarefa do nível 2 no motor-llm (o que a camada do motor aprendeu)' },
        motor, h('span', { text: 'Também no motor (zera a tarefa do nível 2)' })),
      snap.el),
    buttons: [
      {
        label: 'Zerar',
        primary: true,
        danger: true,
        validate: async () => {
          try {
            if (snap.input.checked) await snapshotBefore(name, 'antes de zerar');
            checkOk(await rpc.request('learning/reset', { name, includeMotor: motor.checked }), 'Zerar');
          } catch (error) {
            return rpcError(error, 'learning/reset');
          }

          done = true;
          return true;
        },
        value: true,
      },
      { label: 'Cancelar', value: null },
    ],
  });

  if (done) {
    dialogs.toast(`Aprendizado de "${name}" zerado${motor.checked ? ' (também no motor)' : ''}.`, 'success', 4000);
    if (onChanged) onChanged();
  }
}

// ---------------------------------------------------------------- editor de um peso

let weightEditor = null;

export function isWeightEditorOpen() {
  return !!weightEditor;
}

export function closeWeightEditor() {
  if (weightEditor) weightEditor.close();
}

/**
 * Editor pequeno de uma célula do mapa de pesos: valor, travar e destravar (learning/weights/set).
 * host: elemento posicionado onde o editor flutua (o painel); anchor: a célula clicada.
 */
export function openWeightEditor({ name, row, cell, anchor, host, onDone }) {
  closeWeightEditor();
  const locked = !!cell.locked;
  const feature = featureText(row.feature, row.value);
  const start = locked && cell.lockValue !== null && cell.lockValue !== undefined ? cell.lockValue : cell.weight;
  const input = h('input', {
    type: 'text',
    class: 'input small lr-num',
    value: inputText(start) || '0',
    spellcheck: false,
    attrs: { inputmode: 'decimal', 'aria-label': 'Peso' },
  });
  const errorEl = h('div', { class: 'error-text small' });
  let busy = false;

  const readWeight = () => {
    const n = parseNumber(input.value);
    if (n === null || Number.isNaN(n)) {
      errorEl.textContent = 'Informe um número (ex.: -1,5).';
      input.focus();
      return null;
    }

    return n;
  };

  const send = async (params, message) => {
    if (busy) return;
    busy = true;
    for (const b of buttons) b.disabled = true;
    errorEl.textContent = '';
    try {
      checkOk(await rpc.request('learning/weights/set', { name, feature: row.feature, value: row.value, action: cell.action, ...params }), 'Peso');
      dialogs.toast(message, 'success', 2400);
      close();
      if (onDone) onDone();
    } catch (error) {
      errorEl.textContent = rpcError(error, 'learning/weights/set');
    } finally {
      busy = false;
      for (const b of buttons) b.disabled = false;
    }
  };

  const apply = () => {
    const w = readWeight();
    if (w !== null) send({ weight: w }, `Peso de "${cell.action}" com ${feature}: ${signed(w)}.`);
  };
  const lock = () => {
    const w = readWeight();
    if (w !== null) send({ weight: w, lock: true }, `Peso de "${cell.action}" com ${feature} travado em ${signed(w)}.`);
  };
  const unlock = () => send({ unlock: true }, `Peso de "${cell.action}" com ${feature} destravado: volta a aprender.`);

  const buttons = [
    h('button', { type: 'button', class: 'btn small primary', text: 'Aplicar', title: 'Muda o valor; o aprendizado continua mexendo nele', onclick: apply }),
    h('button', { type: 'button', class: 'btn small', text: locked ? 'Travar neste valor' : 'Travar', title: 'Fixa o valor: o aprendizado não mexe mais neste peso', onclick: lock }),
    locked ? h('button', { type: 'button', class: 'btn small', text: 'Destravar', title: 'Volta a aprender a partir do valor atual', onclick: unlock }) : null,
    h('button', { type: 'button', class: 'btn small', text: 'Cancelar', onclick: () => close() }),
  ].filter(Boolean);

  const el = h('div', { class: 'lr-popover', attrs: { role: 'dialog', 'aria-label': `Peso de ${cell.action} com ${feature}` } },
    h('div', { class: 'lr-popover-title' },
      h('span', { class: 'mono ellipsis', text: feature, title: row.label ? `${row.label}\n${feature}` : feature }),
      h('span', { class: 'muted', text: '×' }),
      h('span', { class: 'mono', text: cell.action })),
    h('div', {
      class: 'muted small',
      text: [`peso ${signed(cell.weight)}`, count(cell.count, 'vez', 'vezes'), locked ? `travado em ${lockText(cell)}` : null].filter(Boolean).join(' · '),
    }),
    h('div', { class: 'row' }, h('span', { class: 'field-label', text: 'Peso' }), input),
    h('div', { class: 'row wrap lr-popover-buttons' }, buttons),
    errorEl,
    h('div', { class: 'field-hint', text: 'Vale na hora com o projeto rodando e fica no manifesto do projeto (seção "learning").' }));

  const onDown = (event) => {
    if (!el.contains(event.target)) close();
  };

  const close = () => {
    if (!weightEditor || weightEditor.el !== el) return;
    document.removeEventListener('mousedown', onDown, true);
    el.remove();
    weightEditor = null;
    if (anchor && anchor.isConnected) {
      try { anchor.focus(); } catch { /* ignora */ }
    }
  };

  el.addEventListener('keydown', (event) => {
    if (event.key === 'Escape') {
      event.preventDefault();
      event.stopPropagation();
      close();
    } else if (event.key === 'Enter' && event.target === input) {
      event.preventDefault();
      apply();
    }
  });

  host.appendChild(el);
  weightEditor = { el, close };

  // Posição: logo abaixo da célula (ou acima, se não couber), dentro do painel.
  const hostRect = host.getBoundingClientRect();
  const anchorRect = anchor.getBoundingClientRect();
  const width = el.offsetWidth;
  const height = el.offsetHeight;
  let left = anchorRect.left - hostRect.left;
  let top = anchorRect.bottom - hostRect.top + 4;
  if (left + width > hostRect.width - 4) left = Math.max(4, hostRect.width - width - 4);
  if (top + height > hostRect.height - 4) top = Math.max(4, anchorRect.top - hostRect.top - height - 4);
  el.style.left = `${left}px`;
  el.style.top = `${top}px`;

  setTimeout(() => {
    if (weightEditor && weightEditor.el === el) document.addEventListener('mousedown', onDown, true);
  }, 0);
  input.focus();
  input.select();
}
