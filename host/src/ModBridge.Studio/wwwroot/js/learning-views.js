// Desenho das abas do painel "Aprendizado" (learning-panel.js): Agora, Decisões, Pesos, Impactos e Bom senso, mais os
// formatadores usados pelo painel, pelos diálogos (learning-actions.js) e pela Curva (learning-curve.js).
// Funções puras: recebem o retorno dos RPCs learning/* (docs/propostas/APRENDIZADO-3-NIVEIS.md §9.3) e um ctx com o
// estado da tela e as ações; devolvem o elemento. Campo ausente vira "—" (um retorno incompleto não quebra o painel) e
// toda lista tem um teto de itens desenhados (o resto fica de fora, com aviso).

import { h, formatTime } from './util.js';

const MAX_FEATURES = 80;
const MAX_SCORES = 60;
const MAX_REWARDS = 60;
const MAX_ALTERNATIVES = 40;
const MAX_WHY = 15;
const MAX_WEIGHT_ROWS = 150;
const MAX_IMPACTS = 200;
const MAX_PRIORS = 300;
const MAX_RULES = 100;

/** Cadeado (célula/linha travada). */
export const LOCK_ICON =
  '<svg class="icon" viewBox="0 0 16 16" width="10" height="10" fill="none" stroke="currentColor" stroke-width="1.6" '
  + 'stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="3.5" y="7" width="9" height="7" rx="1"/>'
  + '<path d="M5.5 7V5a2.5 2.5 0 0 1 5 0v2"/></svg>';

/** Nível da decisão (learning/decisions → level). */
export const LEVEL = {
  0: { label: 'emergência', cls: 'lr-lvl-0', title: 'Emergência (Force): executou na hora, por cima dos níveis 2 e 3' },
  1: { label: 'reflexo', cls: 'lr-lvl-1', title: 'Nível 1: o reflexo decidiu pelos pesos' },
  2: { label: 'motor', cls: 'lr-lvl-2', title: 'Nível 2: o motor-llm escolheu a tática (o reflexo aprende observando)' },
};

/** Quem decidiu agora (learning/now → decidedBy). */
export const DECIDED_BY = {
  reflexo: { label: 'Reflexo (nível 1)', cls: 'lr-lvl-1', title: 'O reflexo decidiu pelos pesos' },
  motor: { label: 'Motor (nível 2)', cls: 'lr-lvl-2', title: 'A tática do motor-llm está em vigor' },
  emergencia: { label: 'Emergência', cls: 'lr-lvl-0', title: 'Uma regra de emergência (Force) passou por cima de tudo' },
  nenhum: { label: 'Ninguém', cls: '', title: 'Nada decidido agora (parado, nada a perceber ou só "nada")' },
};

const KIND = {
  evento: { label: 'evento', title: 'Por evento do jogo (On): dano, morte, mudança de alvo…' },
  continuo: { label: 'contínuo', title: 'Enquanto a condição valer (While + PerSecond)' },
  manual: { label: 'manual', title: 'ctx.Reflexes.Reward(...) chamado pelos scripts' },
};

const RULE = {
  proibir: { label: 'proibir', cls: 'lr-rule-proibir', title: 'Forbid: a ação sai da lista antes de qualquer nível decidir' },
  emergencia: { label: 'emergência', cls: 'lr-rule-emergencia', title: 'Force: executa na hora, por cima dos níveis 2 e 3' },
};

// ---------------------------------------------------------------- formatadores

export function isNum(v) {
  return v !== null && v !== undefined && v !== '' && typeof v !== 'boolean' && Number.isFinite(Number(v));
}

/** Instante em ms (Unix): aceita ms, segundos (número pequeno) ou texto ISO. */
export function toMs(at) {
  if (at === null || at === undefined || at === '') return null;
  if (isNum(at)) {
    const n = Number(at);
    return n < 1e11 ? n * 1000 : n;
  }

  const parsed = Date.parse(String(at));
  return Number.isNaN(parsed) ? null : parsed;
}

/** "14:03:22". */
export function clock(at) {
  const ms = toMs(at);
  return ms === null ? '—' : formatTime(ms).slice(0, 8);
}

