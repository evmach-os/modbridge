// Também as telas em que a IA trabalha: Criar mod (mod-panel.js), Programar (coding-panel.js) e Blender (blender-panel.js).
// Painéis de baixo: Console (log dos scripts/compilação/Studio), Problemas (diagnósticos), Eventos (ao vivo), IA
// (chamadas à IA local, cérebros e memória; ai-panel.js), Aprendizado (reflexos: o que aprenderam; learning-panel.js) e
// Planos (planos dos agentes e o nível 4; plans-panel.js). Maximizar/restaurar (botão no fim da barra de abas ou duplo
// clique nela) e os atalhos revealPanel/showLearning/showPlans (explorador) também ficam aqui.

import * as rpc from './rpc.js';
import { state, on } from './state.js';
import { icons } from './icons.js';
import { h, clear, formatTime, normKey, relativeTo, basename, rafThrottle, storageGet, storageSet, plural } from './util.js';
import * as editor from './editor.js';
import { showEditor, currentPage, go } from './pages.js';
import { buildAiPanel } from './ai-panel.js';
import { buildLearningPanel } from './learning-panel.js';
import { buildPlansPanel } from './plans-panel.js';
import { buildCodingPanel } from './coding-panel.js';
import { buildBlenderPanel } from './blender-panel.js';
import { buildModPanel } from './mod-panel.js';

const MAX_CONSOLE_LINES = 5000;
const MAX_EVENTS = 1000;

let tabButtons = {};
let views = {};
/** As telas em que a IA trabalha: montadas uma vez, para a conversa continuar ao sair e voltar. */
const works = {};
let activePanel = 'console';
/** Painel de baixo maximizado (ocupa a área do editor); lembrado em localStorage. */
let maximized = false;
let maxButton = null;
const MAX_KEY = 'mb.panelMaximized';
/** A aba Aprendizado já abriu alguma vez (na primeira, o painel ganha altura para o mapa de pesos caber). */
const LEARNING_SIZED_KEY = 'mb.learningSized';

// ---------------------------------------------------------------- estrutura

export function initPanels(root) {
  const tabsBar = root.querySelector('.panel-tabs');
  const body = root.querySelector('.panel-body');
  clear(tabsBar);
  clear(body);

  const defs = [
    ['console', 'Console'],
    ['problems', 'Problemas'],
    ['events', 'Eventos'],
    null,
    ['ai', 'Conversa da IA'],
    ['plans', 'Planos'],
    ['learning', 'Aprendizado'],
  ];

  const strip = h('div', { class: 'panel-tab-strip' });
  tabsBar.appendChild(strip);
  for (const def of defs) {
    if (!def) {
      strip.appendChild(h('div', { class: 'panel-tabs-sep' }));
      continue;
    }

    const [id, label] = def;
    const counter = h('span', { class: 'panel-count', hidden: true });
    const button = h('button', {
      type: 'button',
      class: 'panel-tab',
      dataset: { panel: id },
      attrs: { role: 'tab' },
      onclick: () => showPanel(id),
    }, h('span', { text: label }), counter);
    button.counter = counter;
    tabButtons[id] = button;
    strip.appendChild(button);
  }

  tabsBar.appendChild(h('div', { class: 'panel-tabs-spacer' }));
  tabsBar.appendChild(h('div', { class: 'panel-tools' }));

  // Maximizar/restaurar: botão no fim da barra de abas e duplo clique na barra (fora das ferramentas da aba).
  maxButton = h('button', {
    type: 'button',
    class: 'icon-btn panel-max',
    onclick: (event) => {
      event.stopPropagation();
      toggleMaximized();
    },
  });
  tabsBar.appendChild(maxButton);
  tabsBar.addEventListener('dblclick', (event) => {
    if (event.target.closest('.panel-tools, .panel-max')) return;
    event.preventDefault();
    toggleMaximized();
  });
  setMaximized(storageGet(MAX_KEY, false) === true, false);
  // Abrir um arquivo com o painel maximizado: o editor volta (senão o clique no explorador "não faz nada"). O arquivo
  // que o Studio abre sozinho ao iniciar (antes de qualquer clique/tecla) não conta: o maximizado lembrado continua.
  let userActed = false;
  const acted = () => { userActed = true; };
  window.addEventListener('pointerdown', acted, { capture: true, once: true });
  window.addEventListener('keydown', acted, { capture: true, once: true });
  on('activeTab', (tab) => {
    if (tab && maximized && userActed) setMaximized(false);
  });

  views.console = buildConsole();
  views.problems = buildProblems();
  views.events = buildEvents();
  views.ai = buildAiPanel({
    setCount: (count, kind) => setCount('ai', count, kind),
    show: () => showPanel('ai'),
    isActive: () => activePanel === 'ai',
  });
  views.learning = buildLearningPanel({
    show: () => showPanel('learning'),
    isActive: () => activePanel === 'learning',
  });
  views.plans = buildPlansPanel({
    setCount: (count, kind) => setCount('plans', count, kind),
    show: () => showPanel('plans'),
    isActive: () => activePanel === 'plans',
  });
  works.programar = buildCodingPanel({ setCount: () => {} });
  works.criar = buildModPanel();
  works.blender = buildBlenderPanel({ isActive: () => currentPage() === 'blender' });
  for (const id of Object.keys(views)) {
    body.appendChild(views[id].el);
  }

  showPanel(storageGet('mb.panel', 'console'));
  on('project', () => renderProblems());
}

