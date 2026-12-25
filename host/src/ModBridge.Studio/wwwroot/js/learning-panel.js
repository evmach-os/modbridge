// Painel "Aprendizado" (embaixo, ao lado de Console/Problemas/Eventos/IA): os reflexos do projeto aberto ([Reflex],
// pasta Reflexos/) e o que cada um aprendeu — docs/propostas/APRENDIZADO-3-NIVEIS.md §4.10, RPCs learning/* (§9.3).
//   Lista — learning/list: nome, tarefa, decisões, recompensa média recente, exploração, selo "treino" e o nível 2
//           (motor disponível? latência, % no prazo, chamadas, último erro).
//   Abas  — Agora (learning/now a cada 0,5 s), Decisões (learning/decisions a cada 2 s + "Carregar mais"), Pesos
//           (learning/weights + /set), Impactos (learning/impacts + /set), Bom senso (learning/priors + /set) e Curva
//           (learning/curve). O desenho fica em learning-views.js e learning-curve.js. Mais Sugestões (do nível 4,
//           learning/suggestions + /accept + /reject, com o número de pendentes na aba): learning-suggestions.js.
//   Ações — modo treino, pontos de restauração, exportar/importar, reprocessar e zerar (learning-actions.js).
// Só consulta sozinho com o painel à vista (e a janela visível); o ao vivo, só com o projeto rodando. Parado, os métodos
// leem o que está gravado e o painel avisa "Rode o projeto para ver ao vivo".

import * as rpc from './rpc.js';
import { state, on } from './state.js';
import { icons } from './icons.js';
import { h, clear, errorMessage, plural, rafThrottle, debounce, storageGet, storageSet, samePath } from './util.js';
import * as dialogs from './dialogs.js';
import * as project from './project.js';
import * as commands from './commands.js';
import {
  nowView, decisionsView, weightsView, impactsView, priorsView, weightsLegend, WEIGHT_SORTS,
  isNum, num, signed, rate, percent, count, tone, idKey, toMs,
} from './learning-views.js';
import { curveView } from './learning-curve.js';
import * as actions from './learning-actions.js';
import * as suggestions from './learning-suggestions.js';

const NOW_MS = 500;
/** Lista dos reflexos e aba Decisões. */
const LIVE_MS = 2000;
const WEIGHTS_MS = 3000;
const CURVE_MS = 15000;
const DECISIONS_PAGE = 100;
/** Decisões guardadas na tela (as mais novas); as mais antigas continuam no histórico gravado. */
const MAX_DECISIONS = 500;
const MAX_REFLEXES = 200;
/** Onde explicar como criar um reflexo (estado vazio). */
const DOC_URL = 'https://github.com/evmach-os/modbridge/blob/main/docs/IA.md#81-dois-c%C3%A9rebros-o-principal-e-o-reativo-reflexos';

const TABS = [
  { id: 'now', label: 'Agora', title: 'Ao vivo: a situação, a nota de cada ação e quem decidiu' },
  { id: 'decisions', label: 'Decisões', title: 'Linha do tempo: cada decisão com as alternativas, as recompensas e o porquê' },
  { id: 'weights', label: 'Pesos', title: 'O que aprendeu: peso de cada característica × ação (clique numa célula para editar ou travar)' },
  { id: 'impacts', label: 'Impactos', title: 'O que é bom ou ruim (as recompensas): valor, janela, meia-vida, ativo' },
  { id: 'priors', label: 'Bom senso', title: 'Pesos iniciais (antes de qualquer experiência) e as regras proibir/emergência' },
  { id: 'curve', label: 'Curva', title: 'Recompensa média e exploração no tempo' },
  { id: 'suggestions', label: 'Sugestões', title: 'Ajustes que o nível 4 sugere depois de cada luta (impactos e bom senso): aceitar ou recusar' },
];

const CURVE_RANGES = [[15, '15 min'], [60, '1 hora'], [240, '4 horas'], [1440, '24 horas']];

let hooks = { isActive: () => false, show: () => {} };
let ui = null;
/** Último learning/list. */
let reflexes = [];
let listLoaded = false;
let listError = '';
/** Esta versão do Studio não tem os métodos learning/* (methodNotFound). */
let unsupported = false;
let stale = true;
let projectDir = null;
let selected = storageGet('mb.learningReflex', null);
let tab = TABS.some((t) => t.id === storageGet('mb.learningTab', 'now')) ? storageGet('mb.learningTab', 'now') : 'now';
let weightsFilter = '';
let weightsSort = WEIGHT_SORTS.some(([id]) => id === storageGet('mb.learningWeightsSort', 'name')) ? storageGet('mb.learningWeightsSort', 'name') : 'name';
let curveMinutes = CURVE_RANGES.some(([m]) => m === storageGet('mb.learningCurveMinutes', 60)) ? storageGet('mb.learningCurveMinutes', 60) : 60;
let curveTable = false;
let trainingBusy = false;
/** Decisões abertas (por id). */
const expanded = new Set();
/** Pedidos em andamento ("chave:reflexo"): um de cada vez, sem empilhar. */
const inflight = new Set();
/** Dados do reflexo escolhido (zerados ao trocar de reflexo). */
let data = emptyData();
/** Decisões novas que entraram no topo desde o último desenho (para não pular a rolagem). */
let prepended = 0;
/** Assinaturas do último desenho de cada parte (redesenha só o que mudou). */
let frameSig = '';
let infoSig = '';
let listSig = '';
let headSig = '';
let bodySig = '';
/** A aba tem um campo em edição: o redesenho espera o foco sair. */
let pendingBody = false;

