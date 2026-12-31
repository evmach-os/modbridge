// Gráfico de linhas do último minuto: um eixo só, legenda com duas séries ou mais, e os valores do ponto em que está o mouse.

import { h, clear } from './util.js';

const SVG = 'http://www.w3.org/2000/svg';
const POINTS = 60;
const SIZE = { width: 600, height: 170, left: 44, right: 46, top: 10, bottom: 22 };

/** Um topo redondo para o eixo, com quatro partes iguais. */
export function niceTop(most) {
  const power = 10 ** Math.floor(Math.log10(most || 1));
  return [1, 2, 4, 5, 8, 10].map((n) => n * power).find((n) => n >= most * 0.9999) ?? 10 * power;
}

const draw = (tag, attrs, text) => {
  const el = document.createElementNS(SVG, tag);
  for (const [name, value] of Object.entries(attrs)) el.setAttribute(name, value);
  if (text !== undefined) el.textContent = text;
  return el;
};

/** O caminho de uma série. Um segundo sem medida interrompe a linha, em vez de virar zero. */
export function pathOf(values, x, y) {
  let pen = false;
  return values.map((v, i) => {
    if (v === null || v === undefined) {
      pen = false;
      return '';
    }

    const step = `${pen ? 'L' : 'M'}${x(i).toFixed(1)} ${y(v).toFixed(1)}`;
    pen = true;
    return step;
  }).join('');
}

/** series: [[campo, nome]]; marks: valores com linha de referência; least: o menor topo do eixo. */
export function lineChart({ title, unit, places = 1, series, marks = [], least = 1 }) {
  const svg = draw('svg', { viewBox: `0 0 ${SIZE.width} ${SIZE.height}`, role: 'img', 'aria-label': `${title}, último minuto` });
  const tip = h('div', { class: 'chart-tip', hidden: true });
  const legend = series.length > 1 ? h('span', { class: 'chart-legend' }, series.map(([, name], i) => h('span', null, h('i', { class: `chart-key s${i + 1}` }), name))) : null;
  const root = h('figure', { class: 'chart' }, h('figcaption', null, h('span', { text: title }), legend), h('div', { class: 'chart-plot' }, svg, tip));
  const text = (n, exact = places) => `${n.toLocaleString('pt-BR', { maximumFractionDigits: exact })}${unit}`;
  const x = (i) => SIZE.left + (i + POINTS - data.length) * (SIZE.width - SIZE.left - SIZE.right) / (POINTS - 1);
  let data = [];
  let at = null;

  const render = () => {
    const values = data.flatMap((d) => series.map(([key]) => d[key])).filter((v) => v !== null && v !== undefined);
    const top = niceTop(Math.max(least, ...values));
    const bottom = SIZE.height - SIZE.bottom;
    const y = (v) => bottom - v / top * (bottom - SIZE.top);
    clear(svg);
    for (const part of [0, 0.5, 1]) {
      svg.append(draw('line', { class: 'chart-grid', x1: SIZE.left, x2: SIZE.width - SIZE.right, y1: y(top * part), y2: y(top * part) }),
        draw('text', { class: 'chart-text', x: SIZE.left - 6, y: y(top * part) + 4, 'text-anchor': 'end' }, text(top * part, 2)));
    }

    for (const mark of marks) {
      // Perto demais uma da outra, só a última leva o nome.
      const crowded = marks.some((other) => other > mark && y(mark) - y(other) < 12);
      svg.append(draw('line', { class: 'chart-mark', x1: SIZE.left, x2: SIZE.width - SIZE.right, y1: y(mark), y2: y(mark) }));
      if (!crowded) svg.append(draw('text', { class: 'chart-text', x: SIZE.width - SIZE.right + 5, y: y(mark) + 4 }, text(mark, 0)));
    }

    svg.append(draw('text', { class: 'chart-text', x: SIZE.left, y: SIZE.height - 5 }, 'há 1 minuto'), draw('text', { class: 'chart-text', x: SIZE.width - SIZE.right, y: SIZE.height - 5, 'text-anchor': 'end' }, 'agora'));
    series.forEach(([key], i) => svg.append(draw('path', { class: `chart-line s${i + 1}`, d: pathOf(data.map((d) => d[key]), x, y) })));
    const point = at === null ? null : data[at];
    tip.hidden = !point;
    if (!point) return;
    svg.append(draw('line', { class: 'chart-cross', x1: x(at), x2: x(at), y1: SIZE.top, y2: bottom }));
    series.forEach(([key], i) => {
      if (point[key] !== null && point[key] !== undefined) svg.append(draw('circle', { class: `chart-dot s${i + 1}`, cx: x(at), cy: y(point[key]), r: 4 }));
    });
    clear(tip);
    tip.append(h('span', { class: 'muted', text: at === data.length - 1 ? 'agora' : `há ${data.length - 1 - at} s` }),
      ...series.map(([key, name], i) => h('span', null, h('i', { class: `chart-key s${i + 1}` }), `${name}: ${point[key] === null || point[key] === undefined ? 'não medido' : text(point[key])}`)));
    const share = x(at) / SIZE.width * 100;
    tip.style.left = share < 50 ? `${share + 2}%` : 'auto';
    tip.style.right = share < 50 ? 'auto' : `${102 - share}%`;
  };

  svg.addEventListener('pointermove', (event) => {
    const box = svg.getBoundingClientRect();
    const place = (event.clientX - box.left) / box.width * SIZE.width;
    const index = Math.round((place - x(0)) / (x(1) - x(0)));
    at = data.length ? Math.max(0, Math.min(data.length - 1, index)) : null;
    render();
  });
  svg.addEventListener('pointerleave', () => { at = null; render(); });
  return { root, set(next) { data = next; if (at !== null && at >= data.length) at = null; render(); } };
}
