// Filtro por jogo das galerias de Exemplos e Nativos: um campo de escolha.
// Cada item diz os jogos em que funciona (`games`); lista vazia = qualquer jogo. `group` igual ao jogo = feito para ele.

import { h, storageGet, storageSet } from './util.js';
import { select } from './ui.js';

export const ALL = 'todos';
export const GENERIC = 'generico';
const STORAGE_KEY = 'mb.galleryGame';

const GAMES = { bg3: "Baldur's Gate 3", witcher3: 'The Witcher 3' };
/** Jogos sempre oferecidos; os outros aparecem quando algum item os cita. */
const ALWAYS = [];

/** Os jogos que chegam por conector ([{id, name, gallery}], do app/init). */
export function learnGames(connectors) {
  for (const { id, name, gallery } of connectors || []) {
    GAMES[id] = name;
    if (gallery && !ALWAYS.includes(id)) ALWAYS.push(id);
  }
}

/** Os jogos sempre oferecidos, em ordem de id. */
export function galleryGames() {
  return [...ALWAYS].sort();
}

const norm = (text) => String(text || '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase().trim();

export function gameName(id) {
  return GAMES[id] || id;
}

/** As opções do campo: Todos, Qualquer jogo e os jogos em ordem alfabética. */
export function gameOptions(items) {
  const ids = new Set([...ALWAYS, ...items.flatMap((x) => (x.games || []).map(norm))]);
  const games = [...ids].map((id) => ({ value: id, label: gameName(id) })).sort((a, b) => a.label.localeCompare(b.label, 'pt-BR'));
  return [{ value: ALL, label: 'Todos' }, { value: GENERIC, label: 'Qualquer jogo' }, ...games];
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

/** O campo de escolha. onChange(valor) a cada escolha (a primeira não chama). generic: oferece "Qualquer jogo". Devolve {el, value()}. */
export function gameFilter({ items, connected = null, generic = true, onChange }) {
  const options = gameOptions(items).filter((o) => generic || o.value !== GENERIC);
  const field = select({
    options: options.map((o) => [o.value, o.label]), value: initialChoice(options, connected, storageGet(STORAGE_KEY, ALL)), label: 'Jogo',
    onChange: (value) => { storageSet(STORAGE_KEY, value); onChange(value); },
  });
  return { el: h('label', { class: 'game-filter' }, h('span', { text: 'Jogo' }), field), value: () => field.value };
}
