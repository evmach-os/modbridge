// Painel IA (embaixo, ao lado de Console/Problemas/Eventos), com três vistas:
//   Chamadas — rastro das chamadas à IA local (ai/trace): hora, origem, perfil → modelo, resultado, ms, tokens; ao
//              expandir: system, contexto, prompt, miniatura do print, resposta, ferramentas e métricas.
//   Cérebros — cérebros do projeto em execução (run/brains): iniciar/parar/acordar/"só registrar" e a última decisão,
//              ao vivo pelos ciclos (run/brainCycle).
//   Memória  — memória dos personagens do projeto aberto (memory/*, ctx.Memory): lista por mundo (a global à parte)
//              → resumo, fatos, relações e episódios; apagar um item, limpar a memória. Ao vivo com o projeto rodando
//              (atualiza a cada 3 s com a aba visível); parado, lida do disco. "Onde fica" (JSON/SQLite + caminho) e
//              "Abrir a pasta/o arquivo" (project/openDataFolder). showMemoryView() é o atalho da barra e do explorador.

import * as rpc from './rpc.js';
import { state, on } from './state.js';
import { icons } from './icons.js';
import { h, clear, formatTime, errorMessage, plural, rafThrottle, debounce, storageGet, storageSet, relativeTo, isInside } from './util.js';
import * as editor from './editor.js';
import * as dialogs from './dialogs.js';
import { openAiDialog, providerLabel } from './ai.js';
import * as commands from './commands.js';

const MAX_CALLS = 300;
/** Só as últimas chamadas guardam a miniatura (a imagem em base64 é grande). */
const KEEP_IMAGES = 30;

const OUTCOME_LABEL = {
  ok: 'ok',
  fallback: 'reserva',
  error: 'erro',
  cancelled: 'cancelada',
  timeout: 'tempo esgotado',
  unavailable: 'motor fechado',
  rateLimited: 'limite/min',
};

const KIND_LABEL = {
  ask: 'pergunta',
  decide: 'decisão',
  stream: 'stream',
  vote: 'votação',
  route: 'roteador',
  brain: 'cérebro',
  tools: 'ferramentas',
};

const CYCLE_LABEL = {
  acted: 'agiu',
  dryRun: 'só registrou',
  skipped: 'pulou',
  fallback: 'reserva',
  noAction: 'sem ação',
  error: 'erro',
  cancelled: 'cancelado',
  rateLimited: 'limite/min',
};

const TRIGGER_LABEL = { start: 'início', timer: 'ritmo', event: 'evento', manual: 'acordado' };

/** Chamadas (mais antigas primeiro). */
const calls = [];
const expanded = new Set();
let brains = [];
let brainsError = '';
let brainsLoaded = false;
/** Último ciclo de cada cérebro (run/brainCycle): nome → ciclo. */
const lastCycles = new Map();
const VIEWS = ['calls', 'brains', 'memory'];
let view = VIEWS.includes(storageGet('mb.aiView', 'calls')) ? storageGet('mb.aiView', 'calls') : 'calls';
let unseen = 0;
let unseenErrors = 0;
let hooks = { setCount: () => {}, show: () => {}, isActive: () => false };
let ui = null;

/**
 * Monta o painel. panelHooks: {setCount(count, kind), show(), isActive()} (do panels.js).
 * @returns {{el: HTMLElement, tools: HTMLElement, onShow: () => void}}
 */
export function buildAiPanel(panelHooks) {
  hooks = { ...hooks, ...panelHooks };

  const callsList = h('div', { class: 'ai-calls-list' });
  const callsView = h('div', { class: 'ai-view' },
    h('div', { class: 'ai-call-line ai-call-head' },
      h('span', { text: 'Hora' }),
      h('span', { text: 'Origem' }),
      h('span', { text: 'Perfil → modelo' }),
      h('span', { text: 'Resultado' }),
      h('span', { text: 'ms' }),
      h('span', { text: 'Tokens' }),
      h('span', { text: 'Resposta' })),
    callsList);
  const brainsList = h('div', { class: 'ai-brains-list' });
  const brainsView = h('div', { class: 'ai-view' }, brainsList);
  const memoryInfoEl = h('div', { class: 'ai-memory-info' });
  const memoryListEl = h('div', { class: 'ai-memory-list', attrs: { role: 'list' } });
  const memoryDetailEl = h('div', { class: 'ai-memory-detail' });
  const memoryView = h('div', { class: 'ai-view' }, memoryInfoEl, h('div', { class: 'ai-memory' }, memoryListEl, memoryDetailEl));
  const el = h('div', { class: 'panel-view ai-panel' }, callsView, brainsView, memoryView);

  const callsBtn = h('button', { type: 'button', class: 'btn small seg', text: 'Chamadas', onclick: () => setView('calls') });
  const brainsBtn = h('button', { type: 'button', class: 'btn small seg', text: 'Cérebros', onclick: () => setView('brains') });
  const memoryBtn = h('button', {
    type: 'button',
    class: 'btn small seg',
    text: 'Memória',
    title: 'Memória dos personagens do projeto (ctx.Memory)',
    onclick: () => setView('memory'),
  });
  const status = h('span', { class: 'muted events-status' });
  const filter = h('input', {
    type: 'search',
    class: 'input small',
    placeholder: 'Filtrar (origem, perfil, modelo, texto)',
    value: storageGet('mb.aiFilter', ''),
    spellcheck: false,
    oninput: () => {
      storageSet('mb.aiFilter', filter.value);
      renderCalls();
    },
  });
  const clearBtn = h('button', {
    type: 'button',
    class: 'icon-btn',
    title: 'Limpar as chamadas',
    html: icons.trash,
    onclick: async () => {
      calls.length = 0;
      expanded.clear();
      resetUnseen();
      renderCalls();
      try {
        await rpc.request('ai/clearTrace');
      } catch (error) {
        dialogs.toast(errorMessage(error), 'warning');
      }
    },
  });
  const refreshBtn = h('button', {
    type: 'button',
    class: 'icon-btn',
    title: 'Atualizar a lista de cérebros',
    html: icons.refresh,
    onclick: () => (view === 'memory' ? loadMemory() : loadBrains()),
  });
  const dialogBtn = h('button', {
    type: 'button',
    class: 'btn small',
    title: 'Motor, placas, modelos, perfis e teste',
    onclick: () => openAiDialog(),
  }, h('span', { class: 'btn-icon', html: icons.ai }), 'IA e modelos…');

  const tools = h('div', { class: 'tools' },
    h('div', { class: 'seg-group' }, callsBtn, brainsBtn, memoryBtn),
    status, filter, clearBtn, refreshBtn, dialogBtn);

  ui = {
    el, tools, callsView, brainsView, memoryView, callsList, brainsList,
    memoryInfo: memoryInfoEl, memoryList: memoryListEl, memoryDetail: memoryDetailEl,
    callsBtn, brainsBtn, memoryBtn, status, filter, clearBtn, refreshBtn,
  };
  memoryProject = state.project ? state.project.directory : null;
  setView(view, false);

  // Cérebros: a lista muda quando a execução começa/para (F5 ou projeto ativo) e a cada compilação.
  const reloadBrains = debounce(() => loadBrains(), 400);
  on('run', reloadBrains);
  on('runtime', reloadBrains);
  on('aiShowCall', (id) => showCall(id));

  // Memória: outro projeto aberto = outra memória; começou/parou de rodar = muda a fonte (ao vivo × disco).
  const reloadMemory = debounce(() => reloadMemoryIfVisible(), 400);
  on('project', (info) => {
    const directory = info ? info.directory : null;
    if (directory !== memoryProject) {
      memoryProject = directory;
      memorySelected = null;
      memoryDetail = null;
      memoryStale = true;
    }

    reloadMemory();
  });
  on('run', reloadMemory);
  on('runtime', reloadMemory);
  setInterval(autoRefreshMemory, MEMORY_REFRESH_MS);

  loadTrace();
  loadBrains();
  return { el, tools, onShow };
}

