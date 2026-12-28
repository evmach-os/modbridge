// Tela Memória, nos dois modos: o que os personagens do projeto aberto lembram (memory/*, ctx.Memory) e aprenderam
// (learning/list), com exportar, importar e desfazer (state/*). Com o projeto rodando, mostra ao vivo; apagar um item vale na
// hora. Dá para voltar atrás de importar, substituir e apagar tudo.

import * as rpc from './rpc.js';
import { state, on } from './state.js';
import { icons } from './icons.js';
import { h, clear, errorMessage, plural, debounce } from './util.js';
import { section, setRow } from './ui.js';
import * as dialogs from './dialogs.js';
import * as commands from './commands.js';
import { go } from './pages.js';
import { exportState, importState } from './state-transfer.js';

const REFRESH_MS = 3000;
const EPISODES = 30;

const same = (a, b) => !!a && !!b && a.world === b.world && a.name === b.name;

function when(ms) {
  if (!ms) return '';
  const date = new Date(Number(ms));
  const today = new Date();
  const time = date.toLocaleTimeString('pt-BR', { hour: '2-digit', minute: '2-digit' });
  if (date.toDateString() === today.toDateString()) return `hoje ${time}`;
  return `${date.toLocaleDateString('pt-BR', { day: '2-digit', month: '2-digit', year: date.getFullYear() === today.getFullYear() ? undefined : 'numeric' })} ${time}`;
}

const factText = (value) => (typeof value === 'string' ? value : value && typeof value === 'object' && ['x', 'y', 'z'].every((k) => typeof value[k] === 'number')
  ? `${Math.round(value.x)}, ${Math.round(value.y)}, ${Math.round(value.z)}` : JSON.stringify(value));

function affinity(value) {
  const v = Number(value) || 0;
  return v >= 0.6 ? 'amizade' : v >= 0.15 ? 'simpatia' : v <= -0.6 ? 'inimizade' : v <= -0.15 ? 'antipatia' : 'neutro';
}