function emptyData() {
  return {
    now: null,
    nowLoaded: false,
    decisions: [],
    decisionsLoaded: false,
    decisionsEnd: false,
    weights: null,
    impacts: null,
    priors: null,
    curve: null,
    curveLoaded: false,
    errors: {},
    /** Versão de cada parte (sobe só quando o retorno muda) e o último retorno cru, para comparar. */
    ver: { now: 0, decisions: 0, weights: 0, impacts: 0, priors: 0, curve: 0 },
    raw: {},
  };
}

/** O retorno mudou desde a última leitura? (sobe a versão da parte) */
function changed(key, result) {
  const raw = JSON.stringify(result === undefined ? null : result);
  if (data.raw[key] === raw) return false;
  data.raw[key] = raw;
  data.ver[key]++;
  return true;
}

/**
 * Monta o painel. panelHooks: {isActive(), show()} (do panels.js).
 * @returns {{el: HTMLElement, tools: HTMLElement, onShow: () => void}}
 */
export function buildLearningPanel(panelHooks) {
  hooks = { ...hooks, ...panelHooks };

  const info = h('div', { class: 'lr-info', hidden: true });
  const list = h('div', { class: 'lr-list', attrs: { role: 'listbox', 'aria-label': 'Reflexos do projeto' } });
  const tabsEl = h('div', { class: 'lr-tabs', attrs: { role: 'tablist', 'aria-label': 'Abas do reflexo' } });
  const actionsEl = h('div', { class: 'lr-actions' });
  const tabTools = h('div', { class: 'lr-tab-tools', hidden: true });
  const body = h('div', { class: 'lr-body', attrs: { role: 'tabpanel' } });
  const detail = h('div', { class: 'lr-detail' }, h('div', { class: 'lr-head' }, tabsEl, actionsEl), tabTools, body);
  const grid = h('div', { class: 'lr-main', hidden: true }, list, detail);
  const empty = h('div', { class: 'lr-empty-host' });
  const el = h('div', { class: 'panel-view learning-panel' }, info, grid, empty);

  const status = h('span', { class: 'muted events-status' });
  const refreshBtn = h('button', { type: 'button', class: 'icon-btn', title: 'Atualizar o aprendizado', html: icons.refresh, onclick: () => reloadAll() });
  const tools = h('div', { class: 'tools' }, status, refreshBtn);

  ui = { el, info, list, tabsEl, actionsEl, tabTools, body, grid, empty, status };
  projectDir = state.project ? state.project.directory : null;
  buildTabTools();

  // Campo em edição (Impactos, Bom senso): o redesenho que esperou acontece quando o foco sai da aba.
  body.addEventListener('focusout', () => {
    setTimeout(() => {
      if (pendingBody && !editingInBody()) renderAll();
    }, 0);
  });
  if (typeof ResizeObserver === 'function') {
    new ResizeObserver(debounce(() => {
      if (tab === 'curve' && visible()) renderAll();
    }, 120)).observe(body);
  }

  const reloadSoon = debounce(() => {
    if (visible()) reloadAll();
    else stale = true;
  }, 400);
  on('project', (projectInfo) => {
    const dir = projectInfo ? projectInfo.directory : null;
    if (!sameDir(dir, projectDir)) {
      projectDir = dir;
      reflexes = [];
      listLoaded = false;
      listError = '';
      unsupported = false;
      resetReflexData();
      renderAll();
    }

    reloadSoon();
  });
  on('run', reloadSoon);
  on('runtime', reloadSoon);

  setInterval(() => {
    if (visible() && tab === 'now' && isRunning()) loadNow();
  }, NOW_MS);
  setInterval(() => {
    if (!visible() || !(live() || projectRunning())) return;
    loadList();
    if (tab === 'decisions') loadDecisions();
    loadSuggestions(); // o selo da aba (o módulo espera ≥ 4 s entre leituras do mesmo reflexo)
  }, LIVE_MS);
  setInterval(() => {
    if (visible() && live() && tab === 'weights' && !actions.isWeightEditorOpen()) loadWeights();
  }, WEIGHTS_MS);
  setInterval(() => {
    if (visible() && live() && tab === 'curve') loadCurve();
  }, CURVE_MS);

  renderAll();
  return { el, tools, onShow };
}

function onShow() {
  reloadAll();
}

// ---------------------------------------------------------------- estado

function visible() {
  return !!ui && hooks.isActive() && !document.hidden;
}

function sameDir(a, b) {
  return (!a && !b) || samePath(a, b);
}

function current() {
  return reflexes.find((r) => r.name === selected) || null;
}

/** Algum reflexo rodando agora (o projeto aberto está em execução no Studio, F5 ou segundo plano). */
function live() {
  return reflexes.some((r) => r.running);
}

function isRunning() {
  const r = current();
  return !!r && !!r.running;
}

