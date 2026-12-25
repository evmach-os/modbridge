// Painel "Planos" (embaixo, depois de Aprendizado): o que os agentes estão fazendo em passos (planos híbridos) e o que o
// nível 4 ("Refletir") decidiu — docs/propostas/NIVEL-4-E-PLANOS.md §9.4, RPCs plans/*.
//   Plano ativo — plans/active: um cartão por agente com o objetivo, o pedido (e de quem), os passos (status, tempo,
//                 alternativa usada, motivo da falha), as revisões do nível 4 e "Cancelar plano" (plans/cancel).
//   Reflexões   — plans/reflections {limit} (linha do tempo: gatilho, veredito, motivo, fala, tempo, tokens).
//   Lições      — plans/lessons. Receitas — plans/recipes (JSON abre no editor; código é só leitura).
//   Histórico   — plans/history {limit} (execuções passadas; clique abre os passos).
// Ritmo: plans/active a cada 1 s só com a aba à vista e o projeto rodando; a aba aberta (Reflexões, Lições, Histórico)
// a cada 4 s nas mesmas condições; Receitas ao abrir a aba e quando os arquivos do projeto mudam. Parado, lê uma vez o
// que está gravado. Fora da aba, com o projeto rodando e a janela visível, plans/active a cada 5 s só para o número na
// aba. O desenho fica em plans-views.js; o tempo dos passos rodando anda a cada 1 s sem redesenhar.

import * as rpc from './rpc.js';
import { state, on } from './state.js';
import { icons } from './icons.js';
import { h, clear, errorMessage, rafThrottle, debounce, storageGet, storageSet, samePath, isInside, relativeTo } from './util.js';
import * as dialogs from './dialogs.js';
import * as commands from './commands.js';
import * as editor from './editor.js';
import {
  activeView, reflectionsView, lessonsView, recipesView, historyView, stepsLegend,
  pick, isOpen, planStatus, goalOf, durationText, PLANS_ICON,
} from './plans-views.js';

const ACTIVE_MS = 1000;
const SLOW_MS = 4000;
const BADGE_MS = 5000;
const TICK_MS = 1000;
const HISTORY_LIMIT = 50;
const REFLECTIONS_LIMIT = 100;

const TABS = [
  { id: 'active', label: 'Plano ativo', title: 'O plano de cada agente agora: passos, tempo, alternativas, falhas e as revisões do nível 4' },
  { id: 'reflections', label: 'Reflexões', title: 'Linha do tempo do nível 4: gatilho, veredito, motivo, fala, tempo e tokens' },
  { id: 'lessons', label: 'Lições', title: 'O que o personagem aprendeu refletindo (entra no prompt dos níveis 3 e 4)' },
  { id: 'recipes', label: 'Receitas', title: 'Planos prontos: em JSON (Planos/*.json, editáveis) ou em código (só leitura)' },
  { id: 'history', label: 'Histórico', title: 'Execuções passadas (as últimas 50)' },
];

/** Cada aba e o RPC que a enche. */
const SOURCES = {
  active: { method: 'plans/active', params: () => ({}), keys: ['runs', 'plans', 'active'] },
  reflections: { method: 'plans/reflections', params: () => ({ limit: REFLECTIONS_LIMIT }), keys: ['reflections', 'items'] },
  lessons: { method: 'plans/lessons', params: () => ({}), keys: ['lessons', 'items'] },
  recipes: { method: 'plans/recipes', params: () => ({}), keys: ['recipes', 'items'] },
  history: { method: 'plans/history', params: () => ({ limit: HISTORY_LIMIT }), keys: ['history', 'runs', 'items'] },
};

export { PLANS_ICON };

let hooks = { isActive: () => false, show: () => {}, setCount: () => {} };
let ui = null;
let tab = TABS.some((t) => t.id === storageGet('mb.plansTab', 'active')) ? storageGet('mb.plansTab', 'active') : 'active';
let projectDir = null;
/** Esta versão do Studio não tem os métodos plans/* (methodNotFound em plans/active). */
let unsupported = false;
let data = emptyData();
/** Pedidos em andamento (um de cada tipo por vez, sem empilhar). */
const inflight = new Set();
/** Execuções abertas no Histórico. */
const expanded = new Set();
/** Planos sendo cancelados (runId). */
const cancelling = new Set();
let frameSig = null;
let infoSig = '';
let headSig = '';
let bodySig = '';
/** Botão do mouse apertado dentro do conteúdo: o redesenho espera (senão o clique se perde no elemento trocado). */
let pointerDown = false;
let pendingBody = false;

