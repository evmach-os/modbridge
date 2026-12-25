// Desenho do painel "Planos" (plans-panel.js): o plano ativo de cada agente (passos e revisões do nível 4), Reflexões,
// Lições, Receitas e Histórico. Funções puras: recebem o retorno dos RPCs plans/* (docs/propostas/NIVEL-4-E-PLANOS.md
// §9.4) e um ctx com o estado da tela e as ações; devolvem o elemento.
// O contrato fixa os nomes de cima (agent, runId, plan, currentIndex, status, order, history, revisions; name,
// description, source, path); os de dentro (registro de passo, revisão, reflexão, lição) são lidos com tolerância:
// camelCase ou PascalCase, alguns nomes pt-BR, enum como texto ou número, instante em ms/segundos/ISO e duração em ms
// ou TimeSpan do .NET ("00:00:12.3456789"). Campo ausente vira "—" e toda lista tem um teto de itens desenhados.

import { h } from './util.js';
import { isNum, toMs, clock, dateTime, num, count, section } from './learning-views.js';

const MAX_RUNS = 20;
const MAX_STEPS = 80;
const MAX_REVISIONS = 30;
const MAX_REFLECTIONS = 200;
const MAX_LESSONS = 100;
const MAX_RECIPES = 200;
const MAX_HISTORY = 100;
const MAX_ARGS_TEXT = 140;

const svg = (body, size = 14) =>
  `<svg class="icon" viewBox="0 0 16 16" width="${size}" height="${size}" fill="none" stroke="currentColor" stroke-width="1.5" `
  + `stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${body}</svg>`;

/** Ícone do painel Planos (barra principal): lista com marcas de feito. */
export const PLANS_ICON =
  '<svg class="icon" viewBox="0 0 16 16" width="16" height="16" fill="none" stroke="currentColor" stroke-width="1.3" '
  + 'stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">'
  + '<path d="M1.8 3.6 3 4.8l2.2-2.3M1.8 8.1 3 9.3l2.2-2.3"/><circle cx="3.4" cy="12.9" r="1.2"/>'
  + '<path d="M7.5 3.8h6.7M7.5 8.3h6.7M7.5 12.9h4.5"/></svg>';

const STEP_ICON = {
  done: svg('<circle cx="8" cy="8" r="6.2"/><path d="M5.2 8.2 7.1 10.1 10.9 6"/>'),
  failed: svg('<circle cx="8" cy="8" r="6.2"/><path d="M5.8 5.8l4.4 4.4M10.2 5.8l-4.4 4.4"/>'),
  skipped: svg('<circle cx="8" cy="8" r="6.2" stroke-dasharray="2.2 2"/><path d="M5.3 8h5M8.6 6l2 2-2 2"/>'),
  running: svg('<circle cx="8" cy="8" r="6" opacity=".25"/><path d="M8 2a6 6 0 0 1 6 6"/>'),
  stalled: svg('<circle cx="8" cy="8" r="6.2"/><path d="M6.4 5.6v4.8M9.6 5.6v4.8"/>'),
  alternative: svg('<path d="M4.5 2v12"/><path d="M4.5 6c0 2.6 1.8 3.8 4.4 3.8h3"/><path d="M10.2 7.8l2 2-2 2"/>'),
  cancelled: svg('<circle cx="8" cy="8" r="6.2"/><path d="M5.2 8h5.6"/>'),
  pending: svg('<circle cx="8" cy="8" r="5.6"/>'),
};

// ---------------------------------------------------------------- leitura tolerante

/** Primeiro valor presente entre as chaves (cada uma em camelCase ou PascalCase). */
export function pick(o, ...keys) {
  if (!o || typeof o !== 'object') return undefined;
  for (const key of keys) {
    let v = o[key];
    if (v === undefined) v = o[key.charAt(0).toUpperCase() + key.slice(1)];
    if (v !== undefined && v !== null && v !== '') return v;
  }

  return undefined;
}

export function asList(v) {
  return Array.isArray(v) ? v : [];
}

function str(v) {
  if (v === null || v === undefined) return '';
  if (typeof v === 'string') return v;
  if (typeof v === 'number' || typeof v === 'boolean') return String(v);
  try {
    return JSON.stringify(v);
  } catch {
    return String(v);
  }
}