/** Troca para a vista Memória (botão Memória da barra, explorador "Dados do personagem"); quem chama mostra o painel. */
export function showMemoryView() {
  if (!ui) return;
  storageSet('mb.aiView', 'memory');
  if (view !== 'memory') setView('memory', false);
}

function onShow() {
  resetUnseen();
  if (view === 'calls') renderCalls();
  else if (view === 'brains') loadBrains();
  else loadMemory();
}

function setView(next, persist = true) {
  view = VIEWS.includes(next) ? next : 'calls';
  if (persist) storageSet('mb.aiView', view);
  if (!ui) return;
  ui.callsView.hidden = view !== 'calls';
  ui.brainsView.hidden = view !== 'brains';
  ui.memoryView.hidden = view !== 'memory';
  ui.callsBtn.classList.toggle('active', view === 'calls');
  ui.brainsBtn.classList.toggle('active', view === 'brains');
  ui.memoryBtn.classList.toggle('active', view === 'memory');
  ui.filter.hidden = view !== 'calls';
  ui.clearBtn.hidden = view !== 'calls';
  ui.refreshBtn.hidden = view === 'calls';
  ui.refreshBtn.title = view === 'memory' ? 'Atualizar a memória' : 'Atualizar a lista de cérebros';
  if (view === 'calls') renderCalls();
  else if (view === 'brains') renderBrains();
  else if (persist || memoryStale) loadMemory();
  else renderMemory();
}

function resetUnseen() {
  unseen = 0;
  unseenErrors = 0;
  hooks.setCount(0);
}

// ---------------------------------------------------------------- Chamadas

async function loadTrace() {
  try {
    const list = await rpc.request('ai/trace', { max: 200 });
    const known = new Set(calls.map((c) => c.id));
    for (const c of list || []) {
      if (!known.has(c.id)) calls.push(c);
    }

    calls.sort((a, b) => a.id - b.id);
    trimCalls();
    renderCalls();
  } catch (error) {
    console.warn('ai/trace', error);
  }
}

function trimCalls() {
  if (calls.length > MAX_CALLS) calls.splice(0, calls.length - MAX_CALLS);
  for (let i = 0; i < calls.length - KEEP_IMAGES; i++) {
    if (calls[i].image) calls[i] = { ...calls[i], image: null };
  }
}

/** Notificação ai/trace: chamadas novas. */
export function onTrace(batch) {
  if (!batch) return;
  const incoming = batch.calls || [];
  if (!incoming.length) return;
  const known = new Set(calls.map((c) => c.id));
  for (const c of incoming) {
    if (known.has(c.id)) continue;
    calls.push(c);
    if (!hooks.isActive() || view !== 'calls') {
      unseen++;
      if (isFailure(c.outcome)) unseenErrors++;
    }
  }

  trimCalls();
  if (unseen) hooks.setCount(unseen, unseenErrors ? 'error' : '');
  renderCalls();
}

function isFailure(outcome) {
  return outcome === 'error' || outcome === 'timeout' || outcome === 'unavailable';
}

function matches(c, filterText) {
  const f = (filterText || '').trim().toLowerCase();
  if (!f) return true;
  const hay = [c.source, c.profile, c.model, c.kind, c.tag, c.outcome, c.prompt, c.response, c.error]
    .filter(Boolean).join('\n').toLowerCase();
  return f.split(/\s+/).filter(Boolean).every((part) => hay.includes(part));
}

