// Filtro por jogo das galerias de Exemplos e Nativos: um campo em que se escolhe ou digita o jogo.
// Cada item diz os jogos em que funciona (`games`); lista vazia = qualquer jogo. `group` igual ao jogo = feito para ele.

import { h, clear, storageGet, storageSet } from './util.js';

export const ALL = 'todos';
export const GENERIC = 'generico';
const STORAGE_KEY = 'mb.galleryGame';

const GAMES = { minecraft: 'Minecraft', skyrim: 'Skyrim', cyberpunk: 'Cyberpunk 2077', vrchat: 'VRChat', bg3: "Baldur's Gate 3", witcher3: 'The Witcher 3' };
/** Jogos sempre oferecidos; os outros aparecem quando algum item os cita. */
const ALWAYS = ['minecraft', 'skyrim', 'cyberpunk', 'vrchat'];

const norm = (text) => String(text || '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase().trim();

export function gameName(id) {
  return GAMES[id] || id;
}

/** As opções do campo: Todos, Genérico e os jogos em ordem alfabética. */
export function gameOptions(items) {
  const ids = new Set([...ALWAYS, ...items.flatMap((x) => (x.games || []).map(norm))]);
  const games = [...ids].map((id) => ({ value: id, label: gameName(id) })).sort((a, b) => a.label.localeCompare(b.label, 'pt-BR'));
  return [{ value: ALL, label: 'Todos' }, { value: GENERIC, label: 'Genérico' }, ...games];
}

/** As opções que combinam com o que foi digitado (sem acento nem maiúsculas); as que começam igual vêm antes. */
export function searchOptions(options, text) {
  const wanted = norm(text);
  if (!wanted) return options;
  const starts = (o) => norm(o.label).split(/\s+/).some((word) => word.startsWith(wanted)) || norm(o.label).startsWith(wanted);
  const found = options.filter((o) => norm(o.label).includes(wanted));
  return [...found.filter(starts), ...found.filter((o) => !starts(o))];
}

/** O item é feito para um jogo só (o grupo dele é o jogo)? */
function isOwn(item) {
  return (item.games || []).length > 0 && item.games.some((g) => norm(g) === norm(item.group));
}

/** O item aparece com esta escolha? */
export function matches(item, choice) {
  if (choice === ALL) return true;
  if (choice === GENERIC) return !isOwn(item) && !item.native;
  return !(item.games || []).length || item.games.some((g) => norm(g) === choice);
}

/** Os itens da escolha; com um jogo, os feitos para ele vêm antes. */
export function filterItems(items, choice) {
  const found = items.filter((x) => matches(x, choice));
  if (choice === ALL || choice === GENERIC) return found;
  return [...found.filter(isOwn), ...found.filter((x) => !isOwn(x))];
}

/** A escolha ao abrir: o jogo conectado; senão, a última escolha; senão, Todos. */
export function initialChoice(options, connected, saved) {
  return [norm(connected), saved].find((v) => options.some((o) => o.value === v)) || ALL;
}

/** O campo. onChange(valor) a cada escolha (a primeira não chama). Devolve {el, value()}. */
export function gameFilter({ items, connected = null, onChange }) {
  const options = gameOptions(items);
  let value = initialChoice(options, connected, storageGet(STORAGE_KEY, ALL));
  let shown = [];
  let active = -1;
  const label = () => options.find((o) => o.value === value).label;

  const list = h('div', { id: 'game-filter-list', class: 'game-filter-list', attrs: { role: 'listbox', 'aria-label': 'Jogos' } });
  list.hidden = true;
  const input = h('input', {
    type: 'text',
    class: 'input',
    value: label(),
    spellcheck: false,
    attrs: { role: 'combobox', 'aria-label': 'Jogo', 'aria-expanded': 'false', 'aria-controls': 'game-filter-list', 'aria-autocomplete': 'list', autocomplete: 'off' },
  });

  const close = () => {
    list.hidden = true;
    input.setAttribute('aria-expanded', 'false');
    input.removeAttribute('aria-activedescendant');
    input.value = label();
  };
  const choose = (option) => {
    const changed = option.value !== value;
    value = option.value;
    close();
    if (!changed) return;
    storageSet(STORAGE_KEY, value);
    onChange(value);
  };
  const paint = () => {
    clear(list);
    shown.forEach((o, i) => list.appendChild(h('div', {
      id: `game-filter-${i}`,
      class: `game-filter-option${i === active ? ' active' : ''}`,
      text: o.label,
      attrs: { role: 'option', 'aria-selected': String(o.value === value) },
      // mousedown: escolhe antes de o campo perder o foco.
      onmousedown: (event) => { event.preventDefault(); choose(o); },
    })));
    if (!shown.length) list.appendChild(h('div', { class: 'game-filter-option muted', text: 'Nenhum jogo com esse nome' }));
    if (active >= 0) {
      input.setAttribute('aria-activedescendant', `game-filter-${active}`);
      list.children[active].scrollIntoView({ block: 'nearest' });
    } else {
      input.removeAttribute('aria-activedescendant');
    }
  };
  const open = (text) => {
    shown = searchOptions(options, text);
    active = text ? (shown.length ? 0 : -1) : shown.findIndex((o) => o.value === value);
    list.hidden = false;
    input.setAttribute('aria-expanded', 'true');
    paint();
  };

  input.addEventListener('focus', () => input.select());
  input.addEventListener('click', () => { if (list.hidden) open(''); });
  input.addEventListener('input', () => open(input.value));
  input.addEventListener('blur', close);
  input.addEventListener('keydown', (event) => {
    if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault();
      if (list.hidden) { open(''); return; }
      if (!shown.length) return;
      active = (active + (event.key === 'ArrowDown' ? 1 : -1) + shown.length) % shown.length;
      paint();
    } else if (event.key === 'Enter' && !list.hidden) {
      event.preventDefault();
      event.stopPropagation();
      if (shown[active]) choose(shown[active]);
    } else if (event.key === 'Escape' && !list.hidden) {
      // Só fecha a lista: sem isto, o Esc fecharia a janela toda.
      event.preventDefault();
      event.stopPropagation();
      close();
    }
  });

  const el = h('div', { class: 'game-filter' }, h('span', { class: 'field-label', text: 'Jogo' }), h('div', { class: 'game-filter-box' }, input, list));
  return { el, value: () => value };
}