/** O projeto aberto está rodando (F5 ou projeto ativo em segundo plano), mesmo sem reflexo ativo ainda. */
function projectRunning() {
  const p = state.project;
  if (!p) return false;
  const run = state.run || {};
  if (run.state === 'running' && (!run.projectDirectory || samePath(run.projectDirectory, p.directory))) return true;
  const rt = state.runtime;
  return !!rt && rt.agentState === 'running' && (!rt.activeProject || samePath(rt.activeProject, p.directory));
}

function resetReflexData() {
  data = emptyData();
  expanded.clear();
  prepended = 0;
  pendingBody = false;
  actions.closeWeightEditor();
  frameSig = '';
  infoSig = '';
  listSig = '';
  headSig = '';
  bodySig = '';
  if (ui) ui.body.scrollTop = 0;
}

function selectReflex(name, persist = true) {
  if (name === selected) return;
  selected = name;
  if (persist && name) storageSet('mb.learningReflex', name);
  resetReflexData();
  buildTabTools();
  renderAll();
  if (name) loadTab();
}

function setTab(id) {
  if (id === tab) return;
  tab = id;
  storageSet('mb.learningTab', id);
  actions.closeWeightEditor();
  bodySig = '';
  pendingBody = false;
  if (ui) ui.body.scrollTop = 0;
  buildTabTools();
  renderAll();
  loadTab();
}

/** Depois de voltar a um ponto, importar, reprocessar ou zerar: tudo do reflexo muda. */
function afterChange() {
  resetReflexData();
  renderAll();
  reloadAll();
}

// ---------------------------------------------------------------- leitura

async function reloadAll() {
  await loadList();
  if (selected && current()) loadTab();
}

function loadTab() {
  if (!selected || unsupported) return;
  loadSuggestions(tab === 'suggestions');
  switch (tab) {
    case 'now': loadNow(); break;
    case 'decisions': loadDecisions(); break;
    case 'weights': loadWeights(); break;
    case 'impacts': loadImpacts(); break;
    case 'priors': loadPriors(); break;
    case 'curve': loadCurve(); break;
    default: break;
  }
}

async function loadList() {
  if (!state.project) {
    reflexes = [];
    listLoaded = true;
    renderAll();
    return;
  }

  if (inflight.has('list')) return;
  inflight.add('list');
  const dir = projectDir;
  try {
    const result = await rpc.request('learning/list');
    if (!sameDir(dir, projectDir)) return;
    reflexes = Array.isArray(result) ? result : result && Array.isArray(result.reflexes) ? result.reflexes : [];
    listError = '';
    unsupported = false;
  } catch (error) {
    if (!sameDir(dir, projectDir)) return;
    unsupported = !!error && error.code === 'methodNotFound';
    if (unsupported) reflexes = [];
    listError = unsupported ? '' : errorMessage(error);
  } finally {
    inflight.delete('list');
  }

  listLoaded = true;
  stale = false;
  if (!reflexes.some((r) => r.name === selected)) {
    const next = reflexes.length ? reflexes[0].name : null;
    if (next !== null) selectReflex(next);
    else if (selected !== null) selectReflex(null, false);
  }

  renderAll();
}

/** Pedido do reflexo escolhido; ignora a resposta se o reflexo mudou no meio. */
async function fetchInto(key, method, params, apply) {
  const name = selected;
  if (!name || unsupported) return;
  const flight = `${key}:${name}`;
  if (inflight.has(flight)) return;
  inflight.add(flight);
  try {
    const result = await rpc.request(method, { name, ...params });
    if (selected !== name) return;
    apply(result);
    delete data.errors[key];
  } catch (error) {
    if (selected !== name) return;
    data.errors[key] = actions.rpcError(error, method);
  } finally {
    inflight.delete(flight);
  }

  renderAll();
}

function loadNow() {
  return fetchInto('now', 'learning/now', {}, (result) => {
    data.nowLoaded = true;
    if (changed('now', result)) data.now = result || null;
  });
}

function sortDecisions(list) {
  return list
    .map((d, i) => ({ d, i, t: toMs(d.at) }))
    .sort((a, b) => ((b.t ?? -Infinity) - (a.t ?? -Infinity)) || a.i - b.i)
    .map((x) => x.d);
}

/** As mais novas (uma página): junta com as já carregadas (as recompensas chegam depois e a decisão fecha). */
function loadDecisions() {
  return fetchInto('decisions', 'learning/decisions', { limit: DECISIONS_PAGE }, (result) => {
    if (!changed('decisions', result) && data.decisionsLoaded) return;
    const latest = Array.isArray(result) ? result : [];
    const known = new Set(data.decisions.map((d) => idKey(d.id)));
    const fresh = new Set(latest.map((d) => idKey(d.id)));
    const added = latest.filter((d) => !known.has(idKey(d.id))).length;
    data.decisions = sortDecisions(latest.concat(data.decisions.filter((d) => !fresh.has(idKey(d.id))))).slice(0, MAX_DECISIONS);
    if (!data.decisionsLoaded && latest.length < DECISIONS_PAGE) data.decisionsEnd = true;
    data.decisionsLoaded = true;
    if (known.size) prepended += added;
  });
}