export function showPanel(id) {
  if (!views[id]) id = 'console';
  activePanel = id;
  storageSet('mb.panel', id);
  for (const [key, view] of Object.entries(views)) {
    view.el.hidden = key !== id;
    tabButtons[key].classList.toggle('active', key === id);
    tabButtons[key].setAttribute('aria-selected', key === id ? 'true' : 'false');
  }

  tabButtons[id].scrollIntoView({ block: 'nearest', inline: 'nearest' });

  const tools = document.querySelector('#bottom-panel .panel-tools');
  if (tools) {
    clear(tools);
    tools.appendChild(views[id].tools);
  }

  if (id === 'console') {
    setCount('console', 0);
    views.console.scrollToEnd();
  }

  if (id === 'events') {
    flushEvents();
  }

  // Primeira vez na aba Aprendizado com o painel baixo (< 320 px): ~45% da janela, para os Pesos e a Curva caberem.
  if (id === 'learning' && storageGet(LEARNING_SIZED_KEY, false) !== true) {
    storageSet(LEARNING_SIZED_KEY, true);
    const panel = document.querySelector('#bottom-panel');
    if (panel && panel.getBoundingClientRect().height < 320) ensureBottomHeight(window.innerHeight * 0.45);
  }

  if (views[id].onShow) {
    views[id].onShow();
  }
}

/** Fração mínima da área central que o painel de baixo ocupa quando aberto por um atalho (Memória/Aprendizado). */
const REVEAL_FRACTION = 0.6;

/**
 * Mostra uma aba do painel de baixo e garante que dá para usá-la: sem estar maximizado, o painel fica com no mínimo
 * ~60% da área central (a altura fica salva, como ao arrastar a divisória), e a aba ganha o foco com um destaque
 * rápido. Usado pelos botões Memória/Aprendizado da barra e pelo "Dados do personagem" do explorador.
 */
export function revealPanel(id) {
  showEditor();
  const center = document.querySelector('#center');
  const centerHeight = center ? center.getBoundingClientRect().height : window.innerHeight;
  ensureBottomHeight(centerHeight * REVEAL_FRACTION);
  showPanel(id);
  const button = tabButtons[id];
  if (!button) return;
  button.focus({ preventScroll: true });
  button.classList.remove('flash');
  void button.offsetWidth; // reinicia a animação
  button.classList.add('flash');
}

/** Painel Aprendizado (os reflexos e o que aprenderam). */
export function showLearning() {
  revealPanel('learning');
}

/** Painel Planos (o plano ativo de cada agente, as reflexões do nível 4, lições, receitas e histórico). */
export function showPlans() {
  revealPanel('plans');
}

