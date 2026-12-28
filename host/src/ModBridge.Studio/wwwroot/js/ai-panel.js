// Painel IA (embaixo, ao lado de Console/Problemas/Eventos), com duas vistas:
//   Chamadas — rastro das chamadas à IA local (ai/trace): hora, origem, perfil → modelo, resultado, ms, tokens; ao
//              expandir: system, contexto, prompt, miniatura do print, resposta, ferramentas e métricas.
//   Cérebros — cérebros do projeto em execução (run/brains): iniciar/parar/acordar/"só registrar" e a última decisão,
//              ao vivo pelos ciclos (run/brainCycle).

import * as rpc from './rpc.js';
import { state, on } from './state.js';
import { icons } from './icons.js';
import { h, clear, formatTime, errorMessage, plural, rafThrottle, debounce, storageGet, storageSet, relativeTo, isInside } from './util.js';
import { go } from './pages.js';
import * as editor from './editor.js';
import * as dialogs from './dialogs.js';
import { providerLabel } from './ai.js';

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
const VIEWS = ['calls', 'brains'];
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
  const el = h('div', { class: 'panel-view ai-panel' }, callsView, brainsView);

  const callsBtn = h('button', { type: 'button', class: 'btn small seg', text: 'Chamadas', onclick: () => setView('calls') });
  const brainsBtn = h('button', { type: 'button', class: 'btn small seg', text: 'Cérebros', onclick: () => setView('brains') });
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
    onclick: () => loadBrains(),
  });
  const dialogBtn = h('button', {
    type: 'button',
    class: 'btn small',
    title: 'Ligar a IA, escolher a padrão e testar',
    onclick: () => go('ia'),
  }, h('span', { class: 'btn-icon', html: icons.ai }), 'Tela IA');

  const tools = h('div', { class: 'tools' },
    h('div', { class: 'seg-group' }, callsBtn, brainsBtn),
    status, filter, clearBtn, refreshBtn, dialogBtn);

  ui = {
    el, tools, callsView, brainsView, callsList, brainsList,
    callsBtn, brainsBtn, status, filter, clearBtn, refreshBtn,
  };
  setView(view, false);

  // Cérebros: a lista muda quando a execução começa/para (F5 ou projeto ativo) e a cada compilação.
  const reloadBrains = debounce(() => loadBrains(), 400);
  on('run', reloadBrains);
  on('runtime', reloadBrains);
  on('aiShowCall', (id) => showCall(id));

  loadTrace();
  loadBrains();
  return { el, tools, onShow };
}

function onShow() {
  resetUnseen();
  if (view === 'calls') renderCalls();
  else loadBrains();
}

function setView(next, persist = true) {
  view = VIEWS.includes(next) ? next : 'calls';
  if (persist) storageSet('mb.aiView', view);
  if (!ui) return;
  ui.callsView.hidden = view !== 'calls';
  ui.brainsView.hidden = view !== 'brains';
  ui.callsBtn.classList.toggle('active', view === 'calls');
  ui.brainsBtn.classList.toggle('active', view === 'brains');
  ui.filter.hidden = view !== 'calls';
  ui.clearBtn.hidden = view !== 'calls';
  ui.refreshBtn.hidden = view === 'calls';
  if (view === 'calls') renderCalls();
  else renderBrains();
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
        : 'Nenhuma chamada à IA ainda. Elas aparecem aqui quando um script, um cérebro ou um teste usa a IA (com o rastro ligado no projeto).',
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

/** Mostra uma chamada (ex.: "Ver no painel IA" de um teste). */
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
    return `Projeto ativo em segundo plano: ${rt.agentProjectName || rt.activeProjectName || ''}${rt.agentSessionId ? ` (sessão ${rt.agentSessionId})` : ''}.`;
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