function emptyData() {
  const d = { errors: {}, ver: {}, raw: {} };
  for (const key of Object.keys(SOURCES)) {
    d[key] = [];
    d[`${key}Loaded`] = false;
    d.ver[key] = 0;
  }

  return d;
}

/**
 * Monta o painel. panelHooks: {isActive(), show(), setCount(count, kind)} (do panels.js).
 * @returns {{el: HTMLElement, tools: HTMLElement, onShow: () => void}}
 */
export function buildPlansPanel(panelHooks) {
  hooks = { ...hooks, ...panelHooks };

  const info = h('div', { class: 'lr-info pl-info', hidden: true });
  const tabsEl = h('div', { class: 'lr-tabs', attrs: { role: 'tablist', 'aria-label': 'Abas dos planos' } });
  const head = h('div', { class: 'lr-head pl-head' }, tabsEl);
  const tabTools = h('div', { class: 'lr-tab-tools', hidden: true });
  const body = h('div', { class: 'lr-body pl-body', attrs: { role: 'tabpanel' } });
  const nowBar = h('div', { class: 'pl-now', hidden: true, attrs: { 'aria-live': 'polite' } });
  const main = h('div', { class: 'pl-main', hidden: true }, nowBar, head, tabTools, body);
  const empty = h('div', { class: 'lr-empty-host' });
  const el = h('div', { class: 'panel-view plans-panel' }, info, main, empty);

  const status = h('span', { class: 'muted events-status' });
  const refreshBtn = h('button', { type: 'button', class: 'icon-btn', title: 'Atualizar os planos', html: icons.refresh, onclick: () => reloadAll() });
  const tools = h('div', { class: 'tools' }, status, refreshBtn);

  ui = { el, info, tabsEl, tabTools, body, main, empty, status, nowBar };
  projectDir = state.project ? state.project.directory : null;
  buildTabTools();

  body.addEventListener('pointerdown', () => {
    pointerDown = true;
  });
  const release = () => {
    if (!pointerDown) return;
    pointerDown = false;
    // Depois do click (que vem logo após o pointerup).
    setTimeout(() => {
      if (pendingBody) renderAll();
    }, 0);
  };
  window.addEventListener('pointerup', release, true);
  window.addEventListener('pointercancel', release, true);
  window.addEventListener('blur', release);

  const reloadSoon = debounce(() => {
    if (visible()) reloadAll();
    else load('active'); // o número na aba (zera quando o projeto para)
  }, 400);
  on('project', (projectInfo) => {
    const dir = projectInfo ? projectInfo.directory : null;
    if (!sameDir(dir, projectDir)) {
      projectDir = dir;
      unsupported = false;
      data = emptyData();
      expanded.clear();
      cancelling.clear();
      resetSigs();
      updateBadge();
      renderAll();
    }

    // Mesmo projeto com a árvore mudada (ex.: uma receita JSON salva) também relê a aba à vista.
    reloadSoon();
  });
  on('run', reloadSoon);
  on('runtime', reloadSoon);

  setInterval(() => {
    if (visible() && tab === 'active' && projectRunning()) load('active');
  }, ACTIVE_MS);
  setInterval(() => {
    if (visible() && projectRunning() && (tab === 'reflections' || tab === 'lessons' || tab === 'history')) load(tab);
  }, SLOW_MS);
  setInterval(() => {
    if (!document.hidden && projectRunning() && !(visible() && tab === 'active')) load('active');
  }, BADGE_MS);
  setInterval(tickTimes, TICK_MS);
  setInterval(() => {
    if (visible()) loadNow();
  }, ACTIVE_MS);

  renderAll();
  return { el, tools, onShow };
}

function onShow() {
  reloadAll();
  loadNow();
}

// ---------------------------------------------------------------- "Agora" (o que o personagem faz, por quê e o próximo passo)

let nowSig = '';
let nowBusy = false;