/** "20/12 14:03:22". */
export function dateTime(at) {
  const ms = toMs(at);
  if (ms === null) return '—';
  return new Date(ms).toLocaleString('pt-BR', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit' });
}

export function num(v, digits = 2) {
  if (!isNum(v)) return '—';
  return Number(v).toLocaleString('pt-BR', { maximumFractionDigits: digits });
}

/** "+1,25" / "−0,5" / "0" (o sinal carrega a polaridade junto com a cor). */
export function signed(v, digits = 2) {
  if (!isNum(v)) return '—';
  const n = Number(v);
  const text = Math.abs(n).toLocaleString('pt-BR', { maximumFractionDigits: digits });
  if (text === '0') return '0';
  return n > 0 ? `+${text}` : `\u2212${text}`;
}

/** Taxa de 0 a 1 (exploração, probabilidade) em %; acima de 1 já é porcentagem. */
export function rate(v, digits = 0) {
  if (!isNum(v)) return '—';
  const n = Number(v);
  const p = n > 1 ? n : n * 100;
  return `${p.toLocaleString('pt-BR', { maximumFractionDigits: digits })}%`;
}

/** Porcentagem de 0 a 100 (ex.: onTimePct). */
export function percent(v) {
  if (!isNum(v)) return '—';
  return `${Number(v).toLocaleString('pt-BR', { maximumFractionDigits: 0 })}%`;
}

/** "1 decisão" / "1.234 decisões". */
export function count(n, singular, pluralForm) {
  const v = isNum(n) ? Number(n) : 0;
  return `${v.toLocaleString('pt-BR')} ${v === 1 ? singular : pluralForm}`;
}

/** Classe de cor do texto: positivo (verde) / negativo (vermelho). */
export function tone(v) {
  if (!isNum(v)) return '';
  const n = Number(v);
  return n > 0 ? 'lr-pos' : n < 0 ? 'lr-neg' : '';
}

export function valueText(v) {
  if (v === null || v === undefined || v === '') return '—';
  if (v === true) return 'sim';
  if (v === false) return 'não';
  if (typeof v === 'number') return num(v);
  if (typeof v === 'object') return JSON.stringify(v);
  return String(v);
}

/** Chave da situação: texto, lista ou objeto. */
export function keyText(k) {
  if (k === null || k === undefined || k === '') return '';
  if (typeof k === 'string') return k;
  if (Array.isArray(k)) return k.map(valueText).join(' · ');
  if (typeof k === 'object') return Object.entries(k).map(([a, b]) => `${a}=${valueText(b)}`).join(' · ');
  return String(k);
}

export function idKey(id) {
  return id === null || id === undefined ? '' : String(id);
}

function reasonText(v) {
  if (v === null || v === undefined || v === '') return '';
  if (Array.isArray(v)) return v.map(String).join(', ');
  return String(v);
}

/** "característica=valor" de uma linha (feature + value). */
export function featureText(feature, value) {
  if (value === null || value === undefined || value === '') return String(feature ?? '');
  return `${feature}=${valueText(value)}`;
}

/** Valor da trava: número, ou "−∞"/"+∞" (texto com "inf"/"∞" ou número enorme). */
export function lockText(cell) {
  const v = cell.lockValue !== undefined && cell.lockValue !== null ? cell.lockValue : cell.weight;
  if (v === null || v === undefined) return '—';
  if (typeof v === 'string' && /inf|∞/i.test(v)) return v.trim().startsWith('+') ? '+∞' : '\u2212∞';
  if (!isNum(v)) return String(v);
  const n = Number(v);
  if (n <= -1e6) return '\u2212∞';
  if (n >= 1e6) return '+∞';
  return signed(n);
}

function lockNumber(cell) {
  const v = cell.lockValue !== undefined && cell.lockValue !== null ? cell.lockValue : cell.weight;
  if (typeof v === 'string' && /inf|∞/i.test(v)) return v.trim().startsWith('+') ? 1e9 : -1e9;
  return isNum(v) ? Number(v) : 0;
}

/** Texto de um número para um campo editável (pt-BR, sem separador de milhar). */
export function inputText(v) {
  return isNum(v) ? Number(v).toLocaleString('pt-BR', { maximumFractionDigits: 6, useGrouping: false }) : '';
}

/** Lê "−1,5", "-1.5", "2" → número; vazio → null; inválido → NaN. */
export function parseNumber(text) {
  const t = String(text ?? '').trim().replace(/\u2212/g, '-').replace(/\s/g, '').replace(',', '.');
  if (!t) return null;
  const n = Number(t);
  return Number.isFinite(n) ? n : NaN;
}

// ---------------------------------------------------------------- peças

export function section(title, total, ...content) {
  return h('div', { class: 'lr-section' },
    h('div', { class: 'lr-section-title' },
      h('span', { text: title }),
      total === null || total === undefined ? null : h('span', { class: 'panel-count', text: String(total) })),
    content);
}

function moreNote(total, shown, what) {
  return total > shown ? h('div', { class: 'muted small', text: `Mostrando ${shown} de ${total} ${what}.` }) : null;
}

function empty(text) {
  return h('div', { class: 'empty', text });
}

/** Barra que sai do meio: verde para a direita (positivo), vermelha para a esquerda (negativo). */
export function divergingBar(value, max, title) {
  const n = isNum(value) ? Number(value) : 0;
  const m = max > 0 ? max : 1;
  const f = Math.max(-1, Math.min(1, n / m));
  const fill = h('span', { class: `lr-bar-fill ${f >= 0 ? 'pos' : 'neg'}` });
  fill.style.left = `${f >= 0 ? 50 : 50 + f * 50}%`;
  fill.style.width = `${Math.abs(f) * 50}%`;
  return h('span', { class: 'lr-bar', title }, fill);
}

/** Fundo de uma célula do mapa de pesos: verde (positivo) ou vermelho (negativo), mais forte quanto maior o |peso|. */
function heatStyle(weight, max) {
  if (!isNum(weight) || Number(weight) === 0) return undefined;
  const n = Number(weight);
  const strength = Math.min(1, Math.abs(n) / (max > 0 ? max : 1));
  const amount = Math.round(10 + strength * 38);
  return { background: `color-mix(in srgb, var(${n > 0 ? '--lr-pos' : '--lr-neg'}) ${amount}%, transparent)` };
}

/** Legenda do mapa de pesos (vai na faixa de ferramentas da aba). */
export function weightsLegend() {
  return h('span', { class: 'lr-legend', title: 'Cor divergente: vermelho = a ação piora nessa situação, verde = melhora, cinza = neutro. O número na célula é o peso (com sinal).' },
    h('span', { class: 'muted small', text: 'ruim' }),
    h('span', { class: 'lr-legend-bar' }),
    h('span', { class: 'muted small', text: 'bom' }),
    h('span', { class: 'lr-legend-lock', html: LOCK_ICON }),
    h('span', { class: 'muted small', text: 'travado' }));
}

/**
 * Campo numérico que grava ao sair (ou Enter); Esc volta o valor. Aceita vírgula ou ponto.
 * fk: chave estável (o painel devolve o foco ao mesmo campo depois de redesenhar).
 */
export function numberInput({ value, fk, title, onCommit, min }) {
  const original = inputText(value);
  const input = h('input', {
    type: 'text',
    class: 'input small lr-num',
    value: original,
    title,
    spellcheck: false,
    dataset: { fk },
    attrs: { inputmode: 'decimal' },
  });
  input.addEventListener('keydown', (event) => {
    if (event.key === 'Enter') {
      event.preventDefault();
      input.blur();
    } else if (event.key === 'Escape') {
      event.preventDefault();
      event.stopPropagation();
      input.value = original;
      input.classList.remove('invalid');
      input.blur();
    }
  });
  input.addEventListener('change', () => {
    const n = parseNumber(input.value);
    if (n === null || Number.isNaN(n) || (min !== undefined && n < min)) {
      input.classList.add('invalid');
      input.title = min !== undefined ? `Informe um número a partir de ${num(min)} (ex.: 2,5).` : 'Informe um número (ex.: -1,5).';
      return;
    }

    input.classList.remove('invalid');
    input.title = title || '';
    if (inputText(n) === original) return;
    onCommit(n, input);
  });
  return input;
}

// ---------------------------------------------------------------- Agora

function tacticView(until) {
  const ms = toMs(until);
  if (ms === null) return null;
  const left = ms - Date.now();
  if (left <= 0) return h('span', { class: 'muted small', text: `tática até ${clock(until)} (terminou)` });
  return h('span', {
    class: 'small',
    title: 'A tática do motor (nível 2) vale até esta hora, se a chave da situação não mudar',
    text: `tática até ${clock(until)} (faltam ${num(left / 1000, 1)} s)`,
  });
}

/**
 * Aba Agora (learning/now).
 * @param {object|null} now
 * @param {{live: boolean, loaded: boolean}} ctx
 */
export function nowView(now, ctx) {
  if (!now) return empty(ctx.loaded ? 'Sem leitura do reflexo agora.' : 'Carregando…');
  const decided = DECIDED_BY[now.decidedBy] || { label: now.decidedBy || '—', cls: '', title: '' };
  const features = Array.isArray(now.features) ? now.features : [];
  const scores = Array.isArray(now.scores) ? now.scores : [];
  const key = keyText(now.key);
  const parts = [];

  parts.push(h('div', { class: 'lr-now-head' },
    h('span', { class: 'field-label', text: 'Quem decidiu' }),
    h('span', { class: `badge lr-level ${decided.cls}`, text: decided.label, title: decided.title }),
    h('span', { class: 'field-label', text: 'Ação' }),
    h('span', { class: 'mono lr-action-now', text: now.currentAction || 'nada' }),
    tacticView(now.tacticUntil),
    now.critical ? h('span', { class: 'badge lr-critical', text: 'perigo crítico', title: 'Minha vida ou a do dono abaixo do limite: sem exploração enquanto durar' }) : null,
    h('span', { class: 'grow' }),
    now.at ? h('span', { class: 'muted small mono', text: `lido às ${clock(now.at)}` }) : null));

  if (key) {
    parts.push(h('div', { class: 'muted small ellipsis', title: `Chave da situação (quando muda, o árbitro pode chamar o nível 2): ${key}` },
      h('span', { text: 'chave: ' }), h('span', { class: 'mono', text: key })));
  }

  if (!ctx.live) {
    parts.push(h('div', { class: 'lr-note', text: 'Rode o projeto para ver ao vivo: parado, não há situação atual.' }));
  }

  const shownFeatures = features.slice(0, MAX_FEATURES);
  parts.push(section('Situação (características)', features.length,
    shownFeatures.length
      ? h('div', { class: 'lr-features' }, shownFeatures.map((f) => {
        const label = f.label || f.name || '';
        const text = valueText(f.value);
        return h('div', { class: 'lr-feature', title: `${f.name}=${text}` },
          h('span', { class: 'muted ellipsis', text: label }),
          h('span', { class: 'mono ellipsis lr-strong', text }));
      }))
      : h('div', { class: 'muted small', text: ctx.live ? 'Nada percebido agora (a percepção devolveu nulo ou nenhuma característica valeu).' : 'Sem situação: o projeto está parado.' }),
    moreNote(features.length, shownFeatures.length, 'características')));

  parts.push(section('Nota de cada ação', scores.length, scoresTable(scores, now.currentAction)));
  return h('div', { class: 'lr-now' }, parts);
}

function scoresTable(scores, current) {
  if (!scores.length) return h('div', { class: 'muted small', text: 'Sem notas agora.' });
  const shown = scores.slice(0, MAX_SCORES);
  let max = 0;
  for (const s of shown) if (isNum(s.score)) max = Math.max(max, Math.abs(Number(s.score)));
  let best = null;
  for (const s of shown) {
    if (s.allowed === false || !isNum(s.score)) continue;
    if (!best || Number(s.score) > Number(best.score)) best = s;
  }

  const hasProb = shown.some((s) => isNum(s.prob));
  const hasLlm = shown.some((s) => isNum(s.probLlm));
  const columns = ['minmax(90px, 0.7fr)', 'minmax(110px, 1fr)', '64px']
    .concat(hasProb ? ['70px'] : [], hasLlm ? ['70px'] : [], ['minmax(110px, 1fr)'])
    .join(' ');

  const head = h('div', { class: 'lr-grid-row head', style: { gridTemplateColumns: columns } },
    h('span', { text: 'Ação' }),
    h('span', { text: 'Nota' }),
    h('span', { class: 'lr-right', text: 'valor' }),
    hasProb ? h('span', { class: 'lr-right', text: 'Motor', title: 'Probabilidade final do motor (LLM + camada aprendida)' }) : null,
    hasLlm ? h('span', { class: 'lr-right', text: 'LLM', title: 'Probabilidade só do LLM (antes da camada aprendida)' }) : null,
    h('span', { text: '' }));

  const rows = shown.map((s) => {
    const blocked = s.allowed === false;
    const isCurrent = !!current && s.action === current;
    const isBest = best === s;
    const reason = reasonText(s.blockedBy);
    const note = blocked
      ? h('span', { class: 'muted small ellipsis', text: `bloqueada${reason ? `: ${reason}` : ''}`, title: reason || 'Fora da lista (condição, proibição ou intervalo)' })
      : h('span', { class: 'small ellipsis' },
        isCurrent ? h('span', { class: 'badge ok', text: 'em execução' }) : null,
        isBest && !isCurrent ? h('span', { class: 'muted', text: 'melhor nota' }) : null);
    return h('div', {
      class: `lr-grid-row${blocked ? ' blocked' : ''}${isCurrent ? ' current' : ''}`,
      style: { gridTemplateColumns: columns },
    },
    h('span', { class: 'mono ellipsis lr-act', text: s.action, title: s.action }),
    divergingBar(s.score, max, `Nota ${signed(s.score)}`),
    h('span', { class: `mono lr-right ${tone(s.score)}`, text: signed(s.score) }),
    hasProb ? h('span', { class: 'mono lr-right', text: rate(s.prob) }) : null,
    hasLlm ? h('span', { class: 'mono lr-right muted', text: rate(s.probLlm) }) : null,
    note);
  });

  return h('div', { class: 'lr-grid' }, head, rows, moreNote(scores.length, shown.length, 'ações'));
}

// ---------------------------------------------------------------- Decisões

/**
 * Aba Decisões (learning/decisions): linha do tempo, mais novas primeiro.
 * ctx: {expanded: Set<string>, onToggle(id), onLoadMore(), loadingMore, end, loaded, max}
 */
export function decisionsView(list, ctx) {
  if (!list.length) {
    return empty(ctx.loaded
      ? 'Nenhuma decisão gravada ainda. Elas aparecem quando o reflexo age (uma ação diferente de "nada").'
      : 'Carregando…');
  }

  const items = list.map((d) => decisionItem(d, ctx));
  const footer = h('div', { class: 'lr-more' },
    h('span', { class: 'muted small', text: count(list.length, 'decisão carregada', 'decisões carregadas') }),
    list.length >= ctx.max
      ? h('span', { class: 'muted small', text: `limite de ${ctx.max} na tela (as mais antigas continuam no histórico gravado)` })
      : ctx.end
        ? h('span', { class: 'muted small', text: 'início do histórico' })
        : h('button', {
          type: 'button',
          class: 'btn small',
          text: ctx.loadingMore ? 'Carregando…' : 'Carregar mais',
          disabled: !!ctx.loadingMore,
          title: 'Busca as decisões mais antigas',
          onclick: () => ctx.onLoadMore(),
        }));
  return h('div', null, h('div', { class: 'lr-timeline', attrs: { role: 'list' } }, items), footer);
}

function decisionItem(d, ctx) {
  const id = idKey(d.id);
  const open = ctx.expanded.has(id);
  const level = LEVEL[d.level] || { label: d.level === null || d.level === undefined ? '—' : String(d.level), cls: '', title: '' };
  const key = keyText(d.key);
  const toggle = () => ctx.onToggle(id);
  const flags = [];
  if (d.explored) flags.push(h('span', { class: 'badge warn', text: 'explorou', title: 'Escolheu uma ação plausível que não era a melhor, para aprender' }));
  if (d.executed === false) flags.push(h('span', { class: 'badge lr-badge-neg', text: 'não executada', title: 'Não foi para o jogo (ex.: o motor respondeu fora do prazo)' }));
  if (d.closed === false) flags.push(h('span', { class: 'badge', text: 'aberta', title: 'Ainda dentro da janela: pode receber recompensas' }));

  return h('div', { class: `lr-dec${open ? ' open' : ''}`, attrs: { role: 'listitem' } },
    h('div', {
      class: 'lr-dec-line',
      tabIndex: 0,
      attrs: { role: 'button', 'aria-expanded': open ? 'true' : 'false' },
      title: `#${id}`,
      onclick: toggle,
      onkeydown: (event) => {
        if (event.key === 'Enter' || event.key === ' ') {
          event.preventDefault();
          toggle();
        }
      },
    },
    h('span', { class: 'mono muted', text: clock(d.at), title: dateTime(d.at) }),
    h('span', null, h('span', { class: `badge lr-level ${level.cls}`, text: level.label, title: level.title })),
    h('span', { class: 'mono ellipsis lr-strong', text: d.action || 'nada', title: d.action }),
    h('span', { class: 'lr-dec-flags' }, flags),
    h('span', { class: `mono lr-right lr-total ${tone(d.total)}`, text: signed(d.total), title: 'Retorno G: a soma das recompensas creditadas a esta decisão' }),
    h('span', { class: 'muted small ellipsis', text: key, title: key || undefined })),
    open ? decisionDetails(d) : null);
}

function decisionDetails(d) {
  const features = Array.isArray(d.features) ? d.features : [];
  const alternatives = Array.isArray(d.alternatives) ? d.alternatives : [];
  const rewards = Array.isArray(d.rewards) ? d.rewards : [];
  const why = (Array.isArray(d.why) ? d.why : [])
    .filter((w) => isNum(w.weight))
    .sort((a, b) => Math.abs(Number(b.weight)) - Math.abs(Number(a.weight)));
  const at = toMs(d.at);

  const situation = features.length
    ? h('div', { class: 'lr-chips' }, features.slice(0, MAX_FEATURES).map((f) => h('span', { class: 'lr-chip', text: featureText(f.name, f.value) })))
    : h('div', { class: 'muted small', text: 'Sem características gravadas.' });

  const shownAlt = alternatives.slice(0, MAX_ALTERNATIVES);
  const hasProb = shownAlt.some((a) => isNum(a.prob));
  const hasLlm = shownAlt.some((a) => isNum(a.probLlm));
  const altColumns = ['minmax(90px, 0.6fr)', '64px'].concat(hasProb ? ['70px'] : [], hasLlm ? ['70px'] : [], ['minmax(0, 1fr)']).join(' ');
  const altTable = shownAlt.length
    ? h('div', { class: 'lr-grid' },
      h('div', { class: 'lr-grid-row head', style: { gridTemplateColumns: altColumns } },
        h('span', { text: 'Ação' }), h('span', { class: 'lr-right', text: 'Nota' }),
        hasProb ? h('span', { class: 'lr-right', text: 'Motor' }) : null,
        hasLlm ? h('span', { class: 'lr-right', text: 'LLM' }) : null,
        h('span', { text: '' })),
      shownAlt.map((a) => {
        const chosen = a.action === d.action;
        return h('div', { class: `lr-grid-row${chosen ? ' current' : ''}`, style: { gridTemplateColumns: altColumns } },
          h('span', { class: 'mono ellipsis lr-act', text: a.action }),
          h('span', { class: `mono lr-right ${tone(a.score)}`, text: signed(a.score) }),
          hasProb ? h('span', { class: 'mono lr-right', text: rate(a.prob) }) : null,
          hasLlm ? h('span', { class: 'mono lr-right muted', text: rate(a.probLlm) }) : null,
          h('span', { class: 'small muted', text: chosen ? 'escolhida' : '' }));
      }))
    : h('div', { class: 'muted small', text: 'Sem alternativas gravadas.' });

  const shownRewards = rewards.slice(0, MAX_REWARDS);
  const rewardTable = shownRewards.length
    ? h('div', { class: 'lr-grid' },
      h('div', { class: 'lr-grid-row head lr-reward-row' },
        h('span', { text: 'Impacto' }), h('span', { class: 'lr-right', text: 'Valor' }), h('span', { text: 'Detalhe' }), h('span', { class: 'lr-right', text: 'Quando' })),
      shownRewards.map((r) => {
        const rAt = toMs(r.at);
        const after = at !== null && rAt !== null ? `+${num((rAt - at) / 1000, 1)} s` : clock(r.at);
        return h('div', { class: 'lr-grid-row lr-reward-row' },
          h('span', { class: 'mono ellipsis', text: r.impact || '—', title: r.impact }),
          h('span', { class: `mono lr-right ${tone(r.value)}`, text: signed(r.value) }),
          h('span', { class: 'small ellipsis', text: r.detail || '', title: r.detail || undefined }),
          h('span', { class: 'mono lr-right muted', text: after, title: dateTime(r.at) }));
      }),
      moreNote(rewards.length, shownRewards.length, 'recompensas'))
    : h('div', { class: 'muted small', text: d.closed === false ? 'Nenhuma recompensa ainda (a decisão continua aberta).' : 'Nenhuma recompensa chegou na janela.' });

  const totalLine = h('div', { class: 'lr-total-line' },
    h('span', { class: 'field-label', text: 'Total (G)' }),
    h('span', { class: `mono lr-total ${tone(d.total)}`, text: signed(d.total) }),
    h('span', { class: 'muted small', text: d.closed === false ? 'aberta: ainda pode receber recompensas' : 'fechada' }),
    h('span', { class: 'muted small', text: d.executed === false ? '· não executada (só o resultado foi avisado ao motor)' : '· executada' }),
    d.explored ? h('span', { class: 'muted small', text: '· explorou' }) : null);

  const shownWhy = why.slice(0, MAX_WHY);
  let whyMax = 0;
  for (const w of shownWhy) whyMax = Math.max(whyMax, Math.abs(Number(w.weight)));
  const whyView = shownWhy.length
    ? h('div', { class: 'lr-grid' }, shownWhy.map((w) => h('div', { class: 'lr-grid-row lr-why-row' },
      h('span', { class: 'mono ellipsis', text: w.feature, title: w.feature }),
      divergingBar(w.weight, whyMax, `Peso ${signed(w.weight)}`),
      h('span', { class: `mono lr-right ${tone(w.weight)}`, text: signed(w.weight) }))),
    moreNote(why.length, shownWhy.length, 'características'))
    : h('div', { class: 'muted small', text: 'Sem detalhe do porquê (decisão de emergência ou do motor sem pesos).' });

  return h('div', { class: 'lr-dec-body' },
    section('Situação', features.length, situation),
    section('Alternativas', alternatives.length, altTable),
    section('Recompensas que chegaram depois', rewards.length, rewardTable, totalLine),
    section('Por que fez isso?', null,
      h('div', { class: 'muted small', text: 'As características que mais pesaram para esta ação (maior |peso| primeiro).' }),
      whyView));
}

// ---------------------------------------------------------------- Pesos

const SORTS = {
  name: (a, b) => featureText(a.feature, a.value).localeCompare(featureText(b.feature, b.value), 'pt-BR'),
  evidence: (a, b) => (Number(b.count) || 0) - (Number(a.count) || 0),
  strength: (a, b) => rowStrength(b) - rowStrength(a),
};

function rowStrength(row) {
  let max = 0;
  for (const c of row.cells || []) if (isNum(c.weight)) max = Math.max(max, Math.abs(Number(c.weight)));
  return max;
}

/** Opções de ordem das linhas (para o select da faixa de ferramentas). */
export const WEIGHT_SORTS = [
  ['name', 'Por característica'],
  ['evidence', 'Mais evidência (n)'],
  ['strength', 'Maior |peso|'],
];

/**
 * Aba Pesos (learning/weights): mapa característica=valor × ação.
 * ctx: {filter, sort, onEdit(row, cell, anchor)}
 */
export function weightsView(w, ctx) {
  if (!w) return empty('Carregando…');
  const actions = (Array.isArray(w.actions) ? w.actions : []).map(String);
  const all = Array.isArray(w.rows) ? w.rows : [];
  if (!actions.length) return empty('Nenhuma ação declarada neste reflexo.');

  const tokens = String(ctx.filter || '').toLowerCase().split(/\s+/).filter(Boolean);
  const filtered = tokens.length
    ? all.filter((r) => {
      const hay = `${featureText(r.feature, r.value)} ${r.label || ''}`.toLowerCase();
      return tokens.every((t) => hay.includes(t));
    })
    : all.slice();
  const sorter = SORTS[ctx.sort];
  if (sorter) filtered.sort(sorter);
  const rows = filtered.slice(0, MAX_WEIGHT_ROWS);

  const bias = Array.isArray(w.bias) ? w.bias : [];
  const biasByAction = new Map(bias.map((b) => [String(b.action), b.weight]));
  let max = 1;
  const consider = (v) => {
    if (isNum(v) && Math.abs(Number(v)) < 1e6) max = Math.max(max, Math.abs(Number(v)));
  };
  for (const b of bias) consider(b.weight);
  for (const r of rows) for (const c of r.cells || []) consider(c.weight);

  const columns = `minmax(150px, 1.4fr) 44px repeat(${actions.length}, minmax(56px, 1fr))`;
  const grid = h('div', { class: 'lr-heat', style: { gridTemplateColumns: columns }, attrs: { role: 'grid', 'aria-label': 'Pesos: característica × ação' } });
  grid.appendChild(h('div', { class: 'lr-heat-h', text: 'Característica = valor' }));
  grid.appendChild(h('div', { class: 'lr-heat-h lr-right', text: 'n', title: 'Quantas decisões tiveram esta característica (evidência)' }));
  for (const a of actions) grid.appendChild(h('div', { class: 'lr-heat-h lr-heat-act ellipsis', text: a, title: a }));

  if (biasByAction.size) {
    grid.appendChild(h('div', { class: 'lr-heat-label', title: 'Viés da ação: vale em toda situação (o bom senso pode mudá-lo com Bias)' },
      h('span', { class: 'ellipsis lr-italic', text: 'viés (sempre)' })));
    grid.appendChild(h('div', { class: 'lr-heat-n', text: '' }));
    for (const a of actions) {
      const v = biasByAction.get(a);
      grid.appendChild(h('div', { class: 'lr-cell lr-cell-static', style: heatStyle(v, max), title: `Viés de ${a}: ${signed(v)}` },
        h('span', { class: 'lr-cell-w', text: isNum(v) ? signed(v) : '·' })));
    }
  }

  for (const row of rows) {
    const cells = new Map((row.cells || []).map((c) => [String(c.action), c]));
    const anyLocked = (row.cells || []).some((c) => c.locked);
    const text = featureText(row.feature, row.value);
    grid.appendChild(h('div', { class: 'lr-heat-label', title: row.label ? `${row.label}\n${text}` : text },
      h('span', { class: 'mono ellipsis', text }),
      anyLocked ? h('span', { class: 'badge lr-badge-lock', title: 'Tem peso travado: o aprendizado não mexe nele' },
        h('span', { class: 'lr-lock-inline', html: LOCK_ICON }), h('span', { text: 'travada' })) : null));
    grid.appendChild(h('div', { class: 'lr-heat-n mono', text: isNum(row.count) ? num(row.count, 0) : '—' }));
    for (const a of actions) {
      grid.appendChild(heatCell(row, cells.get(a) || { action: a, weight: null, count: 0, locked: false, lockValue: null }, max, ctx));
    }
  }

  const info = [
    count(all.length, 'linha', 'linhas'),
    tokens.length ? `${filtered.length} com o filtro` : null,
    filtered.length > rows.length ? `mostrando ${rows.length} (filtre para ver as outras)` : null,
  ].filter(Boolean).join(' · ');

  return h('div', null,
    all.length
      ? h('div', { class: 'lr-heat-wrap' }, grid)
      : h('div', { class: 'muted small', text: 'Nada aprendido ainda: os pesos aparecem depois das primeiras decisões com recompensa (o bom senso vale desde o começo).' }),
    h('div', { class: 'muted small lr-heat-foot', text: info }));
}

function heatCell(row, cell, max, ctx) {
  const locked = !!cell.locked;
  const has = isNum(cell.weight) || locked;
  const text = locked ? lockText(cell) : has ? signed(cell.weight) : '·';
  const title = [
    `${featureText(row.feature, row.value)} × ${cell.action}`,
    `peso ${has ? signed(cell.weight) : '—'}`,
    count(cell.count, 'vez', 'vezes'),
    locked ? `travado em ${lockText(cell)}` : null,
    'Clique para editar, travar ou destravar',
  ].filter(Boolean).join('\n');
  return h('button', {
    type: 'button',
    class: `lr-cell${locked ? ' locked' : ''}${has ? '' : ' empty'}`,
    style: heatStyle(locked ? lockNumber(cell) : cell.weight, max),
    title,
    attrs: { 'aria-label': title.replace(/\n/g, ', ') },
    onclick: (event) => ctx.onEdit(row, cell, event.currentTarget),
  },
  locked ? h('span', { class: 'lr-lock', html: LOCK_ICON }) : null,
  h('span', { class: 'lr-cell-w', text }),
  isNum(cell.count) && Number(cell.count) > 0 ? h('span', { class: 'lr-cell-n', text: compact(cell.count) }) : null);
}

function compact(n) {
  const v = Number(n);
  if (v >= 1e6) return `${num(v / 1e6, 1)} mi`;
  if (v >= 1e4) return `${num(v / 1e3, 0)} mil`;
  return v.toLocaleString('pt-BR');
}

// ---------------------------------------------------------------- Impactos

/**
 * Aba Impactos (learning/impacts): tabela editável.
 * ctx: {onSet(impact, patch)} — patch: {value} | {windowS} | {halfLifeS} | {enabled} | {reset: true}
 */
export function impactsView(list, ctx) {
  if (!list) return empty('Carregando…');
  if (!list.length) return empty('Nenhum impacto declarado. Eles dizem o que é bom ou ruim: r.Impacts(...) e r.Impact(...) no Configure do reflexo.');
  const shown = list.slice(0, MAX_IMPACTS);
  return h('div', null,
    h('div', { class: 'lr-table lr-impacts', attrs: { role: 'table' } },
      h('div', { class: 'lr-tr head', attrs: { role: 'row' } },
        h('span', { text: 'Ativo' }),
        h('span', { text: 'Impacto' }),
        h('span', { text: 'Tipo' }),
        h('span', { text: 'Valor' }),
        h('span', { text: 'Janela (s)', title: 'Por quanto tempo depois de uma decisão o impacto ainda conta para ela' }),
        h('span', { text: 'Meia-vida (s)', title: 'Crédito pela distância no tempo: a cada meia-vida, metade' }),
        h('span', { text: 'Causal', title: 'Divide o crédito pela entidade envolvida (a decisão com o mesmo alvo leva mais)' }),
        h('span', { text: '' })),
      shown.map((i) => impactRow(i, ctx))),
    moreNote(list.length, shown.length, 'impactos'));
}

function impactRow(i, ctx) {
  const id = String(i.id);
  const enabled = h('input', {
    type: 'checkbox',
    checked: i.enabled !== false,
    title: i.enabled !== false ? 'Ativo (desmarque para o impacto não contar mais)' : 'Desligado (marque para voltar a contar)',
    dataset: { fk: `impact:${id}:enabled` },
    attrs: { 'aria-label': `Ativo: ${i.label || id}` },
    onchange: () => ctx.onSet(i, { enabled: enabled.checked }),
  });
  const kind = KIND[i.kind] || { label: i.kind || '—', title: '' };
  const unit = i.kind === 'continuo' ? 'por segundo' : i.perAmount ? 'por ponto' : '';
  const unitTitle = i.kind === 'continuo'
    ? 'Soma este valor a cada segundo enquanto a condição valer'
    : i.perAmount
      ? `Multiplica pela quantidade do evento${typeof i.perAmount === 'string' ? ` ("${i.perAmount}")` : ''} (onde a vida é em corações, 1 coração = 2 pontos)`
      : 'Valor fixo por evento';

  return h('div', { class: `lr-tr${i.enabled === false ? ' off' : ''}${i.overridden ? ' changed' : ''}`, attrs: { role: 'row' } },
    h('div', { class: 'lr-td' }, enabled),
    h('div', { class: 'lr-td lr-stack' },
      h('span', { class: 'ellipsis lr-strong', text: i.label || id, title: i.label || id }),
      h('span', { class: 'muted small ellipsis', text: i.description || id, title: [i.description, `id: ${id}`].filter(Boolean).join('\n') })),
    h('div', { class: 'lr-td' }, h('span', { class: `badge lr-kind-${i.kind || 'x'}`, text: kind.label, title: kind.title })),
    h('div', { class: 'lr-td' },
      numberInput({
        value: i.value,
        fk: `impact:${id}:value`,
        title: `Valor (padrão do código: ${signed(i.defaultValue)})`,
        onCommit: (v) => ctx.onSet(i, { value: v }),
      }),
      unit ? h('span', { class: 'muted small', text: unit, title: unitTitle }) : null),
    h('div', { class: 'lr-td' },
      numberInput({ value: i.windowS, fk: `impact:${id}:windowS`, title: 'Janela em segundos', min: 0, onCommit: (v) => ctx.onSet(i, { windowS: v }) })),
    h('div', { class: 'lr-td' },
      numberInput({ value: i.halfLifeS, fk: `impact:${id}:halfLifeS`, title: 'Meia-vida em segundos', min: 0, onCommit: (v) => ctx.onSet(i, { halfLifeS: v }) })),
    h('div', { class: 'lr-td small', text: i.causal === false ? 'não' : 'sim' }),
    h('div', { class: 'lr-td' },
      i.overridden
        ? [
          h('span', { class: 'badge warn', text: 'alterado', title: `Mudado no Studio (manifesto, seção "learning"). Padrão do código: ${signed(i.defaultValue)}` }),
          h('button', {
            type: 'button',
            class: 'link-btn small',
            text: 'voltar ao padrão',
            title: `Volta ao valor do código (${signed(i.defaultValue)}) e às opções dele`,
            onclick: () => ctx.onSet(i, { reset: true }),
          }),
        ]
        : null));
}

// ---------------------------------------------------------------- Bom senso

/**
 * Aba Bom senso (learning/priors): pesos iniciais editáveis + regras proibir/emergência (só leitura).
 * ctx: {onSet(prior, patch)} — patch: {weight} | {reset: true}
 */
export function priorsView(p, ctx) {
  if (!p) return empty('Carregando…');
  const priors = Array.isArray(p.priors) ? p.priors : [];
  const rules = Array.isArray(p.rules) ? p.rules : [];
  const shownPriors = priors.slice(0, MAX_PRIORS);
  const shownRules = rules.slice(0, MAX_RULES);

  const priorTable = shownPriors.length
    ? h('div', { class: 'lr-table lr-priors', attrs: { role: 'table' } },
      h('div', { class: 'lr-tr head', attrs: { role: 'row' } },
        h('span', { text: 'Característica = valor' }), h('span', { text: 'Ação' }), h('span', { text: 'Peso' }), h('span', { text: 'Padrão' }), h('span', { text: '' })),
      shownPriors.map((prior) => priorRow(prior, ctx)))
    : h('div', { class: 'muted small', text: 'Nenhum peso inicial: r.Prior("característica=valor", "ação", peso) no Configure.' });

  const ruleTable = shownRules.length
    ? h('div', { class: 'lr-table lr-rules', attrs: { role: 'table' } },
      h('div', { class: 'lr-tr head', attrs: { role: 'row' } }, h('span', { text: 'Regra' }), h('span', { text: 'Ação' }), h('span', { text: 'Quando' })),
      shownRules.map((r) => {
        const rule = RULE[r.kind] || { label: r.kind || '—', cls: '', title: '' };
        return h('div', { class: 'lr-tr', attrs: { role: 'row' } },
          h('div', { class: 'lr-td' }, h('span', { class: `badge ${rule.cls}`, text: rule.label, title: rule.title })),
          h('div', { class: 'lr-td mono ellipsis', text: r.action, title: r.action }),
          h('div', { class: 'lr-td small ellipsis', text: r.description || '—', title: r.description || undefined }));
      }))
    : h('div', { class: 'muted small', text: 'Nenhuma regra: r.Forbid("ação").When(...) (nunca) e r.Force("ação").When(...) (emergência).' });

  return h('div', null,
    section('Pesos iniciais', priors.length, priorTable, moreNote(priors.length, shownPriors.length, 'pesos')),
    section('Regras do código (só leitura)', rules.length, ruleTable, moreNote(rules.length, shownRules.length, 'regras')));
}

function priorRow(prior, ctx) {
  const text = featureText(prior.feature, prior.value);
  const fk = `prior:${text}:${prior.action}`;
  return h('div', { class: `lr-tr${prior.overridden ? ' changed' : ''}`, attrs: { role: 'row' } },
    h('div', { class: 'lr-td mono ellipsis', text, title: text }),
    h('div', { class: 'lr-td mono ellipsis', text: prior.action, title: prior.action }),
    h('div', { class: 'lr-td' },
      numberInput({
        value: prior.weight,
        fk,
        title: `Peso inicial (padrão do código: ${signed(prior.defaultWeight)})`,
        onCommit: (v) => ctx.onSet(prior, { weight: v }),
      })),
    h('div', { class: `lr-td mono ${tone(prior.defaultWeight)}`, text: signed(prior.defaultWeight) }),
    h('div', { class: 'lr-td' },
      prior.overridden
        ? [
          h('span', { class: 'badge warn', text: 'alterado', title: 'Mudado no Studio (manifesto, seção "learning")' }),
          h('button', { type: 'button', class: 'link-btn small', text: 'voltar ao padrão', onclick: () => ctx.onSet(prior, { reset: true }) }),
        ]
        : null));
}