const renderCalls = rafThrottle(() => {
  if (!ui || view !== 'calls') return;
  const list = ui.callsList;
  const atEnd = list.scrollTop + list.clientHeight >= list.scrollHeight - 24;
  clear(list);
  const visible = calls.filter((c) => matches(c, ui.filter.value));
  if (!visible.length) {
    list.appendChild(h('div', {
      class: 'empty',
      text: calls.length
        ? 'Nenhuma chamada com esse filtro.'
        : 'Nenhuma chamada à IA ainda. Elas aparecem aqui quando um script, um cérebro ou "Testar perfil" usa a IA local (rastro ligado no perfil do projeto).',
    }));
  }

  const fragment = document.createDocumentFragment();
  for (const c of visible) fragment.appendChild(callRow(c));
  list.appendChild(fragment);
  if (atEnd) list.scrollTop = list.scrollHeight;
  ui.status.textContent = plural(calls.length, 'chamada');
});

function tokensText(c) {
  if (c.promptTokens === null || c.promptTokens === undefined) return '';
  return `${c.promptTokens} → ${c.generatedTokens ?? 0}`;
}

/** Custo em US$ de uma chamada online ("" = local ou desconhecido). */
function costText(c) {
  const n = Number(c.costUsd);
  if (!c.costUsd || !Number.isFinite(n) || n <= 0) return '';
  return `US$ ${n.toLocaleString('pt-BR', { minimumFractionDigits: 2, maximumFractionDigits: n < 0.01 ? 5 : 4 })}`;
}

function preview(c) {
  const text = c.error || c.response || '';
  return text.replace(/\s+/g, ' ').slice(0, 300);
}

function callRow(c) {
  const isOpen = expanded.has(c.id);
  const toggle = () => {
    if (expanded.has(c.id)) expanded.delete(c.id); else expanded.add(c.id);
    renderCalls();
  };

  const row = h('div', { class: `ai-call${isOpen ? ' expanded' : ''}`, dataset: { id: String(c.id) } },
    h('div', {
      class: 'ai-call-line',
      tabIndex: 0,
      attrs: { role: 'button', 'aria-expanded': isOpen ? 'true' : 'false' },
      onclick: toggle,
      onkeydown: (event) => {
        if (event.key === 'Enter' || event.key === ' ') {
          event.preventDefault();
          toggle();
        }
      },
    },
    h('span', { class: 'mono muted', text: formatTime(c.time) }),
    h('span', { class: 'ellipsis', text: c.source || '—', title: c.source || '' }),
    h('span', { class: 'ellipsis', title: `${c.profile} → ${c.model}${c.provider ? ` (online: ${providerLabel(c.provider)}${costText(c) ? ', ' + costText(c) : ''})` : ''}` },
      c.provider ? h('span', { class: 'badge online', text: providerLabel(c.provider) }) : null,
      `${c.provider ? ' ' : ''}${c.profile || '—'} → ${c.model || 'padrão'}`),
    h('span', null, h('span', { class: `badge outcome-${c.outcome}`, text: OUTCOME_LABEL[c.outcome] || c.outcome || '' })),
    h('span', { class: 'mono', text: String(c.elapsedMs ?? '') }),
    h('span', { class: 'mono muted', text: tokensText(c), title: 'tokens do prompt → tokens gerados' }),
    h('span', { class: `ellipsis${c.error ? ' error-text' : ''}`, text: preview(c), title: preview(c) })));
  if (isOpen) row.appendChild(callDetails(c));
  return row;
}

function block(label, text, extraClass) {
  const value = text === null || text === undefined ? '' : String(text);
  return h('div', { class: 'ai-detail' },
    h('div', { class: 'field-label', text: label }),
    value
      ? h('pre', { class: `ai-pre${extraClass ? ' ' + extraClass : ''}`, text: value })
      : h('div', { class: 'muted small', text: '(vazio)' }));
}

function callDetails(c) {
  const meta = [
    `tipo: ${KIND_LABEL[c.kind] || c.kind || '—'}`,
    c.tag ? `marca: ${c.tag}` : null,
    c.sessionId ? `sessão: ${c.sessionId}` : null,
    `imagens: ${c.imageCount || 0}`,
    c.provider ? `online: ${providerLabel(c.provider)} (os dados saíram do computador)` : null,
    c.provider ? `custo: ${costText(c) || 'desconhecido'}` : null,
    `id: ${c.id}`,
  ].filter(Boolean).join(' · ');

  const children = [h('div', { class: 'muted small', text: meta })];
  if (c.error) children.push(block('Erro', c.error, 'error-text'));
  children.push(block('System', c.system));
  children.push(block('Contexto', c.context));
  children.push(block('Prompt', c.prompt));

  if (typeof c.image === 'string' && c.image.startsWith('data:image/')) {
    children.push(h('div', { class: 'ai-detail' },
      h('div', { class: 'field-label', text: 'Print enviado' }),
      h('img', {
        class: 'ai-thumb',
        src: c.image,
        alt: 'Imagem enviada ao modelo',
        title: 'Clique para ampliar',
        onclick: (event) => {
          event.stopPropagation();
          openImage(c.image);
        },
      })));
  } else if (c.imageCount) {
    children.push(h('div', { class: 'field-hint', text: `${plural(c.imageCount, 'imagem enviada', 'imagens enviadas')} (a miniatura só fica guardada nas últimas chamadas).` }));
  }

  children.push(block('Resposta', c.response));
  if (c.thinking) children.push(block('Pensamento', c.thinking));

  const tools = c.toolCalls || [];
  if (tools.length) {
    children.push(h('div', { class: 'ai-detail' },
      h('div', { class: 'field-label', text: `Ferramentas (${tools.length})` }),
      h('div', { class: 'ai-tools' },
        h('div', { class: 'ai-tool ai-tool-head' },
          h('span', { text: 'Ferramenta' }), h('span', { text: 'Argumentos' }), h('span', { text: 'Resultado' }), h('span', { text: 'ms' })),
        tools.map((t) => h('div', { class: `ai-tool${t.error ? ' error' : ''}` },
          h('span', { class: 'mono', text: t.name + (t.executed ? '' : ' (simulada)') }),
          h('span', { class: 'mono ellipsis', text: t.argumentsJson || '', title: t.argumentsJson || '' }),
          h('span', { class: `mono ellipsis${t.error ? ' error-text' : ''}`, text: t.error || t.result || '', title: t.error || t.result || '' }),
          h('span', { class: 'mono', text: String(t.elapsedMs ?? '') }))))));
  }

  const metrics = [
    c.promptTokens !== null && c.promptTokens !== undefined ? `tokens do prompt: ${c.promptTokens}` : null,
    c.generatedTokens !== null && c.generatedTokens !== undefined ? `tokens gerados: ${c.generatedTokens}` : null,
    c.ttftMs !== null && c.ttftMs !== undefined ? `1º token: ${c.ttftMs} ms` : null,
    `total: ${c.elapsedMs} ms`,
  ].filter(Boolean).join(' · ');
  children.push(h('div', { class: 'ai-detail' }, h('div', { class: 'field-label', text: 'Métricas' }), h('div', { class: 'mono small', text: metrics })));

  return h('div', { class: 'ai-call-details' }, children);
}

