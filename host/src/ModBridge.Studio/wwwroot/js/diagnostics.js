// Diagnóstico com 1 clique: confere tudo, conserta o que é seguro e salva um relatório sem dados pessoais (com prévia).

import * as rpc from './rpc.js';
import * as commands from './commands.js';
import { toast } from './dialogs.js';
import { h, clear, errorMessage } from './util.js';
import { setRow, section, more } from './ui.js';
import { logDetailRow } from './log-detail.js';

const LEVEL = { ok: 'Certo', info: 'Não usado', warning: 'Atenção', error: 'Problema' };
/** A prévia mostra só o fim de um registro grande: o arquivo salvo leva tudo. */
const PREVIEW = 200_000;
const SCREENS = { 'open:games': () => commands.openGames(), 'open:ai': () => commands.openAi(), 'open:audio': () => commands.openAudio() };

export async function openDiagnosticsPage(page) {
  const body = h('div', { class: 'diag', attrs: { 'aria-live': 'polite' } });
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
      body.append(h('p', { class: 'error-text', text: `Não foi possível conferir: ${errorMessage(error)}` }));
    }
  };

  const render = (items) => {
    clear(body);
    const bad = items.filter((i) => i.level === 'error').length;
    const warn = items.filter((i) => i.level === 'warning').length;
    body.append(h('p', { class: 'diag-summary', text: bad || warn
      ? [bad ? `${bad} ${bad === 1 ? 'problema' : 'problemas'}` : '', warn ? `${warn} ${warn === 1 ? 'ponto' : 'pontos'} de atenção` : ''].filter(Boolean).join(' e ')
      : 'Tudo certo.' }));
    for (const group of [...new Set(items.map((i) => i.group))]) {
      body.append(section(group, ...items.filter((i) => i.group === group).map(row)));
    }

    body.append(section('Registro', logDetailRow()));

    body.append(h('div', { class: 'sec' }, more(`Ver o que vai no relatório (${files.length} arquivos)`,
      h('p', { class: 'muted', text: 'Nome de usuário, pastas, IPs, chaves, convites e linhas com possível conversa já foram retirados. O arquivo fica no seu computador: nada é enviado.' }),
      ...files.map((f) => h('details', { class: 'more' }, h('summary', { text: f.name }), h('pre', { text: f.text.length > PREVIEW ? `(só o fim; o arquivo salvo leva tudo)\n${f.text.slice(-PREVIEW)}` : f.text }))))));
  };

  const row = (item) => {
    const button = item.fix ? h('button', { type: 'button', class: 'btn', text: item.fixLabel, onclick: async () => {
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
    } }) : null;
    return setRow(h('span', { class: `diag-title diag-${item.level}` }, h('span', { class: 'diag-dot', attrs: { role: 'img', 'aria-label': LEVEL[item.level] } }), item.title), item.text, button);
  };

  const save = async () => {
    try {
      const saved = await rpc.request('diagnostics/save');
      if (saved.path) toast('Relatório salvo.', 'success');
    } catch (error) {
      toast(errorMessage(error), 'error');
    }
  };
  run();
  await page.show({
    title: 'Diagnóstico',
    actions: [h('button', { type: 'button', class: 'btn', text: 'Conferir de novo', onclick: run }), h('button', { type: 'button', class: 'btn', text: 'Salvar relatório', onclick: save })],
    body,
  });
}