async function loadNow() {
  if (nowBusy) return;
  let now = null;
  if (projectRunning()) {
    try {
      now = await rpc.request('plans/now', {});
    } catch {
      return; // Studio antigo ou projeto parando: fica o que estava
    }
  }

  renderNow(now);
}

function renderNow(now) {
  if (!ui) return;
  const sig = JSON.stringify(now);
  if (sig === nowSig) return;
  nowSig = sig;
  clear(ui.nowBar);
  ui.nowBar.hidden = !now;
  if (!now) return;
  ui.nowBar.append(
    h('strong', { text: 'Agora: ' }),
    h('span', { text: now.what }),
    now.why ? h('span', { class: 'muted', text: ` porque ${now.why}` }) : '',
    now.next ? h('span', { class: 'muted', text: ` · depois: ${now.next}` }) : '',
    h('span', { class: 'pl-now-controls' }, ...Object.entries(now.controls || {}).map(([label, action]) =>
      h('button', { type: 'button', class: 'btn small', text: label, onclick: () => controlNow(action) }))));
}

async function controlNow(action) {
  if (nowBusy) return;
  nowBusy = true;
  try {
    const result = await rpc.request('plans/control', { action });
    if (result && result.ok === false) dialogs.toast(result.message, 'error', 5000);
  } catch (error) {
    dialogs.toast(rpcError(error, 'plans/control'), 'error', 6000);
  } finally {
    nowBusy = false;
  }

  await loadNow();
}

// ---------------------------------------------------------------- estado

function visible() {
  return !!ui && hooks.isActive() && !document.hidden;
}

function sameDir(a, b) {
  return (!a && !b) || samePath(a, b);
}

/** O projeto aberto está rodando (F5 ou projeto ativo em segundo plano). */
function projectRunning() {
  const p = state.project;
  if (!p) return false;
  const run = state.run || {};
  if (run.state === 'running' && (!run.projectDirectory || samePath(run.projectDirectory, p.directory))) return true;
  const rt = state.runtime;
  return !!rt && rt.agentState === 'running' && (!rt.activeProject || samePath(rt.activeProject, p.directory));
}

function resetSigs() {
  frameSig = null;
  infoSig = '';
  headSig = '';
  bodySig = '';
  pendingBody = false;
  if (ui) ui.body.scrollTop = 0;
}

function setTab(id) {
  if (id === tab) return;
  tab = id;
  storageSet('mb.plansTab', id);
  bodySig = '';
  headSig = '';
  pendingBody = false;
  if (ui) ui.body.scrollTop = 0;
  buildTabTools();
  renderAll();
  load(id);
}

/** Planos abertos agora (rodando ou esperando resposta) → número na aba do painel. */
function updateBadge() {
  const open = data.active.filter(isOpen);
  const waiting = open.some((r) => planStatus(pick(r, 'status')) === 'waitinganswer');
  hooks.setCount(open.length, waiting ? 'warning' : '');
}

// ---------------------------------------------------------------- leitura

async function reloadAll() {
  if (!state.project) {
    renderAll();
    return;
  }

  await load('active');
  if (tab !== 'active') load(tab);
}

function toList(result, keys) {
  if (Array.isArray(result)) return result;
  if (result && typeof result === 'object') {
    for (const key of keys) {
      if (Array.isArray(result[key])) return result[key];
    }
  }

  return [];
}

/** Mensagem de erro de um RPC plans/* (método que esta versão do Studio ainda não tem = frase própria). */
function rpcError(error, method) {
  if (error && error.code === 'methodNotFound') {
    return `Este Studio ainda não tem "${method}" (planos). Atualize o ModBridge.`;
  }

  return errorMessage(error);
}

async function load(key) {
  const source = SOURCES[key];
  if (!source || !state.project || inflight.has(key)) return;
  if (unsupported && key !== 'active') return;
  inflight.add(key);
  const dir = projectDir;
  try {
    const result = await rpc.request(source.method, source.params());
    if (!sameDir(dir, projectDir)) return;
    const list = toList(result, source.keys);
    const raw = JSON.stringify(list);
    if (data.raw[key] !== raw) {
      data.raw[key] = raw;
      data[key] = list;
      data.ver[key]++;
    }

    delete data.errors[key];
    if (key === 'active') unsupported = false;
  } catch (error) {
    if (!sameDir(dir, projectDir)) return;
    if (key === 'active' && error && error.code === 'methodNotFound') unsupported = true;
    // Parado, plans/active pode responder "não está rodando": não é erro para mostrar (o painel já diz "Parado").
    if (key === 'active' && !unsupported && !projectRunning()) {
      delete data.errors[key];
      if (data.active.length) {
        data.active = [];
        data.raw.active = '[]';
        data.ver.active++;
      }
    } else {
      data.errors[key] = rpcError(error, source.method);
    }
  } finally {
    inflight.delete(key);
  }

  data[`${key}Loaded`] = true;
  if (key === 'active') updateBadge();
  renderAll();
}

