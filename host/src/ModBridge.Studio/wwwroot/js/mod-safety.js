// O aviso antes de rodar um mod: mostra o código que mexe no computador (arquivos, rede, processos, registro) e só roda com o
// aceite. Quem recusa é o .NET (código "safety" em run/start, mod/rehearse e mod/play); aqui fica a tela.

import * as rpc from './rpc.js';
import { h, basename } from './util.js';
import * as dialogs from './dialogs.js';
import * as project from './project.js';

const CATEGORIES = {
  arquivos: ['Arquivos', 'lê, grava ou apaga arquivos do computador'],
  rede: ['Rede', 'se conecta à internet ou a outros programas'],
  processos: ['Processos', 'abre ou fecha programas'],
  registro: ['Registro do Windows', 'lê ou muda configurações do Windows'],
  'codigo-nativo': ['Código nativo', 'chama partes do sistema que escapam das proteções do .NET'],
  'codigo-dinamico': ['Código montado na hora', 'carrega ou chama código que não aparece aqui'],
};

/**
 * Roda a ação; se o .NET pedir o aceite, mostra o aviso e tenta de novo. Devolve o resultado, ou nulo se o usuário não aceitou.
 * Também resolve o "active" (o mod é o projeto ativo): oferece tirá-lo.
 */
export async function withConsent(action) {
  for (let attempt = 0; attempt < 3; attempt++) {
    try {
      return await action();
    } catch (error) {
      if (error.code === 'safety') {
        if (!(await askSafety())) return null;
      } else if (error.code === 'active') {
        const ok = await dialogs.confirmDialog({ title: 'Este mod é o projeto ativo', message: error.message, okLabel: 'Tirar de projeto ativo' });
        if (!ok || !(await project.setActiveProject(null))) return null;
      } else {
        throw error;
      }
    }
  }

  return null;
}

async function askSafety() {
  const report = await rpc.request('mod/safety');
  if (!report.findings.length) return true;
  const groups = new Map();
  for (const finding of report.findings) {
    if (!groups.has(finding.category)) groups.set(finding.category, []);
    groups.get(finding.category).push(finding);
  }

  const body = h('div', { class: 'md-safety' },
    h('p', { class: 'modal-message', text: 'Este mod mexe no computador, fora do jogo.' }),
    h('p', { class: 'modal-detail', text: 'Um mod é um programa com as suas permissões, também no ensaio. Rode só se estas linhas fazem sentido para o que você pediu.' }),
    [...groups].map(([category, items]) => {
      const [title, what] = CATEGORIES[category] || [category, ''];
      return h('section', null,
        h('h4', { text: title }),
        h('p', { class: 'muted', text: `O código ${what}:` }),
        h('ul', null, items.map((f) => h('li', { title: f.file },
          h('span', { class: 'muted', text: `${basename(f.file)}, linha ${f.line}` }),
          h('code', { text: f.code })))));
    }));
  const ok = await dialogs.modal({
    title: 'Conferir antes de rodar',
    body,
    width: 640,
    cancelValue: false,
    buttons: [
      { label: 'Não rodar', value: false, primary: true },
      { label: 'Li e quero rodar', value: true, danger: true },
    ],
  });
  if (!ok) return false;
  await rpc.request('mod/accept', { signature: report.signature });
  return true;
}