/** "Carregar mais": a página antes da decisão mais antiga carregada (beforeId). */
async function loadMoreDecisions() {
  const name = selected;
  if (!name || data.decisionsEnd || !data.decisions.length) return;
  const flight = `more:${name}`;
  if (inflight.has(flight)) return;
  inflight.add(flight);
  renderAll();
  const oldest = data.decisions[data.decisions.length - 1];
  try {
    const result = await rpc.request('learning/decisions', { name, limit: DECISIONS_PAGE, beforeId: oldest.id });
    if (selected !== name) return;
    const older = Array.isArray(result) ? result : [];
    const known = new Set(data.decisions.map((d) => idKey(d.id)));
    const add = older.filter((d) => !known.has(idKey(d.id)));
    data.decisions = sortDecisions(data.decisions.concat(add)).slice(0, MAX_DECISIONS);
    if (older.length < DECISIONS_PAGE || !add.length) data.decisionsEnd = true;
    data.ver.decisions++;
  } catch (error) {
    if (selected === name) dialogs.toast(actions.rpcError(error, 'learning/decisions'), 'error', 6000);
  } finally {
    inflight.delete(flight);
  }

  renderAll();
}

function loadWeights() {
  return fetchInto('weights', 'learning/weights', {}, (result) => {
    if (changed('weights', result) || !data.weights) data.weights = result || { actions: [], bias: [], rows: [] };
  });
}

function loadImpacts() {
  return fetchInto('impacts', 'learning/impacts', {}, (result) => {
    if (changed('impacts', result) || !data.impacts) data.impacts = Array.isArray(result) ? result : [];
  });
}

function loadPriors() {
  return fetchInto('priors', 'learning/priors', {}, (result) => {
    if (changed('priors', result) || !data.priors) data.priors = result || { priors: [], rules: [] };
  });
}

function loadCurve() {
  return fetchInto('curve', 'learning/curve', { minutes: curveMinutes }, (result) => {
    data.curveLoaded = true;
    if (changed('curve', result) || !data.curve) data.curve = Array.isArray(result) ? result : [];
  });
}

/** Sugestões do reflexo escolhido (aba Sugestões e o número de pendentes nela). */
function loadSuggestions(force = false) {
  const name = selected;
  if (!name || unsupported) return;
  suggestions.load(name, { force }).then(() => {
    if (selected === name) renderAll();
  });
}

// ---------------------------------------------------------------- ajustes

function failIfNotOk(result) {
  if (result && result.ok === false) throw new Error(result.error || result.message || 'O Studio não aceitou a mudança.');
}

async function setImpact(impact, patch) {
  const name = selected;
  const method = 'learning/impacts/set';
  try {
    failIfNotOk(await rpc.request(method, { name, id: impact.id, ...patch }));
    if (patch.reset) dialogs.toast(`"${impact.label || impact.id}" voltou ao padrão.`, 'success', 2400);
  } catch (error) {
    dialogs.toast(actions.rpcError(error, method), 'error', 6000);
  }

  if (selected === name) {
    bodySig = '';
    loadImpacts();
  }
}

async function setPrior(prior, patch) {
  const name = selected;
  const method = 'learning/priors/set';
  try {
    failIfNotOk(await rpc.request(method, { name, feature: prior.feature, value: prior.value, action: prior.action, ...patch }));
    if (patch.reset) dialogs.toast('Peso inicial voltou ao padrão.', 'success', 2400);
  } catch (error) {
    dialogs.toast(actions.rpcError(error, method), 'error', 6000);
  }

  if (selected === name) {
    bodySig = '';
    loadPriors();
  }
}

async function toggleTraining(r, on) {
  if (trainingBusy) return;
  trainingBusy = true;
  renderAll();
  const ok = await actions.setTraining(r.name, on);
  trainingBusy = false;
  if (ok) {
    const target = reflexes.find((x) => x.name === r.name);
    if (target) target.training = on;
  }

  headSig = '';
  listSig = '';
  renderAll();
  loadList();
}

function editCell(row, cell, anchor) {
  if (!selected || !ui) return;
  actions.openWeightEditor({ name: selected, row, cell, anchor, host: ui.el, onDone: () => loadWeights() });
}

function toggleDecision(id) {
  if (expanded.has(id)) expanded.delete(id);
  else expanded.add(id);
  renderAll();
}

// ---------------------------------------------------------------- desenho

const renderAll = rafThrottle(() => {
  if (!ui) return;
  renderFrame();
  renderInfo();
  renderList();
  renderHead();
  renderBody();
  renderStatus();
});

function emptyKind() {
  if (!state.project) return 'noproject';
  if (unsupported) return 'unsupported';
  if (!listLoaded) return 'loading';
  if (!reflexes.length) return listError ? 'error' : projectHasReflexes() ? 'notrun' : 'none';
  return null;
}

/** O projeto aberto tem reflexos (arquivos em Reflexos/, do projeto ou do nativo que ele usa)? */
function projectHasReflexes() {
  const p = state.project;
  return !!p && (p.files || []).some((f) => f.group === 'reflexes');
}

function renderFrame() {
  const kind = emptyKind();
  ui.grid.hidden = !!kind;
  ui.empty.hidden = !kind;
  const sig = JSON.stringify([kind, kind === 'error' ? listError : '', kind === 'none' || kind === 'notrun' ? projectRunning() : false]);
  if (sig === frameSig) return;
  frameSig = sig;
  clear(ui.empty);
  if (kind) ui.empty.appendChild(emptyView(kind));
}

