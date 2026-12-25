// Aba "Sugestões" do painel Aprendizado (learning-panel.js): ajustes de pesos que o nível 4 propõe depois de cada luta
// (docs/propostas/NIVEL-4-E-PLANOS.md §9.3). Nada é aplicado sozinho: cada sugestão mostra o que muda (atual →
// sugerido), o porquê e quando, com Aceitar (learning/suggestions/accept — aplica pelo mesmo caminho de impacts/set e
// priors/set) e Recusar (learning/suggestions/reject), cada um com uma confirmação curta.
// Guarda as sugestões de cada reflexo (zeradas ao trocar de projeto) e conta as pendentes (o selo da aba).
// Retorno esperado de learning/suggestions {name}: [{id, at, kind, target, current, suggested, reason}]; também aceita
// os nomes pt-BR da resposta da IA (tipo, id/caracteristica+valor+acao, atual, sugerido, motivo).

import * as rpc from './rpc.js';
import { state, on } from './state.js';
import { h, errorMessage, samePath } from './util.js';
import * as dialogs from './dialogs.js';
import { isNum, toMs, clock, dateTime, signed, tone, valueText } from './learning-views.js';

/** Intervalo mínimo entre duas leituras automáticas do mesmo reflexo (as forçadas não esperam). */
const MIN_MS = 4000;
const MAX_SHOWN = 100;

/** Por reflexo: {list, loaded, error, unsupported, ver, raw, at}. */
const cache = new Map();
const inflight = new Set();
/** Sugestões sendo aceitas/recusadas ("reflexo:id"). */
const busy = new Set();
let projectDir = state.project ? state.project.directory : null;

on('project', (projectInfo) => {
  const dir = projectInfo ? projectInfo.directory : null;
  if ((!dir && !projectDir) || samePath(dir, projectDir)) return;
  projectDir = dir;
  cache.clear();
  busy.clear();
});

function entry(name) {
  let e = cache.get(name);
  if (!e) {
    e = { list: [], loaded: false, error: '', unsupported: false, ver: 0, raw: '', at: 0 };
    cache.set(name, e);
  }

  return e;
}

function pick(o, ...keys) {
  if (!o || typeof o !== 'object') return undefined;
  for (const key of keys) {
    const v = o[key];
    if (v !== undefined && v !== null && v !== '') return v;
  }

  return undefined;
}