function openImage(src) {
  dialogs.modal({
    title: 'Print enviado ao modelo',
    body: h('div', { class: 'ai-image-view' }, h('img', { src, alt: 'Imagem enviada ao modelo' })),
    width: 1000,
    className: 'modal-large',
    buttons: [{ label: 'Fechar', value: null, primary: true }],
  });
}

/** Mostra uma chamada (ex.: "Ver no painel IA" do Testar perfil). */
function showCall(id) {
  if (!id) return;
  hooks.show();
  setView('calls');
  expanded.add(id);
  if (!calls.some((c) => c.id === id)) {
    // O lote do rastro pode chegar depois da resposta do teste: pede a lista de novo.
    loadTrace().then(() => scrollToCall(id));
  } else {
    renderCalls();
    requestAnimationFrame(() => scrollToCall(id));
  }
}

function scrollToCall(id) {
  if (!ui) return;
  requestAnimationFrame(() => {
    const row = ui.callsList.querySelector(`.ai-call[data-id="${String(Number(id))}"]`);
    if (row) row.scrollIntoView({ block: 'nearest' });
  });
}

// ---------------------------------------------------------------- Cérebros

async function loadBrains() {
  try {
    brains = (await rpc.request('run/brains')) || [];
    brainsError = '';
  } catch (error) {
    brains = [];
    brainsError = errorMessage(error);
  }

  brainsLoaded = true;
  renderBrains();
}

/** Lista de cérebros mudou por fora (ex.: compilação nova): recarrega. */
export function refreshBrains() {
  loadBrains();
}

/** Notificação run/brainCycle: atualiza a linha do cérebro (última decisão, ciclos). */
export function onBrainCycle(cycle) {
  if (!cycle || !cycle.brain) return;
  lastCycles.set(cycle.brain, cycle);
  const brain = brains.find((b) => b.name === cycle.brain);
  if (!brain) {
    reloadSoon();
    return;
  }

  brain.cycles = Math.max(brain.cycles || 0, cycle.number || 0);
  brain.lastCycleAtMs = cycle.time || Date.now();
  brain.lastOutcome = cycle.outcome;
  if (cycle.decision !== null && cycle.decision !== undefined) brain.lastDecision = cycle.decision;
  renderBrains();
}

const reloadSoon = debounce(() => loadBrains(), 500);

function runningSource() {
  const run = state.run || {};
  if (run.state === 'running') {
    return `Execução pelo Studio (F5)${run.sessionId ? ` na sessão ${run.sessionId}` : ''}.`;
  }

  const rt = state.runtime;
  if (rt && rt.agentState === 'running') {
    return `Projeto ativo em segundo plano: ${rt.activeProjectName || rt.activeProject || ''}${rt.agentSessionId ? ` (sessão ${rt.agentSessionId})` : ''}.`;
  }

  return null;
}

const renderBrains = rafThrottle(() => {
  if (!ui || view !== 'brains') return;
  const list = ui.brainsList;
  clear(list);
  const source = runningSource();
  if (source) list.appendChild(h('div', { class: 'muted small', text: source }));
  if (brainsError) list.appendChild(h('div', { class: 'error-text small', text: brainsError }));
  if (!brains.length) {
    list.appendChild(h('div', {
      class: 'empty',
      text: !brainsLoaded
        ? 'Carregando…'
        : source
          ? 'Nenhum cérebro no projeto em execução. Crie um em "Novo arquivo" → Cérebro (pasta Cerebros/).'
          : 'Nada em execução: execute o projeto (F5) ou rode o projeto ativo para ver os cérebros.',
    }));
  }

  for (const b of brains) list.appendChild(brainRow(b));
  ui.status.textContent = plural(brains.length, 'cérebro');
});

function brainMeta(b) {
  const parts = [];
  parts.push(`perfil: ${b.profile || 'padrão do projeto'}`);
  parts.push(b.everyMs > 0 ? `a cada ${b.everyMs >= 1000 ? `${(b.everyMs / 1000).toLocaleString('pt-BR')} s` : `${b.everyMs} ms`}` : 'só por evento/manual');
  if ((b.wakeOn || []).length) parts.push(`acorda com: ${b.wakeOn.join(', ')}`);
  parts.push(plural(b.cycles || 0, 'ciclo'));
  return parts.join(' · ');
}

