// Peças de tela usadas em todas as telas: linha de ajuste, chave de liga e desliga, abas de escolha e linha de conferência.

import { h } from './util.js';
import { icons } from './icons.js';

/** Chave de liga e desliga (uma caixa de seleção com cara de chave: teclado e leitor de tela funcionam como sempre). */
export function toggle({ checked = false, disabled = false, label, onChange }) {
  const input = h('input', { type: 'checkbox', class: 'switch', checked, disabled, attrs: { role: 'switch', 'aria-label': label } });
  if (onChange) input.addEventListener('change', () => onChange(input.checked, input));
  return input;
}

/** Linha de ajuste: o nome e a explicação à esquerda, o controle à direita. */
export function setRow(title, hint, control, extra) {
  const isSwitch = control && control.classList && control.classList.contains('switch');
  return h(isSwitch ? 'label' : 'div', { class: `set${extra ? ` ${extra}` : ''}` },
    h('span', { class: 'set-text' }, h('span', { class: 'set-title' }, title), hint ? h('span', { class: 'set-hint' }, hint) : null),
    h('span', { class: 'set-control' }, control));
}

/** Linha com chave. */
export function toggleRow(title, hint, checked, onChange, options = {}) {
  return setRow(title, hint, toggle({ checked, disabled: options.disabled, label: title, onChange }), options.className);
}

/** Abas de escolha. options: [[valor, texto]]. O elemento ganha set(valor). */
export function tabs({ options, value, label, onChange, small = false }) {
  const el = h('div', { class: 'seg-group', attrs: { role: 'group', 'aria-label': label } });
  const buttons = options.map(([id, text]) => h('button', {
    type: 'button', class: `btn seg${small ? ' small' : ''}`, text, onclick: () => {
      if (id === value) return;
      el.set(id);
      if (onChange) onChange(id);
    },
  }));
  el.set = (next) => {
    value = next;
    buttons.forEach((button, i) => {
      button.classList.toggle('active', options[i][0] === value);
      button.setAttribute('aria-pressed', String(options[i][0] === value));
    });
  };
  el.value = () => value;
  el.append(...buttons);
  el.set(value);
  return el;
}

/** Lista de escolha. options: [[valor, texto]]. */
export function select({ options, value, label, onChange, className = '' }) {
  const el = h('select', { class: `input ${className}`.trim(), attrs: { 'aria-label': label } },
    options.map(([id, text]) => h('option', { value: id, text })));
  el.value = value;
  if (onChange) el.addEventListener('change', () => onChange(el.value));
  return el;
}

const KEY_NAMES = { 1: 'Botão esquerdo', 2: 'Botão direito', 4: 'Botão do meio', 5: 'Botão lateral 1', 6: 'Botão lateral 2', 8: 'Backspace', 9: 'Tab', 13: 'Enter', 16: 'Shift', 17: 'Ctrl', 18: 'Alt', 20: 'Caps Lock', 32: 'Espaço',
  33: 'Page Up', 34: 'Page Down', 35: 'End', 36: 'Home', 37: 'Seta esquerda', 38: 'Seta para cima', 39: 'Seta direita', 40: 'Seta para baixo', 45: 'Insert', 46: 'Delete' };

/** O nome de uma tecla pelo número do Windows. */
export function keyName(code) {
  const n = Number(code);
  if ((n >= 48 && n <= 57) || (n >= 65 && n <= 90)) return String.fromCharCode(n);
  if (n >= 96 && n <= 105) return `Num ${n - 96}`;
  if (n >= 112 && n <= 135) return `F${n - 111}`;
  return KEY_NAMES[n] || `Tecla ${n}`;
}

