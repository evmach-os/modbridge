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

/** Parte de uma tela, com título. */
export function section(title, ...children) {
  return h('section', { class: 'sec' }, title ? h('h2', { text: title }) : null, children);
}

/** O que é pouco usado, recolhido. */
export function more(title, ...children) {
  return h('details', { class: 'more' }, h('summary', { text: title }), children);
}

/** Aviso de cartão: isto usa a IA, e ela está desligada ou fechada. */
export function aiMissing(onOpen) {
  return h('p', { class: 'need-ai' }, 'Precisa da IA ligada. ', h('button', { type: 'button', class: 'link-btn inline', text: 'Ligar a IA', onclick: onOpen }));
}