function brainRow(b) {
  const control = async (action) => {
    try {
      brains = (await rpc.request('run/brainControl', { name: b.name, action })) || [];
      brainsError = '';
    } catch (error) {
      dialogs.toast(errorMessage(error), 'error', 6000);
    }

    renderBrains();
  };

  const dryRun = h('input', {
    type: 'checkbox',
    checked: !!b.dryRun,
    onchange: () => control(dryRun.checked ? 'dryRunOn' : 'dryRunOff'),
  });

  const cycle = lastCycles.get(b.name);
  const last = [];
  if (b.lastCycleAtMs) last.push(h('span', { class: 'mono muted', text: formatTime(b.lastCycleAtMs).slice(0, 8) }));
  if (b.lastOutcome) last.push(h('span', { class: `badge cycle-${b.lastOutcome}`, text: CYCLE_LABEL[b.lastOutcome] || b.lastOutcome }));
  if (cycle && cycle.number === b.cycles) {
    const trigger = TRIGGER_LABEL[cycle.triggerKind] || cycle.triggerKind || '';
    last.push(h('span', { class: 'muted small', text: `${trigger}${cycle.eventType ? ` (${cycle.eventType})` : ''} · pensou ${cycle.thinkMs} ms · agiu ${cycle.actMs} ms` }));
  }

  const decision = b.lastDecision || '';
  const root = state.project ? state.project.directory : null;
  const file = b.file && root && isInside(root, b.file)
    ? h('a', {
      class: 'file-link small',
      href: '#',
      text: relativeTo(root, b.file),
      onclick: (event) => {
        event.preventDefault();
        editor.openFile(b.file);
      },
    })
    : null;

  return h('div', { class: `ai-brain${b.running ? ' running' : ''}` },
    h('div', { class: 'ai-brain-head' },
      h('span', { class: 'row-icon kind-brain', html: icons.brain }),
      h('span', { class: 'ai-brain-name', text: b.name }),
      h('span', { class: `badge ${b.running ? 'ok' : ''}`, text: b.running ? 'rodando' : 'parado' }),
      b.dryRun ? h('span', { class: 'badge warn', text: 'só registrar' }) : null,
      h('span', { class: 'muted small ellipsis grow', text: brainMeta(b), title: brainMeta(b) }),
      h('button', {
        type: 'button',
        class: `btn small${b.running ? '' : ' primary'}`,
        text: b.running ? 'Parar' : 'Iniciar',
        onclick: () => control(b.running ? 'stop' : 'start'),
      }),
      h('button', {
        type: 'button',
        class: 'btn small',
        text: 'Acordar',
        title: 'Roda um ciclo agora',
        disabled: !b.running,
        onclick: () => control('wake'),
      }),
      h('label', { class: 'check inline', title: 'Decide e registra, sem agir no jogo (dry run)' }, dryRun, h('span', { text: 'só registrar' }))),
    b.description || file
      ? h('div', { class: 'row muted small' }, b.description ? h('span', { class: 'ellipsis grow', text: b.description }) : null, file)
      : null,
    h('div', { class: 'ai-brain-last' },
      h('span', { class: 'field-label', text: 'Última decisão' }),
      last,
      decision
        ? h('span', { class: 'mono ellipsis grow', text: decision, title: decision })
        : h('span', { class: 'muted small', text: b.cycles ? '(sem decisão)' : 'ainda não rodou' })));
}

// ---------------------------------------------------------------- Memória

/** Com o projeto rodando e a aba visível, a memória é relida a cada 3 s. */
const MEMORY_REFRESH_MS = 3000;

const EMPTY_MEMORY = { projectDirectory: null, source: 'none', storage: null, location: null, memories: [], warning: null };

/** Último memory/list. */
let memory = EMPTY_MEMORY;
/** Memória escolhida ({world, name}) e o detalhe dela (memory/get). */
let memorySelected = null;
let memoryDetail = null;
let memoryError = '';
let memoryLoaded = false;
/** A lista precisa ser relida quando a aba aparecer (projeto mudou, execução começou/parou). */
let memoryStale = true;
let memoryLoading = false;
let memoryReloadPending = false;
/** Pasta do projeto da memória mostrada (outro projeto = esquece a escolha). */
let memoryProject = null;
/** Assinatura do último conteúdo desenhado (a atualização automática só redesenha se algo mudou). */
let memorySignature = '';

function memoryVisible() {
  return !!ui && view === 'memory' && hooks.isActive();
}

function reloadMemoryIfVisible() {
  if (memoryVisible()) loadMemory();
  else memoryStale = true;
}

function autoRefreshMemory() {
  if (!memoryVisible() || document.hidden) return;
  if (memory.source === 'running') loadMemory();
  else refreshAgo();
}

function sameMemory(a, b) {
  return !!a && !!b
    && String(a.world || '').toLowerCase() === String(b.world || '').toLowerCase()
    && String(a.name || '').toLowerCase() === String(b.name || '').toLowerCase();
}

/** Relê a lista (e o detalhe escolhido). Uma de cada vez; pedidos no meio viram uma nova leitura no fim. */
async function loadMemory() {
  if (memoryLoading) {
    memoryReloadPending = true;
    return;
  }

  memoryLoading = true;
  try {
    const list = (await rpc.request('memory/list')) || EMPTY_MEMORY;
    memory = { ...EMPTY_MEMORY, ...list, memories: list.memories || [] };
    memoryError = '';
    const still = memorySelected ? memory.memories.find((m) => sameMemory(m, memorySelected)) : null;
    if (!still) {
      memorySelected = null;
      memoryDetail = null;
    } else {
      const target = { world: still.world, name: still.name };
      memorySelected = target;
      const detail = await rpc.request('memory/get', target);
      if (memorySelected === target) {
        memoryDetail = detail || null;
        if (!detail) memorySelected = null;
      }
    }
  } catch (error) {
    memoryError = errorMessage(error);
  } finally {
    memoryLoading = false;
  }

  memoryLoaded = true;
  memoryStale = false;
  renderMemoryIfChanged();
  if (memoryReloadPending) {
    memoryReloadPending = false;
    loadMemory();
  }
}