/** Botão que troca uma tecla: um clique espera a próxima tecla ou botão do mouse; Esc desiste. */
export function keyPicker({ value, label, onChange }) {
  const el = h('button', { type: 'button', class: 'btn', attrs: { 'aria-label': `${label}: ${keyName(value)}. Trocar` }, text: keyName(value) });
  el.addEventListener('click', () => {
    if (el.dataset.waiting) return;
    el.dataset.waiting = '1';
    el.textContent = 'Aperte uma tecla…';
    const finish = (code) => {
      window.removeEventListener('keydown', onKey, true);
      window.removeEventListener('mousedown', onMouse, true);
      setTimeout(() => { delete el.dataset.waiting; });
      el.textContent = keyName(code || value);
      if (code && String(code) !== String(value)) onChange(String(code));
    };
    const onKey = (event) => {
      event.preventDefault();
      event.stopPropagation();
      finish(event.key === 'Escape' ? 0 : event.keyCode);
    };
    const onMouse = (event) => {
      event.preventDefault();
      event.stopPropagation();
      finish([1, 4, 2, 5, 6][event.button]);
    };
    window.addEventListener('keydown', onKey, true);
    window.addEventListener('mousedown', onMouse, true);
  });
  return el;
}

/** Linha de conferência: certo ou falta, e o detalhe à direita. */
export function checkLine(ok, title, detail) {
  return h('div', { class: `chk ${ok ? 'ok' : 'missing'}` },
    h('span', { class: 'chk-mark', html: ok ? icons.check : icons.warning, attrs: { role: 'img', 'aria-label': ok ? 'Certo' : 'Falta' } }),
    h('span', { class: 'chk-title', text: title }), h('span', { class: 'chk-detail' }, detail));
}

const SHAPES = {
  home: 'M4 11l8-7 8 7v9h-5v-6H9v6H4z',
  pad: 'M7 8h10a4 4 0 0 1 4 4l.6 4a2.4 2.4 0 0 1-4.4 1.4L15.5 15h-7l-1.7 2.4A2.4 2.4 0 0 1 2.4 16L3 12a4 4 0 0 1 4-4zM8 10v4M6 12h4M16 11h.01M18 13h.01',
  box: 'M12 3l8 4.5v9L12 21l-8-4.5v-9zM4 7.5l8 4.5 8-4.5M12 12v9',
  friends: 'M9 11a3.5 3.5 0 1 0 0-7 3.5 3.5 0 0 0 0 7zM2.5 20c.5-4 3-6 6.500-6s6 2 6.500 6M16 4.500a3.500 3.500 0 0 1 0 6.500M18 14.500c2 .8 3.200 2.600 3.500 5.500',
  ai: 'M12 3v4M12 17v4M3 12h4M17 12h4M8 8h8v8H8zM5.5 5.5l2 2M16.5 16.5l2 2M18.5 5.5l-2 2M7.5 16.5l-2 2',
  mic: 'M12 3a3 3 0 0 1 3 3v6a3 3 0 0 1-6 0V6a3 3 0 0 1 3-3zM5.5 11.5a6.5 6.5 0 0 0 13 0M12 18v3',
  gear: 'M12 3l7.8 4.5v9L12 21l-7.800-4.500v-9zM12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6z',
  side: 'M4 5h16v14H4zM10 5v14M15 10l-2 2 2 2',
  code: 'M8 7l-5 5 5 5M16 7l5 5-5 5M14 4l-4 16',
  book: 'M4 5h7v15H4zM13 5h7v15h-7z',
  star: 'M12 4l2 6 6 2-6 2-2 6-2-6-6-2 6-2z',
  cube: 'M12 3l8 4.5v9L12 21l-8-4.5v-9zM12 3v9M4 16.5l8-4.5 8 4.5',
  screen: 'M3 5h18v11H3zM8 20h8M12 16v4',
  hand: 'M7 12V6a1.5 1.5 0 0 1 3 0v5V4.5a1.5 1.5 0 0 1 3 0V11V6a1.5 1.5 0 0 1 3 0v6V9a1.5 1.5 0 0 1 3 0v6a6 6 0 0 1-6 6h-2c-3 0-4-2-6.5-6.5a1.6 1.6 0 0 1 2.5-2z',
  walk: 'M13 4h.01M12 8l-3 4 3 3-1 6M9 12l-3 1M12 8l3 3 3 1M12 15l-3 6',
  key: 'M4 7h16v10H4zM7 10h.01M11 10h.01M15 10h.01M8 14h8',
  tool: 'M14 6a4 4 0 0 0-5 5l-6 6 3 3 6-6a4 4 0 0 0 5-5l-2.5 2.5L12 9z',
  chart: 'M4 20V4M4 20h16M8 16v-4M12 16V8M16 16v-6',
  bell: 'M6 10a6 6 0 0 1 12 0v4l2 3H4l2-3zM10 20h4',
  save: 'M5 4h11l3 3v13H5zM8 4v5h7V4M8 20v-6h8v6',
  down: 'M12 4v11M7 11l5 5 5-5M4 20h16',
  eye: 'M2 12s4-7 10-7 10 7 10 7-4 7-10 7S2 12 2 12zM12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6z',
  play: 'M7 5l12 7-12 7z',
  plus: 'M12 5v14M5 12h14',
  down1: 'M6 9l6 6 6-6',
  filter: 'M4 7h16M4 12h16M4 17h16M9 5v4M15 10v4M8 15v4',
  fav: 'M12 3.5l2.6 5.4 5.9.8-4.3 4.1 1 5.9L12 16.9l-5.200 2.800 1-5.900L3.500 9.700l5.900-.800z',
};
/** Um desenho do programa, em linha (strings fixas daqui). */
export const shape = (name) => `<svg class="shape" viewBox="0 0 24 24" aria-hidden="true"><path d="${SHAPES[name]}"/></svg>`;