// ---------------------------------------------------------------- ações

async function cancelPlan(run) {
  const runId = String(pick(run, 'runId', 'id') ?? '');
  if (!runId || cancelling.has(runId)) return;
  const agent = String(pick(run, 'agent', 'agente') ?? '');
  const goal = goalOf(run);
  const ok = await dialogs.confirmDialog({
    title: 'Cancelar plano',
    message: `Cancelar ${goal ? `"${goal}"` : 'o plano'}${agent ? ` de ${agent}` : ''}? O passo atual para e o plano termina como cancelado.`,
    okLabel: 'Cancelar plano',
    cancelLabel: 'Voltar',
    danger: true,
  });
  if (!ok) return;
  cancelling.add(runId);
  bodySig = '';
  renderAll();
  try {
    const result = await rpc.request('plans/cancel', { runId });
    if (result === false || (result && result.ok === false)) {
      throw new Error((result && (result.error || result.message)) || 'O plano já tinha terminado.');
    }

    dialogs.toast(`Plano cancelado${agent ? ` (${agent})` : ''}.`, 'success', 3000);
  } catch (error) {
    dialogs.toast(rpcError(error, 'plans/cancel'), 'error', 6000);
  } finally {
    cancelling.delete(runId);
    bodySig = '';
  }

  await load('active');
}

function openRecipe(path) {
  editor.openFile(path);
}

function toggleHistory(key) {
  if (expanded.has(key)) expanded.delete(key);
  else expanded.add(key);
  renderAll();
}

// ---------------------------------------------------------------- desenho

const renderAll = rafThrottle(() => {
  if (!ui) return;
  renderFrame();
  renderInfo();
  renderHead();
  renderBody();
  renderStatus();
});

function emptyKind() {
  if (!state.project) return 'noproject';
  if (unsupported) return 'unsupported';
  return null;
}

function renderFrame() {
  const kind = emptyKind();
  ui.main.hidden = !!kind;
  ui.empty.hidden = !kind;
  const sig = kind || '';
  if (sig === frameSig) return;
  frameSig = sig;
  clear(ui.empty);
  if (kind) ui.empty.appendChild(emptyView(kind));
}

function emptyView(kind) {
  if (kind === 'noproject') {
    return h('div', { class: 'lr-empty' },
      h('div', { class: 'lr-empty-title' }, h('span', { class: 'lr-empty-icon pl-empty-icon', html: PLANS_ICON }), h('span', { text: 'Nenhum projeto aberto' })),
      h('p', { text: 'Abra um projeto para ver os planos dos agentes: o que estão fazendo passo a passo, o que o nível 4 decidiu e as receitas prontas.' }));
  }

  return h('div', { class: 'lr-empty' },
    h('div', { class: 'lr-empty-title', text: 'Os planos ainda não estão neste Studio' }),
    h('p', { text: 'Esta versão do Studio não responde aos métodos do painel Planos (plans/*). Atualize o ModBridge.' }));
}

function renderInfo() {
  if (ui.main.hidden) {
    ui.info.hidden = true;
    return;
  }

  ui.info.hidden = false;
  const running = projectRunning();
  const sig = JSON.stringify([running, state.run ? state.run.state : '']);
  if (sig === infoSig) return;
  infoSig = sig;
  clear(ui.info);
  if (running) {
    ui.info.append(
      h('span', { class: 'lr-live' }, h('span', { class: 'lr-dot on' }), h('span', { text: 'Ao vivo' })),
      h('span', { class: 'muted', text: 'O projeto está rodando: o plano ativo a cada 1 s e as outras abas a cada 4 s (só com o painel à vista).' }));
  } else {
    ui.info.append(
      h('span', { class: 'lr-offline', text: 'Parado.' }),
      h('span', { class: 'muted', text: 'Rode o projeto para ver os planos ao vivo. Histórico, reflexões, lições e receitas mostram o que está gravado.' }),
      state.run && state.run.state === 'stopped'
        ? h('button', { type: 'button', class: 'link-btn small', text: 'Executar (F5)', onclick: () => commands.run() })
        : null);
  }
}

