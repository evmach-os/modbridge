// Aba "Curva" do painel Aprendizado: recompensa média e exploração no tempo (learning/curve), em SVG simples, sem
// biblioteca. São dois gráficos pequenos, um sobre o outro, com o mesmo eixo do tempo (escalas diferentes não dividem um
// eixo y), grade discreta, mira + dica ao passar o mouse (nos dois ao mesmo tempo) e a tabela dos números ("Ver os
// números") para quem não lê o gráfico.

import { h } from './util.js';
import { isNum, toMs, signed, rate, num, dateTime } from './learning-views.js';

const NS = 'http://www.w3.org/2000/svg';
const HEIGHT = 112;
const MARGIN = { left: 52, right: 16, top: 8, bottom: 20 };
/** Pontos demais (24 h por minuto = 1.440) ainda cabem; acima disso, só os mais recentes. */
const MAX_POINTS = 5000;
const MAX_TABLE_ROWS = 240;

function s(tag, attrs, ...children) {
  const el = document.createElementNS(NS, tag);
  for (const [key, value] of Object.entries(attrs || {})) {
    if (value !== null && value !== undefined) el.setAttribute(key, String(value));
  }

  for (const child of children.flat()) {
    if (child) el.appendChild(child);
  }

  return el;
}

/** [{at, avgReward, decisions, exploration}] → pontos em ordem de tempo; exploração como fração (0–1). */
function normalize(list) {
  const points = [];
  for (const p of Array.isArray(list) ? list : []) {
    const t = toMs(p.at);
    if (t === null) continue;
    points.push({
      t,
      reward: isNum(p.avgReward) ? Number(p.avgReward) : null,
      decisions: isNum(p.decisions) ? Number(p.decisions) : null,
      exploration: isNum(p.exploration) ? Number(p.exploration) : null,
    });
  }

  points.sort((a, b) => a.t - b.t);
  // Exploração em % (algum valor > 1): passa para fração.
  if (points.some((p) => p.exploration !== null && p.exploration > 1)) {
    for (const p of points) if (p.exploration !== null) p.exploration /= 100;
  }

  return points.length > MAX_POINTS ? points.slice(points.length - MAX_POINTS) : points;
}

function niceStep(span, ticks) {
  const raw = span / Math.max(1, ticks);
  const magnitude = 10 ** Math.floor(Math.log10(raw));
  const norm = raw / magnitude;
  const step = norm < 1.5 ? 1 : norm < 3 ? 2 : norm < 7 ? 5 : 10;
  return step * magnitude;
}

/** Domínio "redondo" e as marcas do eixo y. */
function niceDomain(lo, hi, ticks = 4) {
  if (!Number.isFinite(lo) || !Number.isFinite(hi)) {
    lo = 0;
    hi = 1;
  }

  if (lo === hi) {
    const pad = Math.abs(lo) > 0 ? Math.abs(lo) * 0.5 : 1;
    lo -= pad;
    hi += pad;
  }

  const step = niceStep(hi - lo, ticks);
  const niceLo = Math.floor(lo / step) * step;
  const niceHi = Math.ceil(hi / step) * step;
  const marks = [];
  for (let v = niceLo; v <= niceHi + step / 2; v += step) marks.push(Math.abs(v) < step / 1e6 ? 0 : v);
  return { lo: niceLo, hi: niceHi, marks };
}

const MINUTE_STEPS = [1, 2, 5, 10, 15, 30, 60, 120, 180, 360, 720, 1440];

/** Marcas do eixo do tempo (minutos "redondos", no máximo ~6). */
function timeMarks(t0, t1, width) {
  const spanMin = Math.max(1, (t1 - t0) / 60000);
  const maxMarks = Math.max(2, Math.min(6, Math.floor(width / 90)));
  const stepMin = MINUTE_STEPS.find((m) => spanMin / m <= maxMarks) || 1440;
  const step = stepMin * 60000;
  const offset = new Date(t0).getTimezoneOffset() * 60000;
  const marks = [];
  for (let t = Math.ceil((t0 - offset) / step) * step + offset; t <= t1; t += step) marks.push(t);
  return marks;
}

function hhmm(t) {
  const d = new Date(t);
  return `${String(d.getHours()).padStart(2, '0')}:${String(d.getMinutes()).padStart(2, '0')}`;
}

/**
 * Aba Curva.
 * @param {Array} list retorno de learning/curve
 * @param {{width: number, minutes: number, tableOpen: boolean, onTableToggle: (open: boolean) => void}} ctx
 */