/** Uma tela em que a IA trabalha: ocupa a janela toda. */
export const openWorkPage = (id, title, intro) => async (page) => {
  const view = works[id];
  view.el.hidden = false;
  const left = page.show({ title, intro, actions: view.tools, body: view.el, className: 'work' });
  if (view.onShow) view.onShow();
  await left;
};

/** Tela Programar (a IA do motor-llm nos scripts do projeto). */
export function showCoding() {
  return go('programar');
}

/** Tela Criar com IA (da conversa ao mod funcionando no jogo). */
export function showModCreation() {
  return go('criar');
}

/** Tela Blender (a IA modela no Blender aberto e envia ao jogo). */
export function showBlender() {
  return go('blender');
}

/**
 * Painel de baixo com pelo menos <min> px (sem passar do limite da divisória: janela − 220 px). Grava em mb.layout,
 * o mesmo lugar da divisória (main.js). Maximizado, nada muda.
 */
function ensureBottomHeight(min) {
  const panel = document.querySelector('#bottom-panel');
  const app = document.querySelector('#app');
  if (maximized || !panel || !app || panel.getBoundingClientRect().height >= min) return;
  const height = Math.round(Math.max(120, Math.min(min, window.innerHeight - 220)));
  app.style.setProperty('--bottom-h', `${height}px`);
  storageSet('mb.layout', { ...(storageGet('mb.layout', {}) || {}), bottom: height });
}

/** Maximiza (o painel ocupa a área do editor) ou restaura o painel de baixo. */
export function setMaximized(on, persist = true) {
  maximized = !!on;
  const center = document.querySelector('#center');
  if (center) center.classList.toggle('bottom-max', maximized);
  if (maxButton) {
    maxButton.innerHTML = maximized ? icons.restore : icons.maximize;
    maxButton.title = maximized
      ? 'Restaurar o painel (ou duplo clique na barra de abas)'
      : 'Maximizar o painel: ocupa a área do editor (ou duplo clique na barra de abas)';
    maxButton.setAttribute('aria-pressed', maximized ? 'true' : 'false');
  }

  if (persist) storageSet(MAX_KEY, maximized);
}

export function toggleMaximized() {
  setMaximized(!maximized);
}

export function isMaximized() {
  return maximized;
}

function setCount(id, count, kind) {
  const counter = tabButtons[id] && tabButtons[id].counter;
  if (!counter) return;
  counter.hidden = !count;
  counter.textContent = count > 999 ? '999+' : String(count);
  counter.className = `panel-count${kind ? ' ' + kind : ''}`;
}

// ---------------------------------------------------------------- Console

let consoleUnseenErrors = 0;

function buildConsole() {
  const list = h('div', { class: 'console-list', attrs: { role: 'log', 'aria-live': 'off' } });
  const el = h('div', { class: 'panel-view console', dataset: { min: storageGet('mb.consoleLevel', 'info') } }, list);
  let autoScroll = true;
  list.addEventListener('scroll', () => {
    autoScroll = list.scrollTop + list.clientHeight >= list.scrollHeight - 24;
  });

  const level = h('select', {
    class: 'input small',
    title: 'Nível mínimo',
    onchange: () => {
      el.dataset.min = level.value;
      storageSet('mb.consoleLevel', level.value);
    },
  },
  h('option', { value: 'debug', text: 'Tudo' }),
  h('option', { value: 'info', text: 'Informação+' }),
  h('option', { value: 'warning', text: 'Avisos+' }),
  h('option', { value: 'error', text: 'Erros' }));
  level.value = el.dataset.min;

  const tools = h('div', { class: 'tools' },
    level,
    h('button', {
      type: 'button',
      class: 'icon-btn',
      title: 'Limpar o console',
      html: icons.trash,
      onclick: () => {
        clear(list);
        consoleUnseenErrors = 0;
        setCount('console', 0);
      },
    }));

  return {
    el,
    tools,
    list,
    append(nodes) {
      const fragment = document.createDocumentFragment();
      for (const node of nodes) fragment.appendChild(node);
      list.appendChild(fragment);
      while (list.childElementCount > MAX_CONSOLE_LINES) {
        list.removeChild(list.firstElementChild);
      }

      if (autoScroll) this.scrollToEnd();
    },
    scrollToEnd() {
      list.scrollTop = list.scrollHeight;
    },
  };
}