/** Escolhe uma memória da lista e carrega o detalhe. */
async function selectMemory(m) {
  const target = { world: m.world, name: m.name };
  memorySelected = target;
  memoryDetail = null;
  if (ui) ui.memoryDetail.scrollTop = 0;
  renderMemory();
  try {
    const detail = await rpc.request('memory/get', target);
    if (memorySelected !== target) return;
    memoryDetail = detail || null;
    if (!detail) {
      memorySelected = null;
      loadMemory();
    }
  } catch (error) {
    if (memorySelected !== target) return;
    memoryError = errorMessage(error);
  }

  renderMemory();
}

/** Apaga um item (memory/deleteFact, deleteEpisode, deleteRelationship) e relê. */
async function deleteMemoryItem(method, params) {
  try {
    const detail = await rpc.request(method, params);
    if (sameMemory(memorySelected, params)) {
      memoryDetail = detail || null;
      if (!detail) memorySelected = null;
    }

    memoryError = '';
  } catch (error) {
    dialogs.toast(errorMessage(error), 'error', 6000);
  }

  renderMemory();
  loadMemory();
}

/** "Limpar memória" (confirma antes): apaga do disco e, ao vivo, esvazia a memória que os scripts usam; sai da lista. */
async function clearMemory(d) {
  const where = d.isGlobal ? 'a memória global (vale para todos os mundos)' : `o mundo "${d.world}"`;
  const ok = await dialogs.confirmDialog({
    title: 'Limpar memória',
    message: `Apagar toda a memória de "${d.name}" para ${where}: resumo, fatos, relações e episódios? Não dá para desfazer.`,
    okLabel: 'Limpar memória',
    danger: true,
  });
  if (!ok) return;

  try {
    const list = await rpc.request('memory/clear', { world: d.world, name: d.name });
    if (list) memory = { ...EMPTY_MEMORY, ...list, memories: list.memories || [] };
    dialogs.toast(`Memória de "${d.name}" limpa.`, 'success');
  } catch (error) {
    dialogs.toast(errorMessage(error), 'error', 6000);
  }

  loadMemory();
}

// ---------------------------------------------------------------- Memória: desenho

/** "agora", "há 40 s", "há 5 min", "há 3 h", "há 2 dias", "em 10/12/2026". */
function ago(ms) {
  const seconds = Math.max(0, Math.round((Date.now() - Number(ms)) / 1000));
  if (seconds < 10) return 'agora';
  if (seconds < 60) return `há ${seconds} s`;
  const minutes = Math.round(seconds / 60);
  if (minutes < 60) return `há ${minutes} min`;
  const hours = Math.round(minutes / 60);
  if (hours < 24) return `há ${hours} h`;
  const days = Math.round(hours / 24);
  if (days < 30) return days === 1 ? 'há 1 dia' : `há ${days} dias`;
  return `em ${new Date(Number(ms)).toLocaleDateString('pt-BR')}`;
}

/** Texto "atualizado há…" que se atualiza sozinho (refreshAgo). */
function agoText(ms, prefix, extraClass) {
  if (ms === null || ms === undefined) return null;
  return h('span', {
    class: `muted small${extraClass ? ' ' + extraClass : ''}`,
    text: `${prefix}${ago(ms)}`,
    title: new Date(Number(ms)).toLocaleString('pt-BR'),
    dataset: { ago: String(ms), agoPrefix: prefix },
  });
}

function refreshAgo() {
  if (!ui) return;
  for (const el of ui.memoryView.querySelectorAll('[data-ago]')) {
    el.textContent = `${el.dataset.agoPrefix || ''}${ago(Number(el.dataset.ago))}`;
  }
}

