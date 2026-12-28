// Memória, conversas, aprendizado e opções de um projeto num arquivo (state/*): as caixas de exportar, importar e substituir.
// Usadas pela tela Memória e por "Substituir o atual".

import * as rpc from './rpc.js';
import { h, plural } from './util.js';
import { tabs, section } from './ui.js';
import * as dialogs from './dialogs.js';

const FILTERS = [{ name: 'Memória do ModBridge', extensions: ['modbridge-memoria'] }];

/** [chave, nome, explicação ao exportar, quantos há]. */
const PARTS = [
  ['memory', 'Memória', 'Nome, preferências, lugares e acontecimentos', (s) => plural(s.memories, 'item', 'itens')],
  ['conversations', 'Conversas', 'O que vocês falaram. Desmarque se for mandar o arquivo a alguém', (s) => plural(s.conversations, 'lembrança')],
  ['learning', 'Aprendizado', 'O que aprendeu lutando', (s) => plural(s.decisions, 'decisão', 'decisões')],
  ['options', 'Opções do mod', 'As que você mudou', (s) => plural(s.options, 'opção', 'opções')],
];

const has = (summary, key) => (summary[{ memory: 'memories', learning: 'decisions' }[key] || key] || 0) > 0;

/** Caixas de marcar, uma por parte. O elemento devolvido ganha value(): {memory: true, ...}. */
export function partsPicker(summary, { hints = {}, only = null } = {}) {
  const boxes = {};
  const list = h('div', { class: 'picks' }, PARTS.filter(([key]) => !only || only.includes(key)).map(([key, title, hint, count]) => {
    const available = has(summary, key);
    boxes[key] = h('input', { type: 'checkbox', checked: available, disabled: !available });
    const text = hints[key] === undefined ? hint : hints[key];
    return h('label', { class: `pick${available ? '' : ' off'}` }, boxes[key],
      h('span', { class: 'set-text' }, h('span', { class: 'set-title', text: title }), text ? h('span', { class: 'set-hint', text }) : null),
      h('span', { class: 'pick-count', text: available ? count(summary) : 'nada ainda' }));
  }));
  list.value = () => Object.fromEntries(Object.entries(boxes).map(([key, box]) => [key, box.checked]));
  return list;
}

const chosen = (parts) => (Object.values(parts).some(Boolean) ? true : 'Escolha pelo menos uma parte.');
const day = (ms) => new Date(ms).toLocaleDateString('pt-BR', { day: 'numeric', month: 'long' });
const safeName = (text) => text.replace(/[\\/:*?"<>|]+/g, ' ').trim();

/** Exportar: escolhe as partes, depois o arquivo. */
export async function exportState(summary) {
  const picker = partsPicker(summary);
  const ok = await dialogs.modal({
    title: 'Exportar memória e aprendizado',
    body: h('div', null, h('p', { class: 'muted', text: 'Tudo vai para um arquivo só, que você guarda onde quiser.' }), picker),
    width: 540,
    cancelValue: false,
    buttons: [{ label: 'Salvar arquivo', value: true, primary: true, validate: () => chosen(picker.value()) }, { label: 'Cancelar', value: false }],
  });
  if (!ok) return;
  const { path } = await rpc.request('dialog/saveFile', {
    title: 'Exportar memória e aprendizado', defaultName: `${safeName(summary.project)}, ${day(Date.now())}.modbridge-memoria`, filters: FILTERS,
  });
  if (!path) return;
  await rpc.request('state/export', { path, ...picker.value() });
  dialogs.toast(`Arquivo salvo em ${path}`, 'success', 6000);
}

/** Importar: escolhe o arquivo, vê o que há nele, junta ou substitui. Devolve o resumo novo, ou null. */
export async function importState() {
  const { path } = await rpc.request('dialog/pickFile', { title: 'Importar memória e aprendizado', filters: FILTERS });
  if (!path) return null;
  const summary = await rpc.request('state/inspect', { path });
  const picker = partsPicker(summary, { hints: { memory: '', conversations: '', learning: '', options: '' } });
  const explain = h('p', { class: 'muted' });
  const say = (mode) => {
    explain.textContent = `${mode === 'join'
      ? 'Mantém as duas. Se houver dois valores para a mesma coisa, fica o mais recente. O aprendizado não se soma: fica o que tem mais decisões.'
      : 'A atual sai e entra a do arquivo.'} Uma cópia da atual é guardada antes, e dá para desfazer.`;
  };
  const mode = tabs({ options: [['join', 'Juntar'], ['replace', 'Substituir']], value: 'join', label: 'O que fazer com a memória que já existe', onChange: say });
  say('join');
  const ok = await dialogs.modal({
    title: 'Importar memória e aprendizado',
    body: h('div', null,
      h('p', null, h('b', { text: `${summary.project}, ${day(summary.createdAtMs)}` }), summary.origin ? h('span', { class: 'muted', text: `, de ${summary.origin}` }) : null),
      picker, section('O que fazer com a memória que já existe', mode, explain)),
    width: 560,
    cancelValue: false,
    buttons: [{ label: 'Importar', value: true, primary: true, validate: () => chosen(picker.value()) }, { label: 'Cancelar', value: false }],
  });
  if (!ok) return null;
  const result = await rpc.request('state/import', { path, merge: mode.value() === 'join', ...picker.value() });
  dialogs.toast('Memória importada. A anterior ficou guardada.', 'success');
  return result;
}

/** "Substituir o atual": o que levar para o que entra. Devolve as partes, ou null (cancelou). */
export async function askReplacement(current, title, summary) {
  const picker = partsPicker(summary, {
    only: ['memory', 'learning', 'options'],
    hints: { memory: 'Continua lembrando de você', learning: 'Continua lutando como aprendeu', options: 'As que o novo também tiver' },
  });
  const ok = await dialogs.modal({
    title: 'Substituir o projeto atual',
    body: h('div', null,
      h('p', null, h('b', { text: current }), ' passa a ser ', h('b', { text: title }), '. O projeto de hoje fica guardado ao lado, inteiro.'),
      section('O que levar para o novo', picker)),
    width: 540,
    cancelValue: false,
    buttons: [{ label: 'Substituir', value: true, primary: true }, { label: 'Cancelar', value: false }],
  });
  return ok ? picker.value() : null;
}