const LEVEL_TAG = { debug: 'DBG', info: 'INF', warning: 'AVS', error: 'ERR' };

// arquivo.cs(linha,coluna)  |  arquivo.cs:line N  |  arquivo.cs:linha N
const FILE_REF = /([A-Za-z]:\\[^\s:*?"<>|()]+?\.(?:cs|lua|ts|js))(?:\((\d+),(\d+)\)|:(?:line|linha) (\d+))?/g;

function linkify(message) {
  const parts = [];
  let last = 0;
  FILE_REF.lastIndex = 0;
  let match;
  while ((match = FILE_REF.exec(message)) !== null) {
    if (match.index > last) parts.push(document.createTextNode(message.slice(last, match.index)));
    const file = match[1];
    const line = Number(match[2] || match[4] || 0);
    const column = Number(match[3] || 1);
    const root = state.project ? state.project.directory : null;
    parts.push(h('a', {
      class: 'file-link',
      href: '#',
      title: 'Abrir no editor',
      text: (root ? relativeTo(root, file) : file) + (line ? (match[2] ? `(${line},${column})` : `:${line}`) : ''),
      onclick: (event) => {
        event.preventDefault();
        editor.openFile(file, line ? { line, column } : {});
      },
    }));
    last = match.index + match[0].length;
  }

  if (last < message.length) parts.push(document.createTextNode(message.slice(last)));
  return parts;
}

function consoleLine(time, level, category, message, extraClass) {
  return h('div', { class: `line level-${level}${extraClass ? ' ' + extraClass : ''}` },
    h('span', { class: 'time', text: formatTime(time) }),
    h('span', { class: 'tag', text: LEVEL_TAG[level] || level }),
    category ? h('span', { class: 'cat', text: `[${category}]` }) : null,
    h('span', { class: 'msg' }, linkify(String(message || ''))));
}

function noteErrors(levels) {
  if (activePanel === 'console') return;
  const errors = levels.filter((l) => l === 'error').length;
  if (errors) {
    consoleUnseenErrors += errors;
    setCount('console', consoleUnseenErrors, 'error');
  }
}

/** Linhas vindas do .NET (notificação console/lines). */
export function appendConsoleLines(batch) {
  if (!views.console || !batch) return;
  const nodes = [];
  if (batch.dropped) {
    nodes.push(consoleLine(Date.now(), 'warning', 'studio', `${batch.dropped} linha(s) de log descartada(s) (excesso).`));
  }

  for (const line of batch.lines || []) {
    nodes.push(consoleLine(line.time, line.level, line.category, line.message));
  }

  views.console.append(nodes);
  noteErrors((batch.lines || []).map((l) => l.level));
}

/** Linha local do front-end. */
export function log(level, category, message) {
  if (!views.console) {
    console.log(`[${category}] ${message}`);
    return;
  }

  views.console.append([consoleLine(Date.now(), level, category, message)]);
  noteErrors([level]);
}

/** Erro de execução de um script (com arquivo:linha clicável). */
export function appendScriptError(e) {
  if (!views.console || !e) return;
  const root = state.project ? state.project.directory : null;
  const where = e.file
    ? h('a', {
      class: 'file-link',
      href: '#',
      text: `${root ? relativeTo(root, e.file) : basename(e.file)}${e.line ? `:${e.line}` : ''}`,
      onclick: (event) => {
        event.preventDefault();
        editor.openFile(e.file, e.line ? { line: e.line, column: 1 } : {});
      },
    })
    : null;

  const details = h('pre', { class: 'details', hidden: true, text: e.details || '' });
  const toggle = h('button', {
    type: 'button',
    class: 'link-btn',
    text: 'pilha',
    onclick: () => { details.hidden = !details.hidden; },
  });

  const line = h('div', { class: 'line level-error script-error' },
    h('span', { class: 'time', text: formatTime(e.time || Date.now()) }),
    h('span', { class: 'tag', text: 'ERR' }),
    h('span', { class: 'cat', text: `[${e.script}]` }),
    h('span', { class: 'msg' },
      `Erro em ${e.phase}: ${shortType(e.exceptionType)}: ${e.message} `,
      where ? h('span', { class: 'muted' }, '— ', where, ' ') : null,
      toggle),
    details);
  views.console.append([line]);
  noteErrors(['error']);
}

function shortType(type) {
  if (!type) return 'Exception';
  const i = type.lastIndexOf('.');
  return i >= 0 ? type.slice(i + 1) : type;
}

// ---------------------------------------------------------------- Problemas

/** Diagnósticos do editor por arquivo: chave normalizada -> {path, list}. */
const fileDiagnostics = new Map();
/** Diagnósticos da última compilação do host (só quando falhou). */
let buildDiagnostics = [];
let buildInfo = null;

const renderProblems = rafThrottle(renderProblemsNow);

function buildProblems() {
  const list = h('div', { class: 'problems-list' });
  const el = h('div', { class: 'panel-view problems' }, list);
  const showInfo = h('input', {
    type: 'checkbox',
    checked: storageGet('mb.problemsInfo', true),
    onchange: () => {
      storageSet('mb.problemsInfo', showInfo.checked);
      renderProblems();
    },
  });
  const tools = h('div', { class: 'tools' },
    h('label', { class: 'check inline', title: 'Mostrar mensagens informativas' }, showInfo, h('span', { text: 'Informações' })),
    h('button', {
      type: 'button',
      class: 'icon-btn',
      title: 'Validar o projeto inteiro',
      html: icons.refresh,
      onclick: () => editor.refreshProjectDiagnostics(),
    }));
  return { el, tools, list, showInfo };
}

export function setFileDiagnostics(path, list) {
  const key = normKey(path);
  if (!list || !list.length) {
    fileDiagnostics.delete(key);
  } else {
    fileDiagnostics.set(key, { path, list });
  }

  renderProblems();
}

/** Substitui todos os diagnósticos do editor pelos do projeto inteiro. */
export function setProjectDiagnostics(list) {
  fileDiagnostics.clear();
  for (const d of list || []) {
    const path = d.file || '';
    const key = normKey(path);
    let entry = fileDiagnostics.get(key);
    if (!entry) {
      entry = { path, list: [] };
      fileDiagnostics.set(key, entry);
    }

    entry.list.push(d);
  }

  renderProblems();
}

export function clearLanguageDiagnostics() {
  fileDiagnostics.clear();
  buildDiagnostics = [];
  buildInfo = null;
  renderProblems();
}

/** Resultado de compilação do host (notificação run/built). */
export function setBuildResult(result) {
  buildInfo = result;
  buildDiagnostics = result && !result.success
    ? (result.diagnostics || []).filter((d) => d.severity === 'error')
    : [];
  renderProblems();
  if (result && !result.success) {
    showPanel('problems');
  }
}

const SEVERITY_ORDER = { error: 0, warning: 1, info: 2, hint: 3 };

function severityIcon(severity) {
  return severity === 'error' ? icons.error : severity === 'warning' ? icons.warning : icons.info;
}

function renderProblemsNow() {
  const view = views.problems;
  if (!view) return;
  const { list, showInfo } = view;
  clear(list);
  const root = state.project ? state.project.directory : null;
  const includeInfo = showInfo.checked;
  let errors = 0;
  let warnings = 0;

  const groups = [];
  for (const entry of fileDiagnostics.values()) {
    const items = entry.list
      .filter((d) => d.severity !== 'hint' && (includeInfo || d.severity !== 'info'))
      .sort((a, b) => (SEVERITY_ORDER[a.severity] - SEVERITY_ORDER[b.severity]) || (a.startLine - b.startLine) || (a.startColumn - b.startColumn));
    if (items.length) groups.push({ path: entry.path, items, build: false });
  }

  groups.sort((a, b) => (a.path || '').localeCompare(b.path || ''));

  if (buildDiagnostics.length) {
    const byFile = new Map();
    for (const d of buildDiagnostics) {
      const key = normKey(d.file || '');
      if (!byFile.has(key)) byFile.set(key, { path: d.file || '', items: [], build: true });
      byFile.get(key).items.push({
        file: d.file, id: d.id, severity: d.severity, message: d.message,
        startLine: d.line, startColumn: d.column, endLine: d.line, endColumn: d.column,
      });
    }

    list.appendChild(h('div', { class: 'problems-section', text: `Última compilação (versão em execução: ${buildInfo ? buildInfo.version : 0}) — falhou` }));
    for (const group of byFile.values()) renderGroup(list, group, root);
    if (groups.length) list.appendChild(h('div', { class: 'problems-section', text: 'Editor' }));
  }

  for (const group of groups) {
    for (const d of group.items) {
      if (d.severity === 'error') errors++;
      else if (d.severity === 'warning') warnings++;
    }

    renderGroup(list, group, root);
  }

  if (!groups.length && !buildDiagnostics.length) {
    list.appendChild(h('div', { class: 'empty', text: state.project ? 'Nenhum problema encontrado.' : 'Abra um projeto para ver os problemas.' }));
  }

  errors += buildDiagnostics.length;
  setCount('problems', errors + warnings, errors ? 'error' : warnings ? 'warning' : '');
}

function renderGroup(list, group, root) {
  const name = group.path ? (root ? relativeTo(root, group.path) : group.path) : '(projeto)';
  list.appendChild(h('div', { class: 'problems-file' },
    h('span', { class: 'problems-file-name', text: name }),
    h('span', { class: 'muted', text: ` ${group.items.length}${group.build ? ' · compilação' : ''}` })));
  for (const d of group.items) {
    list.appendChild(h('div', {
      class: `problem ${d.severity}`,
      tabIndex: 0,
      title: d.message,
      onclick: () => {
        if (group.path) editor.openFile(group.path, { line: d.startLine, column: d.startColumn });
      },
      onkeydown: (event) => {
        if (event.key === 'Enter' && group.path) editor.openFile(group.path, { line: d.startLine, column: d.startColumn });
      },
    },
    h('span', { class: `sev ${d.severity}`, html: severityIcon(d.severity) }),
    h('span', { class: 'problem-msg', text: d.message }),
    h('span', { class: 'problem-id mono', text: d.id || '' }),
    h('span', { class: 'problem-pos mono', text: `(${d.startLine}, ${d.startColumn})` })));
  }
}

// ---------------------------------------------------------------- Eventos

const events = [];
const pausedBuffer = [];
let paused = false;
let pausedDropped = 0;

function buildEvents() {
  const list = h('div', { class: 'events-list' });
  const el = h('div', { class: 'panel-view events' },
    h('div', { class: 'events-head' },
      h('span', { text: 'Hora' }), h('span', { text: 'Tipo' }), h('span', { text: 'Origem → alvo' }), h('span', { text: 'Dados' })),
    list);

  const filter = h('input', {
    type: 'search',
    class: 'input small',
    placeholder: 'Filtrar tipo (ex.: entity.*, chat)',
    value: storageGet('mb.eventsFilter', ''),
    spellcheck: false,
    oninput: () => {
      storageSet('mb.eventsFilter', filter.value);
      rerenderEvents();
    },
  });

  const status = h('span', { class: 'muted events-status' });
  const pauseBtn = h('button', {
    type: 'button',
    class: 'btn small',
    onclick: () => setPaused(!paused),
  });

  const entityUpdates = h('input', {
    type: 'checkbox',
    checked: false,
    onchange: () => {
      rpc.request('events/configure', { includeEntityUpdates: entityUpdates.checked }).catch((e) => log('warning', 'studio', e.message));
    },
  });

  const tools = h('div', { class: 'tools' },
    status,
    filter,
    h('label', { class: 'check inline', title: 'Incluir entity.updated (muitos eventos)' }, entityUpdates, h('span', { text: 'entity.updated' })),
    pauseBtn,
    h('button', {
      type: 'button',
      class: 'icon-btn',
      title: 'Limpar',
      html: icons.trash,
      onclick: () => {
        events.length = 0;
        pausedBuffer.length = 0;
        pausedDropped = 0;
        rerenderEvents();
      },
    }));

  const view = { el, tools, list, filter, status, pauseBtn };
  updatePauseUi(view);
  return view;
}

function setPaused(value) {
  paused = value;
  if (!paused) {
    for (const e of pausedBuffer) pushEvent(e);
    pausedBuffer.length = 0;
    pausedDropped = 0;
    rerenderEvents();
  }

  updatePauseUi(views.events);
}

function updatePauseUi(view) {
  if (!view) return;
  clear(view.pauseBtn);
  view.pauseBtn.appendChild(h('span', { class: 'btn-icon', html: paused ? icons.play : icons.pause }));
  view.pauseBtn.appendChild(document.createTextNode(paused ? 'Continuar' : 'Pausar'));
  view.status.textContent = paused
    ? `pausado — ${pausedBuffer.length + pausedDropped} novo(s)`
    : plural(events.length, 'evento');
}

function pushEvent(e) {
  events.push(e);
  if (events.length > MAX_EVENTS) events.splice(0, events.length - MAX_EVENTS);
}

function matchesFilter(type, filterText) {
  const f = (filterText || '').trim().toLowerCase();
  if (!f) return true;
  return f.split(/[\s,;]+/).filter(Boolean).some((part) => {
    if (part.includes('*')) {
      const regex = new RegExp('^' + part.replace(/[.+?^${}()|[\]\\]/g, '\\$&').replace(/\*/g, '.*') + '$');
      return regex.test(type.toLowerCase());
    }

    return type.toLowerCase().includes(part);
  });
}

function eventRow(e) {
  const category = (e.type || '').split('.')[0];
  const data = Object.entries(e.data || {}).map(([k, v]) => `${k}=${v}`).join('  ');
  return h('div', { class: 'event-row', title: e.text || '' },
    h('span', { class: 'time mono', text: e.time }),
    h('span', { class: `etype cat-${category} mono`, text: e.type }),
    h('span', { class: 'mono ellipsis', text: [e.source, e.target].filter(Boolean).join(' → ') }),
    h('span', { class: 'mono ellipsis', text: data }));
}

let pendingEventRows = [];
const flushEvents = rafThrottle(() => {
  const view = views.events;
  if (!view || view.el.hidden) {
    updatePauseUi(view);
    return;
  }

  if (!pendingEventRows.length) {
    updatePauseUi(view);
    return;
  }

  const atEnd = view.list.scrollTop + view.list.clientHeight >= view.list.scrollHeight - 24;
  const fragment = document.createDocumentFragment();
  for (const e of pendingEventRows) {
    if (matchesFilter(e.type, view.filter.value)) fragment.appendChild(eventRow(e));
  }

  pendingEventRows = [];
  view.list.appendChild(fragment);
  while (view.list.childElementCount > MAX_EVENTS) view.list.removeChild(view.list.firstElementChild);
  if (atEnd) view.list.scrollTop = view.list.scrollHeight;
  updatePauseUi(view);
});

function rerenderEvents() {
  const view = views.events;
  if (!view) return;
  clear(view.list);
  pendingEventRows = events.slice();
  flushEvents();
}

/** Lote de eventos do .NET (notificação events/batch). */
export function appendEvents(batch) {
  if (!batch) return;
  const incoming = batch.events || [];
  if (paused) {
    for (const e of incoming) pausedBuffer.push(e);
    if (pausedBuffer.length > MAX_EVENTS) {
      pausedDropped += pausedBuffer.length - MAX_EVENTS;
      pausedBuffer.splice(0, pausedBuffer.length - MAX_EVENTS);
    }

    updatePauseUi(views.events);
    return;
  }

  for (const e of incoming) {
    pushEvent(e);
    pendingEventRows.push(e);
  }

  if (pendingEventRows.length > MAX_EVENTS) pendingEventRows.splice(0, pendingEventRows.length - MAX_EVENTS);
  flushEvents();
}