function renderHead() {
  if (ui.main.hidden) return;
  const openCount = data.active.filter(isOpen).length;
  const sig = JSON.stringify([tab, openCount]);
  if (sig === headSig) return;
  headSig = sig;
  clear(ui.tabsEl);
  for (const t of TABS) {
    const active = t.id === tab;
    const badge = t.id === 'active' && openCount ? h('span', { class: 'panel-count pl-tab-count', text: String(openCount) }) : null;
    ui.tabsEl.appendChild(h('button', {
      type: 'button',
      class: `lr-tab${active ? ' active' : ''}`,
      text: t.label,
      title: t.title,
      attrs: { role: 'tab', 'aria-selected': active ? 'true' : 'false' },
      onclick: () => setTab(t.id),
    }, badge));
  }
}

/** Faixa de dicas da aba (refeita só ao trocar de aba). */
function buildTabTools() {
  if (!ui) return;
  clear(ui.tabTools);
  const tools = [];
  if (tab === 'active') {
    tools.push(stepsLegend(), h('span', { class: 'muted', text: 'Passe o mouse num passo para ver as condições e as alternativas.' }));
  } else if (tab === 'reflections') {
    tools.push(h('span', { class: 'muted', text: 'Mais novas primeiro. O nível 4 confere o plano 5 s depois da ordem, quando um passo para (~15 s) ou falha, a cada ~60 s numa tarefa longa e depois de cada luta.' }));
  } else if (tab === 'lessons') {
    tools.push(h('span', { class: 'muted', text: 'Memória global do personagem (tipo "licao", até 30; as mais velhas saem). Entram no prompt dos níveis 3 e 4.' }));
  } else if (tab === 'recipes') {
    tools.push(h('span', { class: 'muted', text: 'JSON em Planos/*.json (editáveis no editor) e código C# (só leitura). Uma JSON com o mesmo nome vence a de código; as JSON de um nativo são só leitura (editar = "Tornar seu").' }));
  } else if (tab === 'history') {
    tools.push(h('span', { class: 'muted', text: `As últimas ${HISTORY_LIMIT} execuções (.state/planos/historico.jsonl), mais novas primeiro. Clique numa para ver os passos e as revisões.` }));
  }

  ui.tabTools.append(...tools);
  ui.tabTools.hidden = !tools.length;
}

function relativePath(path) {
  const p = state.project;
  if (!p) return path;
  if (p.native && p.native.directory && isInside(p.native.directory, path)) return `${p.native.title || 'nativo'}: ${relativeTo(p.native.directory, path)}`;
  return relativeTo(p.directory, path);
}

function isNativePath(path) {
  const native = state.project && state.project.native;
  return !!(native && native.directory && isInside(native.directory, path));
}

/** Aba Plano ativo sem planos: parado, carregando ou rodando sem plano. */
function activeEmpty(running) {
  if (!running) {
    return h('div', { class: 'lr-empty' },
      h('div', { class: 'lr-empty-title' }, h('span', { class: 'lr-empty-icon pl-empty-icon', html: PLANS_ICON }), h('span', { text: 'Parado' })),
      h('p', { text: 'Rode o projeto (F5) e peça uma tarefa ao parceiro: o plano dele aparece aqui, passo a passo, ao vivo.' }),
      h('div', { class: 'row wrap' },
        h('button', { type: 'button', class: 'btn small primary', text: 'Executar (F5)', onclick: () => commands.run() }),
        h('button', { type: 'button', class: 'btn small', text: 'Ver o histórico', onclick: () => setTab('history') }),
        h('button', { type: 'button', class: 'btn small', text: 'Ver as receitas', onclick: () => setTab('recipes') })));
  }

  if (!data.activeLoaded) return h('div', { class: 'empty', text: 'Carregando…' });
  return h('div', { class: 'lr-empty' },
    h('div', { class: 'lr-empty-title' }, h('span', { class: 'lr-empty-icon pl-empty-icon', html: PLANS_ICON }), h('span', { text: 'Nenhum plano agora' })),
    h('p', { text: 'Peça uma tarefa ao parceiro; o plano aparece aqui.' }),
    h('p', { class: 'small', text: 'Ex.: "pega 3 de ferro pra mim" vira um plano (de uma receita pronta ou composto pela IA). Cada passo mostra o status e o tempo; o nível 4 confere se está dando certo e pode ajustar o caminho.' }));
}