export function curveView(list, ctx) {
  const points = normalize(list);
  if (!points.length) {
    return h('div', { class: 'empty', text: 'Sem dados nesse período ainda. A curva junta, por minuto, a recompensa média das decisões e a taxa de exploração.' });
  }

  const width = Math.max(320, Math.floor(ctx.width || 640));
  let t0 = points[0].t;
  let t1 = points[points.length - 1].t;
  if (t1 - t0 < 60000) {
    t0 -= 30000;
    t1 += 30000;
  }

  const plotW = width - MARGIN.left - MARGIN.right;
  const plotH = HEIGHT - MARGIN.top - MARGIN.bottom;
  const x = (t) => MARGIN.left + ((t - t0) / (t1 - t0)) * plotW;
  const xMarks = timeMarks(t0, t1, plotW);

  const rewards = points.map((p) => p.reward).filter((v) => v !== null);
  const explorations = points.map((p) => p.exploration).filter((v) => v !== null);
  const specs = [
    {
      id: 'reward',
      title: 'Recompensa média por minuto',
      get: (p) => p.reward,
      format: (v) => signed(v),
      domain: niceDomain(Math.min(0, ...rewards, 0), Math.max(0, ...rewards, 0)),
      zero: true,
    },
    {
      id: 'explore',
      title: 'Exploração (fração das decisões que testaram outra ação)',
      get: (p) => p.exploration,
      format: (v) => rate(v, 1),
      domain: niceDomain(0, Math.max(0.05, ...explorations)),
      zero: false,
    },
  ];

  const root = h('div', { class: 'lr-curve' });
  const tooltip = h('div', { class: 'lr-tooltip', hidden: true, attrs: { role: 'status' } });
  const charts = specs.map((spec, index) => buildChart(spec, points, { width, plotW, plotH, x, xMarks, showTimeLabels: index === specs.length - 1 }));

  const nearest = (t) => {
    let lo = 0;
    let hi = points.length - 1;
    while (hi - lo > 1) {
      const mid = (lo + hi) >> 1;
      if (points[mid].t < t) lo = mid; else hi = mid;
    }

    return Math.abs(points[lo].t - t) <= Math.abs(points[hi].t - t) ? lo : hi;
  };

  const hide = () => {
    tooltip.hidden = true;
    for (const c of charts) c.hover(null);
  };

  const show = (event, chart) => {
    const rect = chart.svg.getBoundingClientRect();
    const px = ((event.clientX - rect.left) / rect.width) * width;
    const t = t0 + ((px - MARGIN.left) / plotW) * (t1 - t0);
    const index = nearest(t);
    const p = points[index];
    for (const c of charts) c.hover(p);

    tooltip.replaceChildren(
      h('div', { class: 'lr-tooltip-title', text: dateTime(p.t) }),
      h('div', { class: 'lr-tooltip-row' },
        h('span', null, h('span', { class: 'lr-swatch reward' }), 'Recompensa média'),
        h('span', { class: 'mono', text: p.reward === null ? '—' : signed(p.reward) })),
      h('div', { class: 'lr-tooltip-row' },
        h('span', null, h('span', { class: 'lr-swatch explore' }), 'Exploração'),
        h('span', { class: 'mono', text: p.exploration === null ? '—' : rate(p.exploration, 1) })),
      h('div', { class: 'lr-tooltip-row' },
        h('span', { class: 'muted', text: 'Decisões' }),
        h('span', { class: 'mono', text: p.decisions === null ? '—' : num(p.decisions, 0) })));
    tooltip.hidden = false;

    const host = root.getBoundingClientRect();
    const tipW = tooltip.offsetWidth;
    const tipH = tooltip.offsetHeight;
    let left = event.clientX - host.left + 14;
    if (left + tipW > host.width) left = event.clientX - host.left - tipW - 14;
    let top = event.clientY - host.top - tipH / 2;
    top = Math.max(0, Math.min(top, host.height - tipH));
    tooltip.style.left = `${Math.max(0, left)}px`;
    tooltip.style.top = `${top}px`;
  };

  for (const chart of charts) {
    chart.hit.addEventListener('pointermove', (event) => show(event, chart));
    chart.hit.addEventListener('pointerleave', hide);
    root.appendChild(h('div', { class: 'lr-chart-block' },
      h('div', { class: 'lr-chart-title' }, h('span', { class: `lr-swatch ${chart.id}` }), h('span', { text: chart.title })),
      chart.svg));
  }

  root.appendChild(tooltip);
  root.appendChild(numbersTable(points, ctx));
  return root;
}