export async function openMemoryPage(page) {
  const root = h('div', { class: 'memory-page' });
  let summary = null;
  let list = null;
  let reflexes = [];
  let selected = null;
  let detail = null;
  let error = '';
  let episodesShown = EPISODES;
  let signature = '';

  /** Roda uma ação e mostra o erro dela; relê no fim. */
  const act = async (work) => {
    try {
      await work();
    } catch (e) {
      dialogs.toast(errorMessage(e), 'error', 8000);
    }

    await load();
  };

  const load = async () => {
    if (!state.project) {
      render();
      return;
    }

    try {
      const [s, l, r] = await Promise.all([rpc.request('state/summary'), rpc.request('memory/list'), rpc.request('learning/list').catch(() => [])]);
      summary = s;
      list = l;
      reflexes = (Array.isArray(r) ? r : (r && r.reflexes) || []).filter((x) => x.decisions > 0);
      const memories = list.memories || [];
      selected = memories.find((m) => same(m, selected)) || memories.find((m) => !m.isGlobal) || memories[0] || null;
      detail = selected ? await rpc.request('memory/get', { world: selected.world, name: selected.name }) : null;
      error = '';
    } catch (e) {
      error = errorMessage(e);
    }

    if (page.active) render();
  };

  const remove = (title, method, params) => h('button', {
    type: 'button', class: 'icon-btn', title, html: icons.trash,
    onclick: () => act(() => rpc.request(method, { world: selected.world, name: selected.name, ...params })),
  });

  const character = () => {
    const memories = list.memories || [];
    const pick = memories.length > 1
      ? h('select', { class: 'input', attrs: { 'aria-label': 'De quem e de onde' }, onchange: (event) => { selected = memories[event.target.selectedIndex]; episodesShown = EPISODES; load(); } },
        memories.map((m) => h('option', { text: `${m.name}: ${m.isGlobal ? 'em todos os mundos' : m.world}`, selected: same(m, selected) })))
      : null;
    if (!detail) return [pick];
    const { facts = [], relationships = [], episodes = [] } = detail;
    const table = (rows) => h('div', { class: 'mem-table' }, rows);
    return [
      h('div', { class: 'acts mem-pick' }, pick || h('b', { text: `${selected.name}: ${selected.isGlobal ? 'em todos os mundos' : selected.world}` }),
        h('button', { type: 'button', class: 'btn', text: 'Apagar tudo', onclick: clearAll })),
      detail.summary ? section('Resumo', h('p', { class: 'mem-summary', text: detail.summary })) : null,
      facts.length ? section('O que sabe', table(facts.map((f) => h('div', { class: 'mem-row' },
        h('b', { text: f.key }), h('span', { text: factText(f.value) }), remove(`Apagar "${f.key}"`, 'memory/deleteFact', { key: f.key }))))) : null,
      relationships.length ? section('Pessoas', table(relationships.map((r) => h('div', { class: 'mem-row' },
        h('b', { text: r.who }),
        h('span', { text: [affinity(r.affinity), plural(r.meetings || 0, 'encontro'), (r.notes || []).slice(-1)[0]].filter(Boolean).join(', ') }),
        remove(`Apagar a relação com "${r.who}"`, 'memory/deleteRelationship', { who: r.who }))))) : null,
      episodes.length ? section('Lembranças', table(episodes.slice(0, episodesShown).map((e) => h('div', { class: 'mem-row' },
        h('span', { class: 'muted', text: when(e.time) }), h('span', { text: e.text }), remove('Apagar esta lembrança', 'memory/deleteEpisode', { id: e.id })))),
      episodes.length > episodesShown ? h('button', { type: 'button', class: 'link-btn', text: `Ver mais (${episodes.length - episodesShown})`, onclick: () => { episodesShown += 200; render(true); } }) : null) : null,
    ];
  };

  const clearAll = async () => {
    const where = selected.isGlobal ? 'em todos os mundos' : `em ${selected.world}`;
    if (!(await dialogs.confirmDialog({
      title: 'Apagar a memória', message: `Apagar tudo o que ${selected.name} lembra ${where}? Uma cópia fica guardada, e dá para desfazer.`, okLabel: 'Apagar', danger: true,
    }))) return;
    await act(() => rpc.request('memory/clear', { world: selected.world, name: selected.name }));
  };

  const undo = () => act(async () => {
    await rpc.request('state/undo');
    dialogs.toast('A memória voltou ao que era.', 'success');
  });

  const render = (force = false) => {
    const p = state.project;
    exportButton.disabled = !p || !summary || !(summary.memories + summary.conversations + summary.decisions + summary.options);
    importButton.disabled = !p;
    const next = JSON.stringify([p && p.directory, summary, list, reflexes, selected, detail, error]);
    if (!force && next === signature) return;
    signature = next;
    clear(root);
    if (!p) {
      const jogar = state.mode === 'jogar';
      root.append(h('p', { class: 'muted', text: 'A memória é de cada mod. Escolha um para ver a dele.' }),
        h('div', { class: 'acts' }, h('button', { type: 'button', class: 'btn primary', text: jogar ? 'Ver os meus mods' : 'Abrir um projeto', onclick: () => go(jogar ? 'mods' : 'inicio') })));
      return;
    }

    if (error) root.append(h('p', { class: 'error-text', text: error }));
    if (!list || !summary) {
      if (!error) root.append(h('p', { class: 'muted', text: 'Lendo a memória…' }));
      return;
    }

    if (summary.undoReason) {
      root.append(setRow('Voltar ao que era', `${summary.undoReason}, ${when(summary.undoAtMs)}`, h('button', { type: 'button', class: 'btn', text: 'Desfazer', onclick: undo })));
    }

    if (list.warning) root.append(h('p', { class: 'warn-text', text: list.warning }));
    const empty = !(list.memories || []).length;
    root.append(...(empty
      ? [h('p', { class: 'muted', text: 'Nenhuma lembrança ainda. Elas aparecem depois da primeira vez que vocês jogarem juntos.' })]
      : character()).filter(Boolean));
    if (reflexes.length) {
      root.append(section('Aprendizado', ...reflexes.map((r) => setRow(r.name, r.task && r.task !== r.name ? r.task : '',
        h('span', { class: 'acts' }, h('span', { class: 'muted', text: plural(r.decisions, 'decisão', 'decisões') }),
          state.mode === 'studio' ? h('button', { type: 'button', class: 'btn', text: 'Ver', onclick: () => commands.showLearning() }) : null)))));
    }

    if (list.location) root.append(h('p', { class: 'mem-where' }, h('button', { type: 'button', class: 'link-btn', text: 'Abrir a pasta', title: list.location, onclick: () => commands.openDataFolder('memory') })));
  };

  const importButton = h('button', { type: 'button', class: 'btn', text: 'Importar', onclick: () => act(importState) });
  const exportButton = h('button', { type: 'button', class: 'btn primary', text: 'Exportar', onclick: () => act(() => exportState(summary)) });
  render(true);
  load();
  const reload = debounce(load, 400);
  const off = ['project', 'run', 'runtime'].map((event) => on(event, reload));
  const timer = setInterval(() => { if (!document.hidden && list && list.source === 'running') load(); }, REFRESH_MS);
  await page.show({
    title: 'Memória e aprendizado',
    intro: state.project ? `O que "${state.project.name}" lembra e aprendeu. Dá para levar a outro projeto ou computador.` : null,
    actions: [importButton, exportButton],
    body: root,
  });
  clearInterval(timer);
  off.forEach((stop) => stop());
}