function bodyView() {
  const error = data.errors[tab] || '';
  switch (tab) {
    case 'active': {
      const running = projectRunning();
      const busy = [...cancelling];
      return {
        sig: JSON.stringify(['active', data.ver.active, data.activeLoaded, running, busy, error]),
        build: () => (data.active.length
          ? activeView(data.active, { now: Date.now(), onCancel: cancelPlan, cancelling })
          : activeEmpty(running)),
      };
    }

    case 'reflections':
      return {
        sig: JSON.stringify(['reflections', data.ver.reflections, data.reflectionsLoaded, error]),
        build: () => (data.reflections.length || !error ? reflectionsView(data.reflections, { loaded: data.reflectionsLoaded }) : null),
      };
    case 'lessons':
      return {
        sig: JSON.stringify(['lessons', data.ver.lessons, data.lessonsLoaded, error]),
        build: () => (data.lessons.length || !error ? lessonsView(data.lessons, { loaded: data.lessonsLoaded }) : null),
      };
    case 'recipes':
      return {
        sig: JSON.stringify(['recipes', data.ver.recipes, data.recipesLoaded, error, state.project && state.project.native ? state.project.native.directory : '']),
        build: () => (data.recipes.length || !error
          ? recipesView(data.recipes, { loaded: data.recipesLoaded, onOpen: openRecipe, relative: relativePath, isNative: isNativePath })
          : null),
      };
    case 'history':
      return {
        sig: JSON.stringify(['history', data.ver.history, data.historyLoaded, [...expanded], error]),
        build: () => (data.history.length || !error
          ? historyView(data.history, { loaded: data.historyLoaded, expanded, onToggle: toggleHistory })
          : null),
      };
    default:
      return { sig: '', build: () => null };
  }
}

function renderBody() {
  if (ui.main.hidden) return;
  if (pointerDown) {
    pendingBody = true;
    return;
  }

  pendingBody = false;
  const view = bodyView();
  if (view.sig === bodySig) return;
  bodySig = view.sig;

  const body = ui.body;
  const scroll = body.scrollTop;
  const active = document.activeElement;
  const focusKey = active && body.contains(active) && active.dataset ? active.dataset.fk || null : null;
  // <details> abertos (passos antes de uma revisão) continuam abertos depois de redesenhar.
  const openDetails = new Set([...body.querySelectorAll('details[open]')].map((d) => d.closest('[data-run]')?.dataset.run || ''));

  clear(body);
  const error = data.errors[tab];
  if (error) body.appendChild(h('div', { class: 'error-text small lr-error', text: error }));
  const content = view.build();
  if (content) body.appendChild(content);
  for (const details of body.querySelectorAll('details')) {
    const run = details.closest('[data-run]');
    if (run && openDetails.has(run.dataset.run)) details.open = true;
  }

  body.scrollTop = scroll;
  if (focusKey) {
    const again = [...body.querySelectorAll('[data-fk]')].find((x) => x.dataset.fk === focusKey);
    if (again) again.focus();
  }
}

/** O tempo dos passos rodando anda sozinho (sem redesenhar a aba). */
function tickTimes() {
  if (!visible() || tab !== 'active') return;
  const now = Date.now();
  for (const el of ui.body.querySelectorAll('[data-since]')) {
    const since = Number(el.dataset.since);
    if (Number.isFinite(since)) {
      const text = durationText(now - since);
      if (el.textContent !== text) el.textContent = text;
    }
  }
}

function renderStatus() {
  const open = data.active.filter(isOpen).length;
  const text = !state.project || unsupported
    ? ''
    : `${open === 1 ? '1 plano ativo' : `${open} planos ativos`}${projectRunning() ? ' · ao vivo' : ''}`;
  if (ui.status.textContent !== text) ui.status.textContent = text;
}