function dateTime(ms) {
  return new Date(Number(ms)).toLocaleString('pt-BR', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit' });
}

function number(value, digits = 2) {
  return (Number(value) || 0).toLocaleString('pt-BR', { minimumFractionDigits: digits, maximumFractionDigits: digits });
}

function worldLabel(m) {
  return m.isGlobal ? 'Global (todos os mundos)' : `Mundo: ${m.world}`;
}

function memoryCounts(m) {
  return `${plural(m.facts || 0, 'fato')} · ${plural(m.episodes || 0, 'episódio')} · ${plural(m.relationships || 0, 'relação', 'relações')}`;
}

function memorySourceText() {
  if (memory.source === 'running') {
    return `Ao vivo: o projeto está rodando no Studio (atualiza a cada ${MEMORY_REFRESH_MS / 1000} s).`;
  }

  if (memory.source === 'disk') {
    return 'Do disco: o projeto está parado. Rode o projeto para ver ao vivo.';
  }

  return '';
}

/** "Onde fica: JSON (…) em .state/memoria" + "Abrir a pasta"/"Abrir o arquivo" (project/openDataFolder memory). */
function memoryWhereView() {
  if (memory.source === 'none' || !memory.location) return null;
  const sqlite = memory.storage === 'sqlite';
  const native = !!(state.project && state.project.native);
  return h('span', { class: 'ai-memory-where small' },
    h('span', { class: 'muted', text: `Onde fica: ${sqlite ? 'SQLite (um arquivo, memoria.db)' : 'JSON (um arquivo por personagem)'} em ` }),
    h('code', {
      class: 'ai-memory-path',
      text: memory.location,
      title: native
        ? 'O projeto usa um nativo: a memória fica na pasta de dados do ModBridge (nativos/<id>/.state), não na pasta do projeto.'
        : 'Relativo à pasta do projeto.',
    }),
    h('button', {
      type: 'button',
      class: 'link-btn small',
      text: sqlite ? 'Abrir o arquivo' : 'Abrir a pasta',
      title: 'Mostrar no Explorer do Windows (se ainda não há nada gravado, abre a pasta de dados)',
      onclick: () => commands.openDataFolder('memory'),
    }));
}

/** Redesenha só se a lista ou o detalhe mudaram (senão, só os "há…"). */
function renderMemoryIfChanged() {
  const signature = JSON.stringify([memory, memoryDetail, memorySelected, memoryError]);
  if (signature === memorySignature) {
    refreshAgo();
    return;
  }

  renderMemory();
}

const renderMemory = rafThrottle(() => {
  if (!ui || view !== 'memory') return;
  memorySignature = JSON.stringify([memory, memoryDetail, memorySelected, memoryError]);

  const info = ui.memoryInfo;
  clear(info);
  const sourceText = memorySourceText();
  if (sourceText) info.appendChild(h('span', { class: 'muted small', text: sourceText }));
  const where = memoryWhereView();
  if (where) info.appendChild(where);
  if (memory.warning) info.appendChild(h('span', { class: 'ai-memory-warning small', text: memory.warning }));
  if (memoryError) info.appendChild(h('span', { class: 'error-text small', text: memoryError }));
  info.hidden = !info.firstChild;

  const listEl = ui.memoryList;
  const listScroll = listEl.scrollTop;
  clear(listEl);
  const memories = memory.memories || [];
  if (!memories.length) {
    listEl.appendChild(h('div', {
      class: 'empty',
      text: !memoryLoaded
        ? 'Carregando…'
        : memory.source === 'none'
          ? 'Abra um projeto para ver a memória dos personagens.'
          : 'Nenhuma memória ainda. Rode o projeto (F5) para começar: ela aparece quando um script usa ctx.Memory("Nome") (ou a IA anota algo com as ferramentas de memória) e fica salva entre uma execução e outra.',
    }));
  }

  let currentWorld;
  for (const m of memories) {
    const groupKey = m.isGlobal ? '\u0000global' : m.world;
    if (groupKey !== currentWorld) {
      currentWorld = groupKey;
      listEl.appendChild(h('div', { class: 'ai-memory-world ellipsis', text: worldLabel(m), title: m.isGlobal ? 'ctx.Memory("Nome", global: true)' : m.world }));
    }

    listEl.appendChild(memoryItem(m));
  }

  listEl.scrollTop = listScroll;

  const detailEl = ui.memoryDetail;
  const detailScroll = detailEl.scrollTop;
  clear(detailEl);
  if (memoryDetail) {
    detailEl.appendChild(memoryDetailView(memoryDetail));
  } else if (memorySelected) {
    detailEl.appendChild(h('div', { class: 'empty', text: 'Carregando…' }));
  } else if (memories.length) {
    detailEl.appendChild(h('div', { class: 'empty', text: 'Escolha um personagem na lista para ver o resumo, os fatos, as relações e os episódios.' }));
  }

  detailEl.scrollTop = detailScroll;
  ui.status.textContent = plural(memories.length, 'memória', 'memórias');
});

function memoryItem(m) {
  const selected = sameMemory(m, memorySelected);
  const choose = () => selectMemory(m);
  return h('div', {
    class: `ai-memory-item${selected ? ' selected' : ''}`,
    tabIndex: 0,
    attrs: { role: 'listitem', 'aria-selected': selected ? 'true' : 'false' },
    onclick: choose,
    onkeydown: (event) => {
      if (event.key === 'Enter' || event.key === ' ') {
        event.preventDefault();
        choose();
      }
    },
  },
  h('div', { class: 'ai-memory-item-head' },
    h('span', { class: 'ai-memory-name ellipsis', text: m.name, title: m.name }),
    m.hasSummary ? h('span', { class: 'badge', text: 'resumo', title: 'Tem um resumo dos episódios antigos' }) : null),
  h('div', { class: 'muted small ellipsis', text: memoryCounts(m), title: memoryCounts(m) }),
  agoText(m.updatedAtMs, 'atualizado ') || h('div', { class: 'muted small', text: 'sem alterações' }));
}

function memorySection(title, count, content) {
  return h('div', { class: 'ai-memory-section' },
    h('div', { class: 'ai-memory-section-title' },
      h('span', { text: title }),
      count === null ? null : h('span', { class: 'panel-count', text: String(count) })),
    content);
}

function deleteButton(title, onclick) {
  return h('button', { type: 'button', class: 'icon-btn ai-memory-delete', title, html: icons.trash, onclick });
}

function factText(value) {
  if (value === null || value === undefined) return 'null';
  return typeof value === 'string' ? value : JSON.stringify(value);
}

function memoryDetailView(d) {
  const key = { world: d.world, name: d.name };
  const live = d.source === 'running';
  const facts = d.facts || [];
  const relationships = d.relationships || [];
  const episodes = d.episodes || [];

  const head = h('div', { class: 'ai-memory-head' },
    h('span', { class: 'ai-memory-title ellipsis', text: d.name, title: d.name }),
    h('span', { class: 'muted small ellipsis', text: d.isGlobal ? 'global (todos os mundos)' : `mundo ${d.world}`, title: d.world }),
    h('span', {
      class: `badge${live ? ' ok' : ''}`,
      text: live ? 'ao vivo' : 'do disco',
      title: live ? 'O projeto está rodando: apagar mexe na memória que os scripts estão usando' : 'O projeto está parado: lido do disco',
    }),
    agoText(d.updatedAtMs, 'atualizado ', 'grow') || h('span', { class: 'grow' }),
    h('button', {
      type: 'button',
      class: 'btn small danger',
      text: 'Limpar memória',
      title: 'Apaga o resumo, os fatos, as relações e os episódios deste personagem',
      onclick: () => clearMemory(d),
    }));

  const summary = d.summary
    ? h('div', { class: 'ai-memory-summary', text: d.summary })
    : h('div', { class: 'muted small', text: 'Sem resumo. Quando os episódios passam do limite, os mais antigos viram um resumo (feito pela IA local; sem ela, os menos importantes são cortados).' });

  const factRows = facts.length
    ? h('div', { class: 'ai-memory-table' }, facts.map((f) => {
      const text = factText(f.value);
      return h('div', { class: 'ai-memory-row ai-memory-fact' },
        h('span', { class: 'mono ai-memory-key ellipsis', text: f.key, title: f.key }),
        h('span', { class: 'mono ellipsis', text, title: text }),
        deleteButton(`Apagar o fato "${f.key}"`, () => deleteMemoryItem('memory/deleteFact', { ...key, key: f.key })));
    }))
    : h('div', { class: 'muted small', text: 'Nenhum fato (ctx.Memory(...).SetFact ou a ferramenta guardar_fato da IA).' });

  const relationshipRows = relationships.length
    ? h('div', { class: 'ai-memory-table' }, relationships.map((r) => relationshipRow(r, key)))
    : h('div', { class: 'muted small', text: 'Nenhuma relação (Adjust/Met ou a ferramenta opiniao da IA).' });

  const episodeRows = episodes.length
    ? h('div', { class: 'ai-memory-table' }, episodes.map((e) => episodeRow(e, key)))
    : h('div', { class: 'muted small', text: 'Nenhum episódio (Remember ou a ferramenta anotar da IA).' });

  return h('div', { class: 'ai-memory-card' },
    head,
    memorySection('Resumo', null, summary),
    memorySection('Fatos', facts.length, factRows),
    memorySection('Relações', relationships.length, relationshipRows),
    memorySection('Episódios (mais novos primeiro)', episodes.length, episodeRows));
}

/** Afinidade de -1 a 1: barra a partir do meio (verde para a direita, vermelha para a esquerda) + selo. */
function affinityView(value) {
  const v = Math.max(-1, Math.min(1, Number(value) || 0));
  const fill = h('span', { class: `ai-affinity-fill ${v >= 0 ? 'pos' : 'neg'}` });
  fill.style.left = `${v >= 0 ? 50 : 50 + v * 50}%`;
  fill.style.width = `${Math.abs(v) * 50}%`;
  const kind = v >= 0.15 ? 'ok' : v <= -0.15 ? 'affinity-neg' : '';
  const word = v >= 0.6 ? 'amizade' : v >= 0.15 ? 'simpatia' : v <= -0.6 ? 'inimizade' : v <= -0.15 ? 'antipatia' : 'neutro';
  const text = `${v > 0 ? '+' : ''}${number(v)}`;
  return h('span', { class: 'ai-affinity-cell', title: `Afinidade ${text} (${word}; de -1 a 1)` },
    h('span', { class: 'ai-affinity' }, fill),
    h('span', { class: `badge mono ${kind}`, text }),
    h('span', { class: 'muted small', text: word }));
}

function relationshipRow(r, key) {
  const notes = (r.notes || []).join('\n');
  const meta = [plural(r.meetings || 0, 'encontro')];
  return h('div', { class: 'ai-memory-row ai-memory-relationship' },
    h('span', { class: 'ai-memory-key ellipsis', text: r.who, title: r.who }),
    affinityView(r.affinity),
    h('span', { class: 'muted small ellipsis', text: meta.join(' · ') }),
    agoText(r.lastSeenMs, 'visto ') || h('span', { class: 'muted small', text: 'nunca visto' }),
    h('span', { class: 'small ellipsis', text: (r.notes || []).slice(-1)[0] || '', title: notes }),
    deleteButton(`Apagar a relação com "${r.who}"`, () => deleteMemoryItem('memory/deleteRelationship', { ...key, who: r.who })));
}

function episodeRow(e, key) {
  const importance = Math.max(0, Math.min(1, Number(e.importance) || 0));
  const meta = [];
  if (e.kind) meta.push(h('span', { class: 'badge', text: e.kind, title: 'tipo' }));
  for (const about of e.about || []) meta.push(h('span', { class: 'badge ai-memory-about', text: about, title: 'sobre' }));
  meta.push(h('span', { class: 'ai-importance', title: `Importância ${number(importance)} (0 a 1)` },
    h('span', { class: 'ai-importance-fill', style: { width: `${Math.round(importance * 100)}%` } })));
  if (e.source) meta.push(h('span', { class: 'muted small', text: `por ${e.source}` }));
  if (e.gameDay !== null && e.gameDay !== undefined) meta.push(h('span', { class: 'muted small', text: `dia ${e.gameDay} do jogo` }));

  return h('div', { class: 'ai-memory-row ai-memory-episode' },
    h('span', { class: 'mono muted small', text: dateTime(e.time), title: `#${e.id}` }),
    h('div', { class: 'ai-memory-episode-body' },
      h('div', { class: 'ai-memory-episode-meta' }, meta),
      h('div', { class: 'ai-memory-text', text: e.text })),
    deleteButton('Apagar este episódio', () => deleteMemoryItem('memory/deleteEpisode', { ...key, id: e.id })));
}
