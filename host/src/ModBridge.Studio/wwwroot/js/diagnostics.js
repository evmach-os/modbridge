// Diagnóstico com 1 clique: confere tudo, conserta o que é seguro e salva um relatório sem dados pessoais (com prévia).

import * as rpc from './rpc.js';
import * as commands from './commands.js';
import { modal, toast } from './dialogs.js';
import { h, clear, errorMessage } from './util.js';

const LEVEL = { ok: 'Certo', info: 'Não usado', warning: 'Atenção', error: 'Problema' };
const SCREENS = { 'open:games': () => commands.openGames(), 'open:ai': () => commands.openAi(), 'open:audio': () => commands.openAudio() };

let open = false;

export async function openDiagnosticsDialog() {
  if (open) return;
  open = true;
  const body = h('div', { class: 'form diag', attrs: { 'aria-live': 'polite' } });
  let files = [];

  const run = async () => {
    clear(body);
    body.append(h('p', { class: 'muted', text: 'Conferindo…' }));
    try {
      const result = await rpc.request('diagnostics/run');
      files = result.files;
      render(result.items);
    } catch (error) {
      clear(body);
      body.append(h('p', { class: 'diag-text', text: `Não foi possível conferir: ${errorMessage(error)}` }));
    }
  };

  const render = (items) => {
    clear(body);
    const bad = items.filter((i) => i.level === 'error').length;
    const warn = items.filter((i) => i.level === 'warning').length;
    body.append(h('p', { class: 'diag-summary', text: bad || warn
      ? `${bad} problema(s) e ${warn} ponto(s) de atenção.` : 'Tudo certo.' }));
    for (const group of [...new Set(items.map((i) => i.group))]) {
      body.append(h('h3', { text: group }), h('ul', { class: 'diag-list' }, ...items.filter((i) => i.group === group).map(row)));
    }

    const preview = h('details', { class: 'diag-preview' },
      h('summary', { text: `Ver o que vai no relatório (${files.length} arquivo(s))` }),
      h('p', { class: 'muted', text: 'Nome de usuário, pastas, IPs, chaves, convites e linhas com possível conversa já foram retirados. O arquivo fica no seu computador: nada é enviado.' }),
      ...files.map((f) => h('details', {}, h('summary', { text: f.name }), h('pre', { text: f.text }))));
    body.append(preview);
  };

  const row = (item) => {
    const button = item.fix ? h('button', { type: 'button', class: 'btn small', text: item.fixLabel }) : null;
    if (button) {
      button.addEventListener('click', async () => {
        if (SCREENS[item.fix]) {
          SCREENS[item.fix]();
          return;
        }

        button.disabled = true;
        try {
          const result = await rpc.request('diagnostics/fix', { fix: item.fix });
          toast(result.message, 'info');
          await run();
        } catch (error) {
          toast(errorMessage(error), 'error');
          button.disabled = false;
        }
      });
    }

    return h('li', { class: `diag-item diag-${item.level}` },
      h('span', { class: 'diag-dot', title: LEVEL[item.level], attrs: { role: 'img', 'aria-label': LEVEL[item.level] } }),
      h('div', { class: 'diag-text' }, h('strong', { text: item.title }), h('span', { text: item.text })),
      button);
  };

  run();
  await modal({
    title: 'Diagnóstico',
    body,
    width: 760,
    buttons: [
      { label: 'Conferir de novo', validate: async () => { await run(); return false; } },
      {
        label: 'Salvar relatório…',
        validate: async () => {
          const saved = await rpc.request('diagnostics/save');
          if (saved.path) toast('Relatório salvo.', 'info');
          return false;
        },
      },
      { label: 'Fechar', value: true, primary: true },
    ],
  });
  open = false;
}