function keyOf(v) {
  return String(v ?? '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase().replace(/[^a-z0-9]/g, '');
}

function rpcError(error, method) {
  if (error && error.code === 'methodNotFound') {
    return `Este Studio ainda não tem "${method}" (sugestões do nível 4). Atualize o ModBridge.`;
  }

  return errorMessage(error);
}

/**
 * Lê as sugestões do reflexo. Sem force, respeita o intervalo mínimo e não insiste num Studio sem o método.
 * @returns {Promise<boolean>} true se algo mudou (lista ou erro).
 */
export async function load(name, { force = false } = {}) {
  if (!name) return false;
  const e = entry(name);
  if (!force && (e.unsupported || Date.now() - e.at < MIN_MS)) return false;
  if (inflight.has(name)) return false;
  inflight.add(name);
  e.at = Date.now();
  const dir = projectDir;
  try {
    const result = await rpc.request('learning/suggestions', { name });
    if (dir !== projectDir) return false;
    const list = Array.isArray(result) ? result : result && Array.isArray(result.suggestions) ? result.suggestions : [];
    const raw = JSON.stringify(list);
    const changed = !e.loaded || raw !== e.raw || !!e.error;
    e.loaded = true;
    e.error = '';
    e.unsupported = false;
    if (changed) {
      e.raw = raw;
      e.list = list;
      e.ver++;
    }

    return changed;
  } catch (error) {
    if (dir !== projectDir) return false;
    const message = rpcError(error, 'learning/suggestions');
    const changed = !e.loaded || message !== e.error;
    e.loaded = true;
    e.unsupported = !!error && error.code === 'methodNotFound';
    e.error = message;
    if (changed) e.ver++;
    return changed;
  } finally {
    inflight.delete(name);
  }
}

/** Pendente: sem status, ou status "pendente"/"pending". */
function isPending(s) {
  const status = keyOf(pick(s, 'status', 'state', 'estado'));
  return !status || status === 'pending' || status === 'pendente' || status === 'open' || status === 'aberta';
}

/** Quantas sugestões pendentes o reflexo tem (0 se ainda não leu). */
export function pendingCount(name) {
  const e = name ? cache.get(name) : null;
  return e ? e.list.filter(isPending).length : 0;
}

/** Assinatura do desenho (muda quando a lista, o erro ou o "ocupado" mudam). */
export function signature(name) {
  const e = name ? cache.get(name) : null;
  return JSON.stringify([e ? e.ver : -1, e ? e.loaded : false, [...busy].filter((k) => k.startsWith(`${name}:`))]);
}

// ---------------------------------------------------------------- texto de uma sugestão

const KIND = {
  impacto: { label: 'impacto', title: 'Valor de um impacto (o que é bom ou ruim para o reflexo) — aba Impactos' },
  bomsenso: { label: 'bom senso', title: 'Peso inicial característica = valor × ação — aba Bom senso' },
};

const KIND_ALIAS = { impact: 'impacto', impacts: 'impacto', impactos: 'impacto', prior: 'bomsenso', priors: 'bomsenso', commonsense: 'bomsenso' };

function kindOf(s) {
  const k = keyOf(pick(s, 'kind', 'tipo', 'type'));
  return KIND[k] ? k : KIND_ALIAS[k] || k;
}

/** O que muda: o id do impacto, ou "característica=valor → ação" (texto ou objeto). */
function targetText(s) {
  const t = pick(s, 'target', 'alvo');
  if (typeof t === 'string') return t;
  const o = t && typeof t === 'object' ? t : s;
  const feature = pick(o, 'feature', 'caracteristica');
  const action = pick(o, 'action', 'acao');
  if (feature !== undefined) {
    const value = pick(o, 'value', 'valor');
    return `${feature}${value !== undefined ? `=${valueText(value)}` : ''}${action !== undefined ? ` → ${action}` : ''}`;
  }

  const id = t && typeof t === 'object' ? pick(t, 'id', 'impact', 'impacto') : pick(s, 'impact', 'impacto');
  if (id !== undefined) return String(id);
  return t !== undefined ? valueText(t) : '—';
}

function amount(v) {
  return isNum(v) ? signed(v) : valueText(v);
}

function suggestionTitle(s) {
  return `${targetText(s)}: ${amount(pick(s, 'current', 'atual'))} → ${amount(pick(s, 'suggested', 'sugerido'))}`;
}

// ---------------------------------------------------------------- aceitar / recusar

async function decide(name, s, accept, onChanged) {
  const id = pick(s, 'id');
  if (id === undefined) {
    dialogs.toast('Esta sugestão não tem id: não dá para aceitar nem recusar.', 'error', 5000);
    return;
  }

  const what = suggestionTitle(s);
  const ok = await dialogs.confirmDialog(accept
    ? {
      title: 'Aceitar a sugestão',
      message: `Aplicar em "${name}": ${what}? Vale na hora e fica no manifesto do projeto (seção "learning"), como um ajuste feito à mão.`,
      okLabel: 'Aceitar',
    }
    : {
      title: 'Recusar a sugestão',
      message: `Recusar a sugestão para ${targetText(s)}? Ela sai da lista e nada muda.`,
      okLabel: 'Recusar',
      danger: true,
    });
  if (!ok) return;

  const key = `${name}:${id}`;
  const method = accept ? 'learning/suggestions/accept' : 'learning/suggestions/reject';
  busy.add(key);
  onChanged();
  try {
    const result = await rpc.request(method, { name, id });
    if (result === false || (result && result.ok === false)) {
      throw new Error((result && (result.error || result.message)) || 'O Studio não aceitou a mudança.');
    }

    dialogs.toast(accept ? `Sugestão aplicada: ${what}.` : 'Sugestão recusada.', 'success', 3000);
  } catch (error) {
    dialogs.toast(rpcError(error, method), 'error', 6000);
  } finally {
    busy.delete(key);
  }

  await load(name, { force: true });
  onChanged();
}

// ---------------------------------------------------------------- desenho

function suggestionItem(name, s, onChanged) {
  const kind = kindOf(s);
  const k = KIND[kind] || { label: String(pick(s, 'kind', 'tipo') ?? '—'), title: '' };
  const at = toMs(pick(s, 'at', 'time', 'createdAt'));
  const current = pick(s, 'current', 'atual');
  const suggested = pick(s, 'suggested', 'sugerido');
  const delta = isNum(current) && isNum(suggested) ? Number(suggested) - Number(current) : null;
  const pending = isPending(s);
  const id = pick(s, 'id');
  const isBusy = busy.has(`${name}:${id}`);
  const status = String(pick(s, 'status', 'state', 'estado') ?? '');
  const reflex = pick(s, 'reflexo', 'reflex');

  return h('div', { class: `lr-sg${pending ? '' : ' done'}`, attrs: { role: 'listitem' } },
    h('div', { class: 'lr-sg-head' },
      h('span', { class: `badge lr-sg-kind lr-sg-kind-${kind || 'x'}`, text: k.label, title: k.title }),
      h('span', { class: 'mono lr-strong ellipsis', text: targetText(s), title: targetText(s) }),
      reflex && reflex !== name ? h('span', { class: 'muted small', text: `(${reflex})` }) : null,
      h('span', { class: 'grow' }),
      at !== null ? h('span', { class: 'mono muted small', text: clock(at), title: dateTime(at) }) : null),
    h('div', { class: 'lr-sg-change' },
      h('span', { class: 'muted small', text: 'atual' }),
      h('span', { class: `mono ${tone(current)}`, text: amount(current) }),
      h('span', { class: 'lr-sg-arrow', text: '→' }),
      h('span', { class: 'muted small', text: 'sugerido' }),
      h('span', { class: `mono lr-strong ${tone(suggested)}`, text: amount(suggested) }),
      delta !== null ? h('span', { class: `mono small ${tone(delta)}`, text: `(${signed(delta)})`, title: 'Diferença' }) : null),
    h('div', { class: 'lr-sg-reason small' },
      h('span', { class: 'muted', text: 'Por quê: ' }),
      h('span', { text: String(pick(s, 'reason', 'motivo') ?? '—') })),
    pending
      ? h('div', { class: 'row lr-sg-buttons' },
        h('button', {
          type: 'button',
          class: 'btn small primary',
          text: isBusy ? 'Aplicando…' : 'Aceitar',
          disabled: isBusy,
          title: 'Aplica a mudança (como um ajuste feito à mão na aba Impactos/Bom senso)',
          dataset: { fk: `sg-accept:${id}` },
          onclick: () => decide(name, s, true, onChanged),
        }),
        h('button', {
          type: 'button',
          class: 'btn small',
          text: 'Recusar',
          disabled: isBusy,
          title: 'Descarta a sugestão (nada muda)',
          dataset: { fk: `sg-reject:${id}` },
          onclick: () => decide(name, s, false, onChanged),
        }))
      : h('div', { class: 'muted small', text: status ? `(${status})` : '' }));
}

/**
 * Aba Sugestões do reflexo <name>. onChanged: redesenhar (o painel compara a assinatura).
 */
export function suggestionsView(name, { onChanged }) {
  const e = name ? cache.get(name) : null;
  if (!e || !e.loaded) return h('div', { class: 'empty', text: 'Carregando…' });
  const parts = [];
  if (e.error) parts.push(h('div', { class: 'error-text small lr-error', text: e.error }));
  const sorted = e.list
    .map((s, i) => ({ s, i, t: toMs(pick(s, 'at', 'time', 'createdAt')), p: isPending(s) }))
    .sort((a, b) => (Number(b.p) - Number(a.p)) || ((b.t ?? -Infinity) - (a.t ?? -Infinity)) || b.i - a.i)
    .map((x) => x.s);

  if (!sorted.length) {
    if (!e.error) {
      parts.push(h('div', { class: 'lr-empty' },
        h('div', { class: 'lr-empty-title', text: 'Nenhuma sugestão pendente' }),
        h('p', { text: 'Depois de cada luta, o nível 4 ("Refletir") revê as decisões do reflexo e pode sugerir até 3 ajustes: o valor de um impacto ou um peso do bom senso. Elas aparecem aqui com o porquê e nada muda sem você aceitar.' }),
        h('p', { class: 'small', text: 'Precisa do projeto rodando, da IA local aberta e de um cérebro com o nível 4 ligado (ex.: o parceiro com a opção "reflexao").' })));
    }

    return h('div', null, parts);
  }

  const shown = sorted.slice(0, MAX_SHOWN);
  parts.push(h('div', { class: 'lr-sg-list', attrs: { role: 'list' } }, shown.map((s) => suggestionItem(name, s, onChanged))));
  if (sorted.length > shown.length) parts.push(h('div', { class: 'muted small', text: `Mostrando ${shown.length} de ${sorted.length} sugestões.` }));
  return h('div', null, parts);
}