/** "WaitingAnswer" / "esperando_resposta" / "Reforçar" → "waitinganswer" / "esperandoresposta" / "reforcar". */
function keyOf(v) {
  return String(v ?? '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase().replace(/[^a-z0-9]/g, '');
}

const TIMESPAN = /^(-)?(?:(\d+)\.)?(\d+):(\d{2}):(\d{2}(?:\.\d+)?)$/;

/** Duração em ms: número (ms) ou TimeSpan do .NET ("[d.]hh:mm:ss[.fffffff]"). */
export function spanMs(v) {
  if (v === null || v === undefined || v === '') return null;
  if (isNum(v)) return Number(v);
  const m = TIMESPAN.exec(String(v).trim());
  if (!m) return null;
  const ms = Number(m[2] || 0) * 86400000 + Number(m[3]) * 3600000 + Number(m[4]) * 60000 + Number(m[5]) * 1000;
  return m[1] ? -ms : ms;
}

/** "0,4 s" / "12,3 s" / "2 min 05 s" / "1 h 02 min". */
export function durationText(ms) {
  if (!isNum(ms)) return '—';
  const n = Math.max(0, Number(ms));
  if (n < 60000) return `${(n / 1000).toLocaleString('pt-BR', { maximumFractionDigits: n < 10000 ? 1 : 0 })} s`;
  const totalS = Math.floor(n / 1000);
  if (totalS < 3600) return `${Math.floor(totalS / 60)} min ${String(totalS % 60).padStart(2, '0')} s`;
  return `${Math.floor(totalS / 3600)} h ${String(Math.floor((totalS % 3600) / 60)).padStart(2, '0')} min`;
}

function startOf(o) {
  return toMs(pick(o, 'startedAt', 'startAt', 'start', 'began', 'inicio'));
}

function endOf(o) {
  return toMs(pick(o, 'endedAt', 'finishedAt', 'endAt', 'end', 'completedAt', 'fim'));
}

/** Duração de um registro (passo, execução, reflexão); sem fim, o tempo desde o começo (com now). */
export function durationOf(o, now) {
  if (!o || typeof o !== 'object') return null;
  const ms = pick(o, 'durationMs', 'elapsedMs', 'tookMs', 'latencyMs', 'ms');
  if (isNum(ms)) return Number(ms);
  const span = spanMs(pick(o, 'duration', 'elapsed', 'took', 'tempo'));
  if (span !== null) return span;
  const seconds = pick(o, 'durationS', 'durationSeconds', 'seconds', 'segundos');
  if (isNum(seconds)) return Number(seconds) * 1000;
  const start = startOf(o);
  const end = endOf(o);
  if (start !== null && end !== null) return Math.max(0, end - start);
  if (start !== null && now) return Math.max(0, now - start);
  return null;
}

/** Instante de um registro (para ordenar e mostrar). */
export function atOf(o) {
  if (!o || typeof o !== 'object') return null;
  return toMs(pick(o, 'at', 'time', 'timestamp', 'when', 'quando', 'endedAt', 'finishedAt', 'startedAt', 'createdAt'));
}

/** Mais novos primeiro; sem instante, o inverso da ordem recebida (os arquivos .jsonl crescem no fim). */
export function newestFirst(list) {
  const items = asList(list).map((x, i) => ({ x, i, t: atOf(x) }));
  return items.sort((a, b) => {
    if (a.t !== null && b.t !== null && a.t !== b.t) return b.t - a.t;
    if (a.t !== null && b.t === null) return -1;
    if (a.t === null && b.t !== null) return 1;
    return b.i - a.i;
  }).map((y) => y.x);
}

function argsText(args) {
  if (!args || typeof args !== 'object') return str(args);
  const parts = Object.entries(args)
    .filter(([, v]) => v !== null && v !== undefined && v !== '')
    .map(([k, v]) => `${k}=${typeof v === 'object' ? str(v) : String(v)}`);
  const text = parts.join(', ');
  return text.length > MAX_ARGS_TEXT ? `${text.slice(0, MAX_ARGS_TEXT - 1)}…` : text;
}

function moreNote(total, shown, what) {
  return total > shown ? h('div', { class: 'muted small', text: `Mostrando ${shown} de ${total} ${what}.` }) : null;
}

function quote(text, title) {
  if (!text) return null;
  return h('span', { class: 'pl-said', text: `“${text}”`, title: title || 'O que ele disse no chat' });
}

// ---------------------------------------------------------------- status do plano

const PLAN_STATUS_ORDER = ['running', 'succeeded', 'failed', 'cancelled', 'waitinganswer'];

const PLAN_STATUS = {
  running: { label: 'rodando', cls: 'pl-st-running', title: 'O plano está em andamento' },
  succeeded: { label: 'concluído', cls: 'ok', title: 'Todos os passos terminaram (feitos ou pulados)' },
  failed: { label: 'falhou', cls: 'pl-st-failed', title: 'Um passo e as alternativas dele falharam' },
  cancelled: { label: 'cancelado', cls: '', title: 'Cancelado (pelo dono, pelo Studio, por um plano novo ou pelo nível 4)' },
  waitinganswer: { label: 'esperando resposta', cls: 'warn', title: 'O nível 4 perguntou algo ao dono: o "sim" ou "não" dele no chat decide' },
};

const PLAN_STATUS_ALIAS = {
  rodando: 'running', emandamento: 'running', active: 'running', ativo: 'running',
  success: 'succeeded', succeed: 'succeeded', done: 'succeeded', completed: 'succeeded', concluido: 'succeeded', sucesso: 'succeeded', ok: 'succeeded',
  fail: 'failed', failure: 'failed', falhou: 'failed', falha: 'failed', error: 'failed', erro: 'failed',
  canceled: 'cancelled', cancelado: 'cancelled',
  waiting: 'waitinganswer', waitinganswers: 'waitinganswer', esperandoresposta: 'waitinganswer', aguardandoresposta: 'waitinganswer', perguntando: 'waitinganswer',
};

/** PlanStatus (texto ou número, na ordem Running | Succeeded | Failed | Cancelled | WaitingAnswer) → chave. */
export function planStatus(v) {
  if (v === null || v === undefined || v === '') return '';
  if (isNum(v)) return PLAN_STATUS_ORDER[Number(v)] || String(v);
  const k = keyOf(v);
  return PLAN_STATUS[k] ? k : PLAN_STATUS_ALIAS[k] || k;
}

/** O plano ainda pode ser cancelado (rodando ou esperando resposta). */
export function isOpen(run) {
  const s = planStatus(pick(run, 'status'));
  return !s || s === 'running' || s === 'waitinganswer';
}

function statusBadge(v) {
  const key = planStatus(v);
  if (!key) return null;
  const s = PLAN_STATUS[key] || { label: str(v), cls: '', title: '' };
  return h('span', { class: `badge pl-status ${s.cls}`, text: s.label, title: s.title });
}

// ---------------------------------------------------------------- veredito e gatilho do nível 4

const VERDICT = {
  seguir: { label: 'seguir', title: 'O plano está dando certo: continua como está' },
  reforcar: { label: 'reforçar', title: 'Continua, com um empurrão (fala ou atenção extra)' },
  ajustar: { label: 'ajustar', title: 'Mudou os argumentos de um passo' },
  replanejar: { label: 'replanejar', title: 'Trocou os passos que faltavam (o objetivo continua o mesmo)' },
  desistir: { label: 'desistir', title: 'Desistiu do plano e avisou o dono' },
  perguntar: { label: 'perguntar', title: 'Perguntou ao dono (mudar o objetivo só com o "sim" dele)' },
};

const VERDICT_ALIAS = {
  continue: 'seguir', follow: 'seguir', keep: 'seguir', proceed: 'seguir',
  reinforce: 'reforcar', reforce: 'reforcar', boost: 'reforcar',
  adjust: 'ajustar', tweak: 'ajustar',
  replan: 'replanejar', revise: 'replanejar',
  giveup: 'desistir', abort: 'desistir', abandon: 'desistir', quit: 'desistir',
  ask: 'perguntar', question: 'perguntar',
};

export function verdictKey(v) {
  const k = keyOf(v);
  return VERDICT[k] ? k : VERDICT_ALIAS[k] || k;
}

function verdictBadge(v) {
  if (v === null || v === undefined || v === '') return h('span', { class: 'badge', text: '—' });
  const key = verdictKey(v);
  const known = VERDICT[key];
  return h('span', {
    class: `badge pl-verdict${known ? ` pl-v-${key}` : ''}`,
    text: known ? known.label : str(v),
    title: known ? known.title : 'Veredito do nível 4',
  });
}

const TRIGGER = {
  afterorder: { label: 'depois da ordem', title: '5 s depois de aceitar uma ordem: o plano começou de verdade?' },
  stalled: { label: 'passo parado', title: 'Um passo ficou ~15 s sem andamento' },
  failed: { label: 'passo falhou', title: 'Um passo falhou (antes de o plano desistir)' },
  longtask: { label: 'tarefa longa', title: 'Conferência periódica (~60 s) de uma tarefa longa' },
  afterfight: { label: 'fim de luta', title: 'Depois de uma luta: revisão dos reflexos (pode gerar sugestões de pesos)' },
  manual: { label: 'manual', title: 'Pedida pelo script ou pelo Studio' },
};

const TRIGGER_ALIAS = {
  aposordem: 'afterorder', depoisdaordem: 'afterorder', order: 'afterorder', ordem: 'afterorder', orderaccepted: 'afterorder',
  parado: 'stalled', stall: 'stalled', passoparado: 'stalled', stepstalled: 'stalled',
  falha: 'failed', falhou: 'failed', fail: 'failed', stepfailed: 'failed', passofalhou: 'failed', failure: 'failed',
  periodico: 'longtask', periodic: 'longtask', tarefalonga: 'longtask', long: 'longtask', interval: 'longtask', timer: 'longtask',
  luta: 'afterfight', fimdeluta: 'afterfight', fight: 'afterfight', combat: 'afterfight', fightend: 'afterfight', aposluta: 'afterfight',
};

function triggerBadge(v) {
  if (v === null || v === undefined || v === '') return null;
  const k = keyOf(v);
  const key = TRIGGER[k] ? k : TRIGGER_ALIAS[k];
  const t = key ? TRIGGER[key] : null;
  return h('span', { class: 'badge pl-trigger', text: t ? t.label : str(v), title: t ? t.title : 'Gatilho da reflexão' });
}

function originBadge(plan) {
  const origin = keyOf(pick(plan, 'origin', 'origem'));
  const recipe = str(pick(plan, 'recipe', 'receita'));
  if (origin === 'receita' || origin === 'recipe' || (!origin && recipe)) {
    return h('span', { class: 'badge pl-origin', text: recipe ? `receita ${recipe}` : 'receita', title: 'Montado a partir de uma receita pronta (aba Receitas)' });
  }

  if (origin === 'ia' || origin === 'ai' || origin === 'llm') {
    return h('span', { class: 'badge pl-origin pl-origin-ia', text: 'composto pela IA', title: 'A IA (nível 3) compôs os passos com as habilidades registradas' });
  }

  if (origin === 'reflexao' || origin === 'reflection') {
    return h('span', { class: 'badge pl-origin pl-origin-ia', text: 'replanejado', title: 'Plano refeito pelo nível 4 (Refletir)' });
  }

  return origin ? h('span', { class: 'badge pl-origin', text: str(pick(plan, 'origin', 'origem')) }) : null;
}

// ---------------------------------------------------------------- passos

const STEP = {
  done: { label: 'feito', title: 'Feito' },
  skipped: { label: 'pulado', title: 'Pulado: as condições de "pular se" já valiam' },
  running: { label: 'rodando', title: 'Rodando agora' },
  stalled: { label: 'parado', title: 'Sem andamento há ~15 s: o nível 4 decide o que fazer (não cancela sozinho)' },
  failed: { label: 'falhou', title: 'Falhou (e as alternativas, se havia)' },
  alternative: { label: 'alternativa usada', title: 'O passo falhou e uma alternativa deu certo' },
  cancelled: { label: 'cancelado', title: 'Cancelado' },
  pending: { label: 'a fazer', title: 'Ainda não começou' },
};

const STEP_ALIAS = {
  succeeded: 'done', success: 'done', ok: 'done', completed: 'done', complete: 'done', finished: 'done', feito: 'done', concluido: 'done', sucesso: 'done',
  skip: 'skipped', pulado: 'skipped', pulou: 'skipped',
  started: 'running', start: 'running', rodando: 'running', inprogress: 'running', emandamento: 'running', executing: 'running', progress: 'running', active: 'running',
  parado: 'stalled', stall: 'stalled',
  fail: 'failed', failure: 'failed', falhou: 'failed', falha: 'failed', error: 'failed', erro: 'failed', timeout: 'failed', timedout: 'failed', prazo: 'failed',
  alternativa: 'alternative', alt: 'alternative', usedalternative: 'alternative', alternativeused: 'alternative', fallback: 'alternative',
  canceled: 'cancelled', cancelado: 'cancelled',
  waiting: 'pending', pendente: 'pending', afazer: 'pending', notstarted: 'pending', queued: 'pending',
};

/** Status de um passo (texto); número ou ausente = '' (o chamador deduz pelos outros campos). */
function stepStatusKey(v) {
  if (v === null || v === undefined || v === '' || isNum(v)) return '';
  const k = keyOf(v);
  return STEP[k] ? k : STEP_ALIAS[k] || '';
}

/** Id do passo a que um registro do histórico se refere. */
function recordStepId(rec) {
  const step = pick(rec, 'step');
  if (step && typeof step === 'object') return str(pick(step, 'id'));
  return str(pick(rec, 'stepId', 'passo', 'passoId') ?? step ?? pick(rec, 'id'));
}

function recordStep(rec) {
  const step = pick(rec, 'step');
  return step && typeof step === 'object' ? step : null;
}

function alternativeOf(rec) {
  const alt = pick(rec, 'alternative', 'alternativeId', 'usedAlternative', 'alternativeUsed', 'alternativa', 'alt');
  if (alt === true) return 'sim';
  if (alt && typeof alt === 'object') return str(pick(alt, 'description', 'descricao', 'id', 'skill'));
  return alt === false ? '' : str(alt);
}

/** Status de um registro: o texto; sem texto, deduz (pulado, sucesso, motivo, fim). */
function recordStatus(rec) {
  const key = stepStatusKey(pick(rec, 'status', 'result', 'outcome', 'state', 'estado'));
  if (key) return key;
  if (pick(rec, 'skipped', 'pulado') === true) return 'skipped';
  if (pick(rec, 'stalled', 'parado') === true) return 'stalled';
  const success = pick(rec, 'success', 'succeeded', 'ok');
  if (success === true) return 'done';
  if (success === false) return 'failed';
  if (endOf(rec) !== null) return pick(rec, 'reason', 'motivo', 'error') ? 'failed' : 'done';
  return 'running';
}

function runPlan(run) {
  const plan = pick(run, 'plan', 'plano');
  return plan && typeof plan === 'object' ? plan : run || {};
}

export function goalOf(run) {
  return str(pick(runPlan(run), 'goal', 'objetivo') ?? pick(run, 'goal', 'objetivo'));
}

/** Pedido original: texto, de quem e o que ele disse ao aceitar. */
export function orderOf(run) {
  const o = pick(run, 'order', 'pedido');
  let text = '';
  let from = '';
  let said = '';
  if (o && typeof o === 'object') {
    text = str(pick(o, 'text', 'order', 'message', 'texto', 'pedido'));
    from = str(pick(o, 'from', 'orderFrom', 'by', 'who', 'de'));
    said = str(pick(o, 'said', 'fala'));
  } else {
    text = str(o);
  }

  return {
    text,
    from: from || str(pick(run, 'orderFrom', 'from', 'by')),
    said: said || str(pick(run, 'said', 'fala')),
  };
}

/**
 * Junta os passos do plano atual com o histórico (o último registro de cada passo) e o índice atual. Registros de
 * passos que não estão mais no plano (antes de uma revisão) voltam em `earlier`.
 */
export function stepRows(run, now) {
  const steps = asList(pick(runPlan(run), 'steps', 'passos'));
  const records = asList(pick(run, 'history', 'historico', 'records'));
  const rawIndex = pick(run, 'currentIndex', 'current', 'index');
  const index = isNum(rawIndex) ? Number(rawIndex) : -1;
  const runStatus = planStatus(pick(run, 'status'));
  const open = !runStatus || runStatus === 'running' || runStatus === 'waitinganswer';

  const last = new Map();
  for (const rec of records) {
    const id = recordStepId(rec);
    if (id) last.set(id, rec);
  }

  const ids = new Set();
  const rows = steps.map((step, i) => {
    const id = str(pick(step, 'id'));
    if (id) ids.add(id);
    const rec = id ? last.get(id) : undefined;
    const isCurrent = i === index;
    let status = stepStatusKey(pick(step, 'status'));
    if (!status && rec) status = recordStatus(rec);
    if (!status) {
      if (isCurrent && open) status = 'running';
      else if (isCurrent && runStatus === 'failed') status = 'failed';
      else if (isCurrent && runStatus === 'cancelled') status = 'cancelled';
      else if (index >= 0 && i < index) status = 'done';
      else if (runStatus === 'succeeded') status = 'done';
      else status = 'pending';
    }

    if (status === 'running' && !open) status = runStatus === 'failed' ? 'failed' : runStatus === 'cancelled' ? 'cancelled' : 'done';
    // Passo atual com uma tentativa que falhou e o plano ainda aberto: tentando uma alternativa (ou o nível 4 decidindo).
    if (status === 'failed' && isCurrent && open) status = 'running';
    const alt = rec ? alternativeOf(rec) : '';
    if (status === 'done' && alt) status = 'alternative';
    const timing = rec || (isCurrent ? { startedAt: pick(run, 'stepStartedAt', 'currentStartedAt') } : null);
    const live = open && (status === 'running' || status === 'stalled');
    return {
      step,
      rec,
      index: i,
      id,
      status,
      current: isCurrent && open,
      alt,
      ms: timing ? durationOf(timing, live ? now : 0) : null,
      since: live && timing ? startOf(timing) : null,
    };
  });

  const earlier = records.filter((rec) => {
    const id = recordStepId(rec);
    return !id || !ids.has(id);
  });
  return { rows, earlier };
}

function stepIcon(status, title) {
  return h('span', { class: `pl-step-icon pl-s-${status}`, html: STEP_ICON[status] || STEP_ICON.pending, title: title || (STEP[status] || {}).title });
}

/** Tempo de um passo: os que estão rodando ganham data-since (o painel atualiza o texto a cada 1 s, sem redesenhar). */
function timeCell(ms, since) {
  const attrs = since !== null && since !== undefined ? { dataset: { since: String(since) } } : {};
  return h('span', { class: 'mono pl-time', text: durationText(ms), title: since ? 'Tempo neste passo (andando)' : 'Tempo do passo', ...attrs });
}

function conditionsTitle(step) {
  const skip = asList(pick(step, 'skipIf', 'pularSe', 'pular_se'));
  const done = asList(pick(step, 'doneWhen', 'prontoQuando', 'pronto_quando'));
  const timeout = spanMs(pick(step, 'timeout', 'prazo')) ?? (isNum(pick(step, 'prazoS', 'prazo_s')) ? Number(pick(step, 'prazoS', 'prazo_s')) * 1000 : null);
  const alts = asList(pick(step, 'alternatives', 'alternativas'));
  return [
    `Passo "${str(pick(step, 'id'))}"`,
    skip.length ? `Pular se: ${skip.join(' E ')}` : null,
    done.length ? `Pronto quando: ${done.join(' E ')}` : null,
    timeout !== null ? `Prazo: ${durationText(timeout)}` : null,
    alts.length ? `Alternativas: ${alts.map((a) => str(pick(a, 'description', 'descricao', 'id', 'skill', 'habilidade'))).join(' → ')}` : null,
  ].filter(Boolean).join('\n');
}

function stepLine(row) {
  const { step, rec, status } = row;
  const skill = str(pick(step, 'skill', 'habilidade'));
  const args = argsText(pick(step, 'args'));
  const description = str(pick(step, 'description', 'descricao')) || str(pick(step, 'id')) || skill || '—';
  const reason = rec ? str(pick(rec, 'reason', 'motivo', 'error', 'erro', 'failure')) : '';
  const detail = rec ? str(pick(rec, 'detail', 'progressDetail', 'andamento', 'report')) : '';
  const progress = rec ? pick(rec, 'progress', 'progresso') : undefined;
  const alts = asList(pick(step, 'alternatives', 'alternativas'));
  const info = STEP[status] || { label: status, title: '' };

  const notes = [];
  if (status === 'skipped' || status === 'failed' || status === 'alternative' || status === 'stalled' || status === 'cancelled') {
    notes.push(h('span', { class: `badge pl-sb-${status}`, text: info.label, title: info.title }));
  }

  if (row.alt && row.alt !== 'sim') notes.push(h('span', { class: 'muted small', text: `alternativa: ${row.alt}` }));
  if (!rec && alts.length && (status === 'pending' || status === 'running')) {
    notes.push(h('span', { class: 'muted small', text: `${alts.length} ${alts.length === 1 ? 'alternativa' : 'alternativas'}`, title: conditionsTitle(step) }));
  }

  return h('div', { class: `pl-step pl-step-${status}${row.current ? ' current' : ''}`, attrs: { role: 'listitem' } },
    stepIcon(status),
    h('div', { class: 'pl-step-main' },
      h('div', { class: 'pl-step-title' },
        h('span', { class: 'muted mono pl-step-n', text: `${row.index + 1}.` }),
        h('span', { class: 'pl-step-desc', text: description, title: conditionsTitle(step) }),
        notes),
      skill ? h('div', { class: 'mono muted small ellipsis', text: args ? `${skill}(${args})` : skill, title: args ? `${skill}(${argsText(pick(step, 'args'))})` : skill }) : null,
      status === 'running' || status === 'stalled'
        ? progressLine(detail, progress)
        : null,
      reason && status !== 'done' && status !== 'skipped'
        ? h('div', {
          class: `small ${status === 'failed' ? 'error-text' : 'muted'}`,
          text: `${status === 'running' || status === 'stalled' ? 'tentativa falhou' : 'motivo'}: ${reason}`,
        })
        : reason && status === 'skipped'
          ? h('div', { class: 'muted small', text: reason })
          : null),
    timeCell(row.ms, row.since));
}

function progressLine(detail, progress) {
  const hasProgress = isNum(progress);
  if (!detail && !hasProgress) return null;
  const p = hasProgress ? Math.max(0, Math.min(1, Number(progress) > 1 ? Number(progress) / 100 : Number(progress))) : 0;
  const bar = hasProgress ? h('span', { class: 'pl-progress', title: `${Math.round(p * 100)}%` }, h('span', { class: 'pl-progress-fill', style: { width: `${p * 100}%` } })) : null;
  return h('div', { class: 'pl-progress-line small' },
    bar,
    hasProgress ? h('span', { class: 'mono muted', text: `${Math.round(p * 100)}%` }) : null,
    detail ? h('span', { class: 'muted ellipsis', text: detail, title: detail }) : null);
}

/** Lista de passos de uma execução (cartão do plano ativo ou execução aberta no Histórico). */
export function stepsView(run, now) {
  const { rows, earlier } = stepRows(run, now);
  if (!rows.length && !earlier.length) return h('div', { class: 'muted small', text: 'Sem passos.' });
  const shown = rows.slice(0, MAX_STEPS);
  const done = rows.filter((r) => r.status === 'done' || r.status === 'skipped' || r.status === 'alternative').length;
  return h('div', { class: 'pl-steps-wrap' },
    rows.length
      ? section('Passos', `${done}/${rows.length}`,
        h('div', { class: 'pl-steps', attrs: { role: 'list' } }, shown.map(stepLine)),
        moreNote(rows.length, shown.length, 'passos'))
      : null,
    earlier.length ? earlierView(earlier) : null);
}

/** Passos feitos antes de uma revisão (não estão mais no plano atual). */
function earlierView(records) {
  const shown = records.slice(-MAX_STEPS);
  return h('details', { class: 'pl-earlier' },
    h('summary', { class: 'small', text: `Passos antes da revisão (${records.length})` }),
    h('div', { class: 'pl-steps', attrs: { role: 'list' } }, shown.map((rec, i) => {
      const status = recordStatus(rec);
      const step = recordStep(rec) || {};
      const reason = str(pick(rec, 'reason', 'motivo', 'error'));
      const alt = alternativeOf(rec);
      return h('div', { class: `pl-step pl-step-${status}`, attrs: { role: 'listitem' } },
        stepIcon(status === 'done' && alt ? 'alternative' : status),
        h('div', { class: 'pl-step-main' },
          h('div', { class: 'pl-step-title' },
            h('span', { class: 'muted mono pl-step-n', text: `${i + 1}.` }),
            h('span', { class: 'pl-step-desc', text: str(pick(step, 'description', 'descricao')) || str(pick(rec, 'description', 'descricao')) || recordStepId(rec) || '—' }),
            alt && alt !== 'sim' ? h('span', { class: 'muted small', text: `alternativa: ${alt}` }) : null),
          reason ? h('div', { class: `small ${status === 'failed' ? 'error-text' : 'muted'}`, text: `motivo: ${reason}` }) : null),
        h('span', { class: 'mono pl-time', text: durationText(durationOf(rec, 0)) }));
    })));
}

// ---------------------------------------------------------------- revisões do nível 4

function revisionLine(rev) {
  const at = atOf(rev);
  const step = str(pick(rev, 'stepId', 'step', 'passo'));
  const verdict = verdictKey(pick(rev, 'verdict', 'veredito', 'kind'));
  const newGoal = str(pick(pick(rev, 'plan', 'plano') || {}, 'goal', 'objetivo'));
  const said = str(pick(rev, 'said', 'fala'));
  const extra = [];
  if (step && verdict === 'ajustar') extra.push(`passo ${step}`);
  if (newGoal && verdict === 'replanejar') extra.push(`plano novo: ${newGoal}`);
  return h('div', { class: 'pl-rev', attrs: { role: 'listitem' } },
    h('span', { class: 'mono muted', text: at !== null ? clock(at) : '—', title: at !== null ? dateTime(at) : undefined }),
    verdictBadge(pick(rev, 'verdict', 'veredito', 'kind')),
    h('div', { class: 'pl-rev-main' },
      h('span', { class: 'pl-reason', text: str(pick(rev, 'reason', 'motivo')) || '—' }),
      extra.length ? h('span', { class: 'muted small', text: ` · ${extra.join(' · ')}` }) : null,
      said ? h('div', null, quote(said)) : null));
}

export function revisionsView(revisions) {
  const all = newestFirst(revisions);
  if (!all.length) return null;
  const shown = all.slice(0, MAX_REVISIONS);
  return section('Revisões do nível 4', all.length,
    h('div', { class: 'pl-revs', attrs: { role: 'list' } }, shown.map(revisionLine)),
    moreNote(all.length, shown.length, 'revisões'));
}

// ---------------------------------------------------------------- plano ativo

function orderView(run) {
  const order = orderOf(run);
  if (!order.text && !order.from) return null;
  return h('div', { class: 'pl-order' },
    h('span', { class: 'field-label', text: 'Pedido' }),
    order.text ? h('span', { class: 'pl-order-text', text: `“${order.text}”` }) : h('span', { class: 'muted', text: '—' }),
    order.from ? h('span', { class: 'muted', text: `de ${order.from}` }) : null,
    order.said ? h('span', { class: 'muted small' }, 'respondeu ', quote(order.said)) : null);
}

/**
 * Cartão de um plano ativo.
 * ctx: {now, onCancel(run), cancelling: Set<runId>}
 */
function runCard(run, ctx) {
  const runId = str(pick(run, 'runId', 'id'));
  const agent = str(pick(run, 'agent', 'agente')) || '—';
  const plan = runPlan(run);
  const status = planStatus(pick(run, 'status'));
  const busy = ctx.cancelling.has(runId);
  const started = startOf(run);
  return h('div', { class: `pl-card pl-card-${status || 'running'}`, dataset: { run: runId } },
    h('div', { class: 'pl-card-head' },
      h('span', { class: 'pl-agent', text: agent, title: `Agente: ${agent}${runId ? `\nExecução: ${runId}` : ''}` }),
      statusBadge(pick(run, 'status')),
      originBadge(plan),
      started !== null ? h('span', { class: 'muted small', text: `desde ${clock(started)}`, title: dateTime(started) }) : null,
      h('span', { class: 'grow' }),
      isOpen(run)
        ? h('button', {
          type: 'button',
          class: 'btn small danger',
          text: busy ? 'Cancelando…' : 'Cancelar plano',
          disabled: busy || !runId,
          title: 'Para o passo atual e encerra o plano (plans/cancel)',
          dataset: { fk: `cancel:${runId}` },
          onclick: () => ctx.onCancel(run),
        })
        : null),
    h('div', { class: 'pl-card-body' },
      h('div', { class: 'pl-goal-line' },
        h('span', { class: 'field-label', text: 'Objetivo' }),
        h('span', { class: 'pl-goal', text: goalOf(run) || '—' })),
      orderView(run),
      status === 'waitinganswer'
        ? h('div', { class: 'pl-note', text: 'Ele perguntou algo ao dono e espera a resposta ("sim" ou "não" no chat) para continuar.' })
        : null,
      stepsView(run, ctx.now),
      revisionsView(pick(run, 'revisions', 'revisoes'))));
}

/** Aba "Plano ativo": um cartão por agente. */
export function activeView(runs, ctx) {
  const shown = asList(runs).slice(0, MAX_RUNS);
  return h('div', { class: 'pl-active' },
    shown.map((run) => runCard(run, ctx)),
    moreNote(asList(runs).length, shown.length, 'planos'));
}

/** Legenda dos ícones dos passos (faixa da aba). */
export function stepsLegend() {
  const item = (status, label) => h('span', { class: 'pl-legend-item' }, stepIcon(status, STEP[status].title), h('span', { class: 'muted small', text: label }));
  return h('span', { class: 'pl-legend' },
    item('done', 'feito'),
    item('skipped', 'pulado'),
    item('running', 'rodando'),
    item('failed', 'falhou'),
    item('alternative', 'alternativa usada'));
}

// ---------------------------------------------------------------- Reflexões

function tokensView(o) {
  const t = pick(o, 'tokens', 'usage');
  let input = null;
  let output = null;
  let total = null;
  if (isNum(t)) total = Number(t);
  else if (t && typeof t === 'object') {
    input = pick(t, 'input', 'prompt', 'promptTokens', 'inputTokens', 'in');
    output = pick(t, 'output', 'completion', 'completionTokens', 'outputTokens', 'out');
    total = pick(t, 'total', 'totalTokens');
  }

  if (input === null || input === undefined) input = pick(o, 'promptTokens', 'inputTokens', 'tokensIn');
  if (output === null || output === undefined) output = pick(o, 'completionTokens', 'outputTokens', 'tokensOut');
  if (!isNum(total) && (isNum(input) || isNum(output))) total = (isNum(input) ? Number(input) : 0) + (isNum(output) ? Number(output) : 0);
  if (!isNum(total)) return h('span', { class: 'mono muted pl-right', text: '—' });
  const title = isNum(input) || isNum(output) ? `Entrada: ${num(input, 0)} · saída: ${num(output, 0)}` : 'Tokens da chamada à IA';
  return h('span', { class: 'mono muted pl-right', text: `${num(total, 0)} tok`, title });
}

function reflectionItem(r) {
  const at = atOf(r);
  const ms = durationOf(r, 0);
  const said = str(pick(r, 'said', 'fala'));
  const lesson = str(pick(r, 'lesson', 'licao'));
  const goal = str(pick(r, 'goal', 'objetivo')) || str(pick(pick(r, 'plan', 'plano') || {}, 'goal', 'objetivo'));
  const error = str(pick(r, 'error', 'erro'));
  const invalid = pick(r, 'valid', 'valido') === false;
  return h('div', { class: 'pl-refl', attrs: { role: 'listitem' } },
    h('div', { class: 'pl-refl-line' },
      h('span', { class: 'mono muted', text: at !== null ? clock(at) : '—', title: at !== null ? dateTime(at) : undefined }),
      h('span', { class: 'pl-agent ellipsis', text: str(pick(r, 'agent', 'agente')) || '—' }),
      h('span', { class: 'pl-badges' }, triggerBadge(pick(r, 'trigger', 'gatilho')), verdictBadge(pick(r, 'verdict', 'veredito'))),
      h('span', { class: 'pl-reason ellipsis', text: str(pick(r, 'reason', 'motivo')) || '—', title: str(pick(r, 'reason', 'motivo')) || undefined }),
      h('span', { class: 'mono muted pl-right', text: durationText(ms), title: 'Tempo da reflexão (pedido à IA)' }),
      tokensView(r)),
    said || lesson || goal || error || invalid
      ? h('div', { class: 'pl-refl-extra small' },
        goal ? h('span', { class: 'muted', text: `plano: ${goal}` }) : null,
        said ? quote(said) : null,
        lesson ? h('span', { class: 'pl-lesson-inline', text: `lição: ${lesson}`, title: 'Virou uma lição (aba Lições)' }) : null,
        invalid ? h('span', { class: 'badge warn', text: 'resposta inválida → seguir', title: 'A resposta da IA não passou na validação: o plano seguiu como estava' }) : null,
        error ? h('span', { class: 'error-text', text: error }) : null)
      : null);
}

/** Aba Reflexões: linha do tempo, mais novas primeiro. */
export function reflectionsView(list, ctx) {
  const all = newestFirst(list);
  if (!all.length) {
    return h('div', { class: 'empty', text: ctx.loaded
      ? 'Nenhuma reflexão gravada ainda. O nível 4 confere o plano 5 s depois de aceitar uma ordem, quando um passo para ou falha, a cada ~60 s numa tarefa longa e depois de cada luta (com a IA local aberta).'
      : 'Carregando…' });
  }

  const shown = all.slice(0, MAX_REFLECTIONS);
  return h('div', null,
    h('div', { class: 'pl-timeline', attrs: { role: 'list' } }, shown.map(reflectionItem)),
    moreNote(all.length, shown.length, 'reflexões'));
}

// ---------------------------------------------------------------- Lições

function lessonText(l) {
  if (typeof l === 'string') return l;
  return str(pick(l, 'text', 'lesson', 'licao', 'content', 'conteudo', 'value', 'valor'));
}

/** Aba Lições. */
export function lessonsView(list, ctx) {
  const all = asList(list).some((l) => l && typeof l === 'object' && atOf(l) !== null) ? newestFirst(list) : asList(list);
  if (!all.length) {
    return h('div', { class: 'empty', text: ctx.loaded
      ? 'Nenhuma lição ainda. Quando uma reflexão traz "o que aprender para a próxima vez", ela vira uma lição aqui (memória global do personagem, até 30).'
      : 'Carregando…' });
  }

  const shown = all.slice(0, MAX_LESSONS);
  return h('div', null,
    h('div', { class: 'pl-lessons', attrs: { role: 'list' } }, shown.map((l) => {
      const at = l && typeof l === 'object' ? atOf(l) : null;
      const who = l && typeof l === 'object' ? str(pick(l, 'agent', 'agente', 'character', 'personagem', 'name')) : '';
      const importance = l && typeof l === 'object' ? pick(l, 'importance', 'importancia') : undefined;
      return h('div', { class: 'pl-lesson', attrs: { role: 'listitem' } },
        h('span', { class: 'pl-lesson-mark', text: '•' }),
        h('span', { class: 'pl-lesson-text', text: lessonText(l) || '—' }),
        h('span', { class: 'pl-lesson-meta muted small' },
          who ? h('span', { text: who }) : null,
          isNum(importance) ? h('span', { class: 'mono', text: `imp. ${num(importance, 2)}`, title: 'Importância na memória' }) : null,
          at !== null ? h('span', { class: 'mono', text: dateTime(at) }) : null));
    })),
    moreNote(all.length, shown.length, 'lições'));
}

// ---------------------------------------------------------------- Receitas

function isJsonRecipe(r) {
  const source = keyOf(pick(r, 'source', 'origem'));
  return source === 'json' || (!source && /\.json$/i.test(str(pick(r, 'path'))));
}

/**
 * Aba Receitas: nome, descrição, origem (JSON editável ou código só leitura).
 * ctx: {loaded, onOpen(path), relative(path) → texto curto, isNative(path) → bool}
 */
export function recipesView(list, ctx) {
  const all = asList(list);
  if (!all.length) {
    return h('div', { class: 'empty', text: ctx.loaded
      ? 'Nenhuma receita. Receitas são planos prontos: em JSON na pasta Planos/ do projeto (editáveis aqui) ou em código (ctx.Plans.RegisterRecipe).'
      : 'Carregando…' });
  }

  const sorted = all.slice().sort((a, b) => str(pick(a, 'name', 'nome')).localeCompare(str(pick(b, 'name', 'nome')), 'pt-BR'));
  const jsonNames = new Set(sorted.filter(isJsonRecipe).map((r) => str(pick(r, 'name', 'nome'))));
  const shown = sorted.slice(0, MAX_RECIPES);
  return h('div', null,
    h('div', { class: 'pl-recipes', attrs: { role: 'list' } }, shown.map((r) => {
      const name = str(pick(r, 'name', 'nome')) || '—';
      const path = str(pick(r, 'path', 'caminho'));
      const json = isJsonRecipe(r);
      const native = !!path && (pick(r, 'readOnly', 'native') === true || ctx.isNative(path));
      const overridden = !json && jsonNames.has(name);
      return h('div', { class: `pl-recipe${overridden ? ' overridden' : ''}`, attrs: { role: 'listitem' } },
        h('div', { class: 'pl-recipe-main' },
          h('div', { class: 'pl-recipe-head' },
            h('span', { class: 'mono pl-recipe-name', text: name }),
            json
              ? h('span', { class: 'badge pl-src-json', text: 'JSON', title: 'Receita em JSON (Planos/*.json): editável no Studio' })
              : h('span', { class: 'badge pl-src-code', text: 'código', title: 'Receita em C# (ctx.Plans.RegisterRecipe)' }),
            !json ? h('span', { class: 'badge', text: 'só leitura', title: 'Receitas em código não se editam aqui: mude o código C# (ou crie uma JSON com o mesmo nome, que vence)' }) : null,
            json && native ? h('span', { class: 'badge', text: 'do nativo · só leitura', title: 'Receita do nativo vinculado: editar = "Tornar seu"' }) : null,
            overridden ? h('span', { class: 'badge warn', text: 'substituída pela JSON', title: 'Existe uma receita JSON com o mesmo nome: ela vence' }) : null),
          h('div', { class: 'small', text: str(pick(r, 'description', 'descricao')) || '—' }),
          path ? h('div', { class: 'mono muted small ellipsis', text: ctx.relative(path), title: path }) : null),
        path
          ? h('button', {
            type: 'button',
            class: 'btn small',
            text: json ? (native ? 'Ver no editor' : 'Abrir no editor') : 'Ver código',
            title: json ? `Abrir ${path} no editor` : `Ver o código (só leitura): ${path}`,
            onclick: () => ctx.onOpen(path),
          })
          : null);
    })),
    moreNote(all.length, shown.length, 'receitas'));
}

// ---------------------------------------------------------------- Histórico

/** Aba Histórico: execuções passadas (mais novas primeiro); clique abre os passos e as revisões. */
export function historyView(list, ctx) {
  const all = newestFirst(list);
  if (!all.length) {
    return h('div', { class: 'empty', text: ctx.loaded
      ? 'Nenhuma execução gravada ainda. Cada plano que termina (concluído, falhou ou cancelado) entra aqui; as últimas 50 ficam em .state/planos/historico.jsonl.'
      : 'Carregando…' });
  }

  const shown = all.slice(0, MAX_HISTORY);
  return h('div', null,
    h('div', { class: 'pl-timeline', attrs: { role: 'list' } }, shown.map((run, i) => historyItem(run, i, ctx))),
    moreNote(all.length, shown.length, 'execuções'));
}

function historyKey(run, i) {
  return str(pick(run, 'runId', 'id')) || `#${i}:${atOf(run) ?? ''}`;
}

function historyItem(run, i, ctx) {
  const key = historyKey(run, i);
  const open = ctx.expanded.has(key);
  const at = atOf(run);
  const { rows } = stepRows(run, 0);
  const done = rows.filter((r) => r.status === 'done' || r.status === 'skipped' || r.status === 'alternative').length;
  const reason = str(pick(run, 'reason', 'motivo', 'error', 'failureReason'));
  const toggle = () => ctx.onToggle(key);
  const stepsText = rows.length ? `${done}/${rows.length} passos` : isNum(pick(run, 'stepCount', 'steps')) ? count(pick(run, 'stepCount', 'steps'), 'passo', 'passos') : '';
  return h('div', { class: `pl-hist${open ? ' open' : ''}`, attrs: { role: 'listitem' } },
    h('div', {
      class: 'pl-hist-line',
      tabIndex: 0,
      attrs: { role: 'button', 'aria-expanded': open ? 'true' : 'false' },
      title: key,
      onclick: toggle,
      onkeydown: (event) => {
        if (event.key === 'Enter' || event.key === ' ') {
          event.preventDefault();
          toggle();
        }
      },
    },
    h('span', { class: 'mono muted', text: at !== null ? dateTime(at) : '—' }),
    h('span', { class: 'pl-agent ellipsis', text: str(pick(run, 'agent', 'agente')) || '—' }),
    h('span', { class: 'ellipsis pl-strong', text: goalOf(run) || '—', title: goalOf(run) || undefined }),
    h('span', { class: 'pl-badges' }, statusBadge(pick(run, 'status'))),
    h('span', { class: 'mono muted small', text: stepsText }),
    h('span', { class: 'mono muted pl-right', text: durationText(durationOf(run, 0)) })),
    !open && reason && planStatus(pick(run, 'status')) === 'failed'
      ? h('div', { class: 'pl-hist-reason error-text small ellipsis', text: reason, title: reason })
      : null,
    open
      ? h('div', { class: 'pl-hist-body' },
        h('div', { class: 'pl-hist-meta' }, originBadge(runPlan(run))),
        orderView(run),
        reason ? h('div', { class: 'small error-text', text: `motivo: ${reason}` }) : null,
        stepsView(run, 0),
        revisionsView(pick(run, 'revisions', 'revisoes')))
      : null);
}