function emptyView(kind) {
  if (kind === 'noproject') return h('div', { class: 'empty', text: 'Abra um projeto para ver o aprendizado dos reflexos.' });
  if (kind === 'loading') return h('div', { class: 'empty', text: 'Carregando…' });
  if (kind === 'unsupported') {
    return h('div', { class: 'lr-empty' },
      h('div', { class: 'lr-empty-title', text: 'O aprendizado ainda não está neste Studio' }),
      h('p', { text: 'Esta versão do Studio não responde aos métodos do painel Aprendizado (learning/*). Atualize o ModBridge.' }));
  }

  if (kind === 'error') {
    return h('div', { class: 'lr-empty' },
      h('div', { class: 'error-text', text: listError }),
      h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn small', text: 'Tentar de novo', onclick: () => reloadAll() })));
  }

  if (kind === 'notrun') {
    // O projeto tem reflexos, mas nada foi gravado ainda (nunca rodou) — ou acabou de começar a rodar.
    const running = projectRunning();
    return h('div', { class: 'lr-empty' },
      h('div', { class: 'lr-empty-title' },
        h('span', { class: 'lr-empty-icon', html: icons.reflex }),
        h('span', { text: running ? 'Os reflexos estão começando' : 'Ainda não aprendeu nada' })),
      h('p', {
        text: running
          ? 'O projeto está rodando: os reflexos aparecem aqui assim que começam a decidir (a lista se atualiza sozinha).'
          : 'Rode o projeto (F5) para começar a aprender; o que ele aprende fica salvo e aparece aqui.',
      }),
      h('div', { class: 'row wrap' },
        running ? null : h('button', { type: 'button', class: 'btn small primary', text: 'Executar (F5)', onclick: () => commands.run() }),
        h('button', {
          type: 'button',
          class: 'btn small',
          text: 'Abrir pasta de dados',
          title: state.project && state.project.stateDirectory ? state.project.stateDirectory : 'Onde o aprendizado fica salvo',
          onclick: () => commands.openDataFolder('learning'),
        })),
      h('p', { class: 'small', text: 'O aprendizado fica em .state/aprendizado/<reflexo>/ (num projeto que usa um nativo, na pasta de dados do ModBridge) e continua entre uma execução e outra.' }));
  }

  return h('div', { class: 'lr-empty' },
    h('div', { class: 'lr-empty-title' },
      h('span', { class: 'lr-empty-icon', html: icons.reflex }),
      h('span', { text: 'Este projeto não tem reflexos (nada para aprender aqui)' })),
    h('p', { text: 'O painel Aprendizado mostra o que os reflexos aprenderam. Um reflexo é o cérebro rápido do personagem: uma classe [Reflex] na pasta Reflexos/ do projeto. A cada tick ele percebe a situação (as características), escolhe uma ação (atacar, recuar, bloquear…) e aprende com o resultado (os impactos: dano, morte, o dono ferido…).' }),
    h('p', { text: 'Para ver um reflexo aprendendo sem escrever código, use um nativo que tem reflexos (ex.: o parceiro) — botão Nativos da barra de cima.' }),
    h('p', { text: 'Com um reflexo no projeto, este painel mostra o que ele vê agora, cada decisão e o porquê, os pesos aprendidos, os impactos e o bom senso (editáveis) e a curva do aprendizado.' }),
    h('div', { class: 'row wrap' },
      h('button', {
        type: 'button',
        class: 'btn small primary',
        text: 'Novo reflexo…',
        title: 'Novo arquivo do tipo Reflexo (pasta Reflexos/)',
        onclick: () => project.newFile({ kind: 'reflex' }),
      }),
      h('button', {
        type: 'button',
        class: 'link-btn',
        text: 'Como criar um reflexo (documentação)',
        title: DOC_URL,
        onclick: () => rpc.request('app/openExternal', { url: DOC_URL }).catch((error) => dialogs.toast(errorMessage(error), 'error')),
      })),
    projectRunning()
      ? null
      : h('p', { class: 'small', text: 'Depois de criar, rode o projeto (F5) para ver o reflexo agir e aprender ao vivo.' }));
}

function renderInfo() {
  if (ui.grid.hidden) {
    ui.info.hidden = true;
    return;
  }

  ui.info.hidden = false;
  const isLive = live();
  const running = projectRunning();
  const sig = JSON.stringify([isLive, running, listError]);
  if (sig === infoSig) return;
  infoSig = sig;
  clear(ui.info);
  if (isLive) {
    ui.info.append(
      h('span', { class: 'lr-live' }, h('span', { class: 'lr-dot on' }), h('span', { text: 'Ao vivo' })),
      h('span', { class: 'muted', text: 'O projeto está rodando: Agora a cada 0,5 s e Decisões a cada 2 s (só com o painel à vista).' }));
  } else if (running) {
    ui.info.append(
      h('span', { class: 'lr-offline', text: 'Nenhum reflexo ativo agora.' }),
      h('span', { class: 'muted', text: 'O projeto está rodando, mas os reflexos estão parados ou desligados: mostrando o que está gravado.' }));
  } else {
    ui.info.append(
      h('span', { class: 'lr-offline', text: 'Rode o projeto para ver ao vivo.' }),
      h('span', { class: 'muted', text: 'Mostrando o que está gravado (modelo, histórico e ajustes).' }),
      state.run && state.run.state === 'stopped'
        ? h('button', { type: 'button', class: 'link-btn small', text: 'Executar (F5)', onclick: () => commands.run() })
        : null);
  }

  if (listError) ui.info.appendChild(h('span', { class: 'error-text', text: listError }));
}

function renderList() {
  if (ui.grid.hidden) return;
  const sig = JSON.stringify([reflexes, selected]);
  if (sig === listSig) return;
  listSig = sig;
  const scroll = ui.list.scrollTop;
  clear(ui.list);
  const shown = reflexes.slice(0, MAX_REFLEXES);
  const fragment = document.createDocumentFragment();
  for (const r of shown) fragment.appendChild(reflexItem(r));
  ui.list.appendChild(fragment);
  if (reflexes.length > shown.length) {
    ui.list.appendChild(h('div', { class: 'muted small lr-list-more', text: `Mostrando ${shown.length} de ${reflexes.length} reflexos.` }));
  }

  ui.list.scrollTop = scroll;
}

function reflexItem(r) {
  const isSelected = r.name === selected;
  return h('div', {
    class: `lr-item${isSelected ? ' selected' : ''}${r.enabled === false ? ' off' : ''}`,
    tabIndex: 0,
    dataset: { name: r.name },
    attrs: { role: 'option', 'aria-selected': isSelected ? 'true' : 'false' },
    onclick: () => selectReflex(r.name),
    onkeydown: (event) => onItemKey(event, r),
  },
  h('div', { class: 'lr-item-head' },
    h('span', { class: `lr-dot${r.running ? ' on' : ''}`, title: r.running ? 'Rodando' : 'Parado (mostra o que está gravado)' }),
    h('span', { class: 'lr-name ellipsis', text: r.name, title: r.name }),
    r.training ? h('span', { class: 'badge warn', text: 'treino', title: 'Modo treino: explora mais para aprender mais rápido (nunca em perigo crítico)' }) : null,
    r.enabled === false ? h('span', { class: 'badge', text: 'desligado', title: 'Desligado no código (Enabled(false)): não decide' }) : null),
  r.task ? h('div', { class: 'muted small mono ellipsis', text: r.task, title: `Tarefa no motor: ${r.task}` }) : null,
  h('div', { class: 'lr-item-stats small' },
    h('span', { text: count(r.decisions, 'decisão', 'decisões') }),
    h('span', { class: `mono ${tone(r.avgRewardRecent)}`, text: `rec. ${signed(r.avgRewardRecent)}`, title: 'Recompensa média recente' }),
    h('span', { class: 'mono', text: `expl. ${rate(r.explorationRecent)}`, title: 'Exploração recente (fração das decisões que testaram outra ação)' })),
  level2View(r.level2));
}

function onItemKey(event, r) {
  if (event.key === 'Enter' || event.key === ' ') {
    event.preventDefault();
    selectReflex(r.name);
    return;
  }

  if (event.key !== 'ArrowDown' && event.key !== 'ArrowUp') return;
  event.preventDefault();
  const index = reflexes.findIndex((x) => x.name === r.name);
  const next = reflexes[index + (event.key === 'ArrowDown' ? 1 : -1)];
  if (!next) return;
  selectReflex(next.name);
  requestAnimationFrame(() => {
    const item = [...ui.list.querySelectorAll('.lr-item')].find((x) => x.dataset.name === next.name);
    if (item) item.focus();
  });
}

/** Estado do nível 2 (motor-llm) do reflexo. */
function level2View(l2) {
  if (!l2) return h('div', { class: 'muted small', text: 'nível 2: não usa o motor' });
  const parts = [];
  if (isNum(l2.latencyMsAvg)) parts.push(`${num(l2.latencyMsAvg, 0)} ms`);
  if (isNum(l2.onTimePct)) parts.push(`${percent(l2.onTimePct)} no prazo`);
  if (isNum(l2.calls)) parts.push(`chamadas: ${num(l2.calls, 1)}`);
  const title = [
    l2.available ? 'Nível 2 disponível: o motor-llm com as capacidades escolher/aprendizado' : 'Nível 2 indisponível (motor fechado, sem a capacidade, ocupado ou atrasado): só o nível 1 decide',
    l2.model ? `Modelo: ${l2.model}` : null,
    isNum(l2.latencyMsAvg) ? `Latência média: ${num(l2.latencyMsAvg, 0)} ms` : null,
    isNum(l2.onTimePct) ? `No prazo: ${percent(l2.onTimePct)}` : null,
    isNum(l2.calls) ? `Chamadas: ${num(l2.calls, 1)}` : null,
    l2.lastError ? `Último erro: ${l2.lastError}` : null,
  ].filter(Boolean).join('\n');
  return h('div', { class: 'lr-l2 small', title },
    h('span', { class: `badge ${l2.available ? 'ok' : 'warn'}`, text: l2.available ? 'motor' : 'motor indisponível' }),
    parts.length ? h('span', { class: 'muted ellipsis', text: parts.join(' · ') }) : null,
    l2.lastError ? h('span', { class: 'error-text ellipsis lr-l2-error', text: l2.lastError }) : null);
}

function actionButton(label, title, onclick, extra) {
  return h('button', { type: 'button', class: `btn small${extra ? ` ${extra}` : ''}`, text: label, title, onclick });
}

function renderHead() {
  if (ui.grid.hidden) return;
  const r = current();
  const pending = r ? suggestions.pendingCount(r.name) : 0;
  const sig = JSON.stringify([tab, r ? [r.name, !!r.training] : null, trainingBusy, pending]);
  if (sig === headSig) return;
  headSig = sig;

  clear(ui.tabsEl);
  for (const t of TABS) {
    const active = t.id === tab;
    ui.tabsEl.appendChild(h('button', {
      type: 'button',
      class: `lr-tab${active ? ' active' : ''}`,
      text: t.label,
      title: t.title,
      attrs: { role: 'tab', 'aria-selected': active ? 'true' : 'false' },
      onclick: () => setTab(t.id),
    }, t.id === 'suggestions' && pending
      ? h('span', { class: 'panel-count warning lr-tab-count', text: String(pending), title: `${pending} ${pending === 1 ? 'sugestão pendente' : 'sugestões pendentes'}` })
      : null));
  }

  clear(ui.actionsEl);
  if (!r) return;
  const training = h('input', {
    type: 'checkbox',
    checked: !!r.training,
    disabled: trainingBusy,
    onchange: () => toggleTraining(r, training.checked),
  });
  ui.actionsEl.append(
    h('label', {
      class: 'check inline lr-training',
      title: 'Explora mais (exploração × 3, no mínimo 10%) para aprender mais rápido; nunca em perigo crítico. Fica no manifesto do projeto (seção "learning").',
    }, training, h('span', { text: 'Modo treino' })),
    actionButton('Restauração…', 'Pontos de restauração: criar, voltar e apagar', () => actions.openSnapshots(r.name, { onChanged: afterChange })),
    actionButton('Exportar…', 'Exportar o aprendizado para um arquivo', () => actions.exportLearning(r.name)),
    actionButton('Importar…', 'Importar o aprendizado de um arquivo exportado', () => actions.importLearning(r.name, { onChanged: afterChange })),
    actionButton('Reprocessar…', 'Recalcula o histórico com a tabela de impactos atual e reaprende os pesos', () => actions.reprocess(r.name, { onChanged: afterChange })),
    actionButton('Zerar…', 'Apaga o que o reflexo aprendeu (opção: também no motor)', () => actions.resetLearning(r.name, { onChanged: afterChange }), 'danger'));
}

/** Faixa de ferramentas da aba (filtro, ordem, período, dicas): refeita só ao trocar de aba ou de reflexo. */
function buildTabTools() {
  if (!ui) return;
  clear(ui.tabTools);
  const tools = [];
  if (tab === 'weights') {
    const filter = h('input', {
      type: 'search',
      class: 'input small lr-filter',
      placeholder: 'Filtrar característica ou valor',
      value: weightsFilter,
      spellcheck: false,
      oninput: () => {
        weightsFilter = filter.value;
        renderAll();
      },
    });
    const sort = h('select', {
      class: 'input small',
      title: 'Ordem das linhas',
      onchange: () => {
        weightsSort = sort.value;
        storageSet('mb.learningWeightsSort', weightsSort);
        renderAll();
      },
    }, WEIGHT_SORTS.map(([id, label]) => h('option', { value: id, text: label })));
    sort.value = weightsSort;
    tools.push(filter, sort, weightsLegend(), h('span', { class: 'muted', text: 'Clique numa célula para editar, travar ou destravar.' }));
  } else if (tab === 'curve') {
    const range = h('select', {
      class: 'input small',
      title: 'Período da curva',
      onchange: () => {
        curveMinutes = Number(range.value) || 60;
        storageSet('mb.learningCurveMinutes', curveMinutes);
        data.curveLoaded = false;
        renderAll();
        loadCurve();
      },
    }, CURVE_RANGES.map(([minutes, label]) => h('option', { value: String(minutes), text: `Últimos ${label}` })));
    range.value = String(curveMinutes);
    tools.push(range, h('span', { class: 'muted', text: 'Recompensa média e exploração por minuto. Passe o mouse para ver os valores.' }));
  } else if (tab === 'impacts') {
    tools.push(
      h('span', { class: 'muted', text: 'Mudanças valem na hora (com o projeto rodando) e ficam no manifesto do projeto (seção "learning"). Para recalcular o histórico com a tabela nova:' }),
      h('button', {
        type: 'button',
        class: 'link-btn small',
        text: 'Reprocessar…',
        onclick: () => {
          const r = current();
          if (r) actions.reprocess(r.name, { onChanged: afterChange });
        },
      }));
  } else if (tab === 'priors') {
    tools.push(h('span', { class: 'muted', text: 'Pesos iniciais: valem antes de qualquer experiência e o aprendizado parte deles. Ficam no manifesto do projeto (seção "learning").' }));
  } else if (tab === 'decisions') {
    tools.push(h('span', { class: 'muted', text: 'Mais novas primeiro. Clique numa decisão para ver a situação, as alternativas, as recompensas e o porquê.' }));
  } else if (tab === 'suggestions') {
    tools.push(h('span', { class: 'muted', text: 'Depois de cada luta, o nível 4 pode sugerir até 3 ajustes (impactos ou bom senso). Nada muda sozinho: aceitar aplica como um ajuste feito à mão (manifesto, seção "learning").' }));
  }

  ui.tabTools.append(...tools);
  ui.tabTools.hidden = !tools.length;
}

function editingInBody() {
  const active = document.activeElement;
  if (!ui || !active || !ui.body.contains(active)) return false;
  return (active.tagName === 'INPUT' && active.type !== 'checkbox') || active.tagName === 'SELECT' || active.tagName === 'TEXTAREA';
}

/** O que desenhar na aba atual: assinatura (redesenha só se mudou) + construtor. */
function bodyView(r) {
  const error = data.errors[tab] || '';
  switch (tab) {
    case 'now': {
      // Tática em vigor: o "faltam X s" anda mesmo sem o retorno mudar.
      const until = data.now ? toMs(data.now.tacticUntil) : null;
      const tick = until !== null && until > Date.now() ? Math.floor(Date.now() / NOW_MS) : 0;
      return {
        sig: JSON.stringify(['now', r.name, !!r.running, data.ver.now, data.nowLoaded, tick, error]),
        build: () => nowView(data.now, { live: !!r.running, loaded: data.nowLoaded || !!error }),
      };
    }
    case 'decisions': {
      const loadingMore = inflight.has(`more:${r.name}`);
      return {
        sig: JSON.stringify(['decisions', r.name, data.ver.decisions, data.decisions.length, [...expanded], data.decisionsEnd, data.decisionsLoaded, loadingMore, error]),
        build: () => decisionsView(data.decisions, {
          expanded,
          onToggle: toggleDecision,
          onLoadMore: loadMoreDecisions,
          loadingMore,
          end: data.decisionsEnd,
          loaded: data.decisionsLoaded || !!error,
          max: MAX_DECISIONS,
        }),
      };
    }
    case 'weights':
      return {
        sig: JSON.stringify(['weights', r.name, data.ver.weights, !!data.weights, weightsFilter, weightsSort, error]),
        build: () => (data.weights || !error ? weightsView(data.weights, { filter: weightsFilter, sort: weightsSort, onEdit: editCell }) : null),
      };
    case 'impacts':
      return {
        sig: JSON.stringify(['impacts', r.name, data.ver.impacts, !!data.impacts, error]),
        build: () => (data.impacts || !error ? impactsView(data.impacts, { onSet: setImpact }) : null),
      };
    case 'priors':
      return {
        sig: JSON.stringify(['priors', r.name, data.ver.priors, !!data.priors, error]),
        build: () => (data.priors || !error ? priorsView(data.priors, { onSet: setPrior }) : null),
      };
    case 'curve': {
      const width = Math.max(320, ui.body.clientWidth - 26);
      return {
        sig: JSON.stringify(['curve', r.name, data.ver.curve, data.curveLoaded, curveMinutes, curveTable, Math.round(width / 8), error]),
        build: () => {
          if (!data.curveLoaded) return error ? null : h('div', { class: 'empty', text: 'Carregando…' });
          return curveView(data.curve || [], {
            width,
            minutes: curveMinutes,
            tableOpen: curveTable,
            onTableToggle: (open) => {
              curveTable = open;
            },
          });
        },
      };
    }
    case 'suggestions':
      return {
        sig: JSON.stringify(['suggestions', r.name, suggestions.signature(r.name)]),
        build: () => suggestions.suggestionsView(r.name, { onChanged: () => renderAll() }),
      };
    default:
      return { sig: '', build: () => null };
  }
}

function renderBody() {
  if (ui.grid.hidden) return;
  const r = current();
  const body = ui.body;
  if (!r) {
    if (bodySig !== 'none') {
      bodySig = 'none';
      clear(body);
      body.appendChild(h('div', { class: 'empty', text: 'Escolha um reflexo na lista.' }));
    }

    return;
  }

  if (editingInBody()) {
    pendingBody = true;
    return;
  }

  pendingBody = false;
  const view = bodyView(r);
  if (view.sig === bodySig) {
    prepended = 0;
    return;
  }

  bodySig = view.sig;
  const scroll = body.scrollTop;
  const height = body.scrollHeight;
  const active = document.activeElement;
  const focusKey = active && body.contains(active) && active.dataset ? active.dataset.fk || null : null;

  clear(body);
  const error = data.errors[tab];
  if (error) body.appendChild(h('div', { class: 'error-text small lr-error', text: error }));
  const content = view.build();
  if (content) body.appendChild(content);

  let top = scroll;
  if (tab === 'decisions' && scroll > 0 && prepended > 0) top += body.scrollHeight - height;
  prepended = 0;
  body.scrollTop = top;

  if (focusKey) {
    const again = [...body.querySelectorAll('[data-fk]')].find((x) => x.dataset.fk === focusKey);
    if (again) again.focus();
  }
}

function renderStatus() {
  const text = !state.project || unsupported || !listLoaded
    ? ''
    : `${plural(reflexes.length, 'reflexo')}${live() ? ' · ao vivo' : ''}`;
  if (ui.status.textContent !== text) ui.status.textContent = text;
}