/** O desenho de cada parte, pelo título dela. Sem um, a parte fica só com o título. */
const SECTION_SHAPES = {
  Aparência: 'eye', 'Segundo plano': 'bell', Editor: 'code', Programa: 'screen', Avançado: 'gear', Atualização: 'down', Recentes: 'save', Preparação: 'eye', 'Precisa de você': 'bell',
  Amigos: 'friends', 'Mod ligado': 'star', Imagem: 'screen', Fluidez: 'chart', 'Movimento e corpo': 'walk', 'Mãos e armas': 'hand', 'Painéis em VR': 'eye', 'Ao abrir': 'save', 'Do jogo': 'play',
  'Atalhos no headset': 'book', 'Verificação do ambiente': 'eye', 'Versão do mod': 'box', 'Pasta e manutenção': 'tool', 'Controle virtual': 'pad', 'Jogar com amigos': 'friends', 'Mod ao jogar': 'box', 'Mod de cada jogo': 'pad', 'Antes de jogar': 'eye', Resumo: 'book', 'O que sabe': 'ai', Pessoas: 'friends', Lembranças: 'save', 'Modelo padrão': 'ai', 'Modelo para criar': 'star', 'Modelos online': 'ai',
  'Última abertura': 'book', Desempenho: 'chart', Janela: 'screen', 'Onde instalar': 'screen', Aprendizado: 'chart', 'Na história': 'play', Comandos: 'key', Resultado: 'chart', Histórico: 'save',
  'Regras da sala': 'gear', 'Regras e rede': 'gear', 'Convites por link': 'down', 'Diagnóstico da ligação': 'eye', 'Cópias dos seus saves': 'save', 'Modelos deste computador': 'box',
  'Reconhecimento de fala': 'mic', Relatório: 'down',
};
/** As partes que a pessoa fechou ou abriu: uma tela que se refaz as deixa como estavam. */
const changed = new Map();

function fold(className, title, open, children, key = title) {
  const icon = SECTION_SHAPES[title.replace(/ \(.*\)$/, '')];
  const el = h('details', { class: `${className} fold`, open: changed.has(key) ? changed.get(key) : open },
    h('summary', null, icon ? h('span', { class: 'fold-icon', html: shape(icon) }) : null, h('h2', { text: title })), h('div', { class: 'fold-body' }, children));
  // Só o clique da pessoa conta: a tela também abre e fecha por conta própria (procurar opção).
  el.querySelector('summary').addEventListener('click', () => changed.set(key, !el.open));
  return el;
}

/** Parte de uma tela, com título. Abre e fecha. */
export function section(title, ...children) {
  return title ? fold('sec', title, true, children) : h('section', { class: 'sec' }, children);
}

/** O que é pouco usado, recolhido. */
export function more(title, ...children) {
  return fold('more', title, false, children);
}

/** Aviso de cartão: isto usa a IA, e ela está desligada ou fechada. */
export function aiMissing(onOpen) {
  return h('p', { class: 'need-ai' }, 'Precisa da IA ligada. ', h('button', { type: 'button', class: 'link-btn inline', text: 'Ligar a IA', onclick: onOpen }));
}