function buildChart(spec, points, geo) {
  const { width, plotW, plotH, x, xMarks, showTimeLabels } = geo;
  const { lo, hi, marks } = spec.domain;
  const y = (v) => MARGIN.top + (1 - (v - lo) / (hi - lo || 1)) * plotH;
  const bottom = MARGIN.top + plotH;

  const grid = s('g', { class: 'grid-g' });
  for (const m of marks) {
    grid.appendChild(s('line', { class: m === 0 && spec.zero ? 'zero' : 'grid', x1: MARGIN.left, x2: MARGIN.left + plotW, y1: y(m), y2: y(m) }));
    grid.appendChild(s('text', { class: 'axis-text', x: MARGIN.left - 6, y: y(m) + 3, 'text-anchor': 'end' }, document.createTextNode(spec.format(m))));
  }

  const axis = s('g', { class: 'axis-g' });
  axis.appendChild(s('line', { class: 'axis', x1: MARGIN.left, x2: MARGIN.left + plotW, y1: bottom, y2: bottom }));
  for (const t of xMarks) {
    axis.appendChild(s('line', { class: 'axis', x1: x(t), x2: x(t), y1: bottom, y2: bottom + 3 }));
    if (showTimeLabels) {
      axis.appendChild(s('text', { class: 'axis-text', x: x(t), y: bottom + 14, 'text-anchor': 'middle' }, document.createTextNode(hhmm(t))));
    }
  }

  // Linha (com buracos onde falta valor).
  let d = '';
  let pen = false;
  const solo = [];
  for (let i = 0; i < points.length; i++) {
    const v = spec.get(points[i]);
    if (v === null) {
      pen = false;
      continue;
    }

    const px = x(points[i].t).toFixed(1);
    const py = y(v).toFixed(1);
    const prevNull = i === 0 || spec.get(points[i - 1]) === null;
    const nextNull = i === points.length - 1 || spec.get(points[i + 1]) === null;
    if (prevNull && nextNull) solo.push([px, py]);
    d += `${pen ? 'L' : 'M'}${px} ${py} `;
    pen = true;
  }

  const line = s('path', { class: 'line', d: d.trim() || null });
  const dots = s('g', null, solo.map(([px, py]) => s('circle', { class: 'dot', cx: px, cy: py, r: 3 })));
  const cross = s('line', { class: 'cross', x1: 0, x2: 0, y1: MARGIN.top, y2: bottom, visibility: 'hidden' });
  const marker = s('circle', { class: 'marker', r: 4, cx: 0, cy: 0, visibility: 'hidden' });
  const hit = s('rect', { class: 'hit', x: MARGIN.left, y: MARGIN.top, width: plotW, height: plotH });

  const svg = s('svg', {
    class: `lr-chart ${spec.id}`,
    width,
    height: HEIGHT,
    viewBox: `0 0 ${width} ${HEIGHT}`,
    role: 'img',
    'aria-label': `${spec.title}: ${points.length} pontos (a tabela "Ver os números" tem os valores)`,
  }, grid, axis, line, dots, cross, marker, hit);

  return {
    id: spec.id,
    title: spec.title,
    svg,
    hit,
    hover(p) {
      if (!p) {
        cross.setAttribute('visibility', 'hidden');
        marker.setAttribute('visibility', 'hidden');
        return;
      }

      const px = x(p.t);
      cross.setAttribute('x1', px);
      cross.setAttribute('x2', px);
      cross.setAttribute('visibility', 'visible');
      const v = spec.get(p);
      if (v === null) {
        marker.setAttribute('visibility', 'hidden');
      } else {
        marker.setAttribute('cx', px);
        marker.setAttribute('cy', y(v));
        marker.setAttribute('visibility', 'visible');
      }
    },
  };
}

function numbersTable(points, ctx) {
  const rows = points.slice(-MAX_TABLE_ROWS).reverse();
  const details = h('details', { class: 'lr-curve-table', open: !!ctx.tableOpen },
    h('summary', { class: 'small', text: `Ver os números (${points.length > MAX_TABLE_ROWS ? `os ${MAX_TABLE_ROWS} mais recentes de ${points.length}` : `${points.length} pontos`})` }),
    h('table', null,
      h('thead', null, h('tr', null,
        h('th', { text: 'Minuto' }), h('th', { text: 'Recompensa média' }), h('th', { text: 'Exploração' }), h('th', { text: 'Decisões' }))),
      h('tbody', null, rows.map((p) => h('tr', null,
        h('td', { class: 'mono', text: dateTime(p.t) }),
        h('td', { class: 'mono', text: p.reward === null ? '—' : signed(p.reward) }),
        h('td', { class: 'mono', text: p.exploration === null ? '—' : rate(p.exploration, 1) }),
        h('td', { class: 'mono', text: p.decisions === null ? '—' : num(p.decisions, 0) }))))));
  details.addEventListener('toggle', () => ctx.onTableToggle(details.open));
  return details;
}
