// Telas do ModBridge: uma por vez, na área à direita da barra lateral. O projeto aberto (explorador, editor, painéis) é a
// tela "editor" e continua montado por baixo das outras. Cada tela se registra com registerPage; abrir é go(id).

import { emit, on, state } from './state.js';
import { h, clear, errorMessage } from './util.js';

const pages = new Map();
let current = null; // {id, leave(), done, scroll}
let host = null;

/** Tela à vista ("editor" = o projeto). */
export function currentPage() {
  return current ? current.id : 'editor';
}

export function initPages(element) {
  host = element;
}

/**
 * Registra uma tela. open(page, options) monta e devolve uma promessa que termina quando a pessoa sai da tela;
 * page.show({title, intro, actions, body, className}) põe o conteúdo e espera a saída, como uma janela modal esperaria.
 */
export function registerPage(id, open) {
  pages.set(id, open);
}

/** Abre uma tela. Já nela, só aplica as opções novas (se houver). */
export async function go(id, options = null) {
  if (current && current.id === id && !options) return;
  const previous = current;
  if (previous) {
    previous.active = false;
    previous.leave();
  }

  if (id === 'editor' || !pages.has(id)) {
    current = null;
    host.hidden = true;
    clear(host);
    document.getElementById('workbench').classList.remove('covered');
    emit('page', 'editor');
    return;
  }

  let release;
  const left = new Promise((resolve) => { release = resolve; });
  const page = {
    id,
    active: true,
    leave: release,
    show(content) {
      if (page.active) mount(content);
      return left;
    },
  };
  current = page;
  document.getElementById('workbench').classList.add('covered');
  host.hidden = false;
  if (!previous || previous.id !== id) clear(host);
  emit('page', id);

  // A mesma tela de novo (com opções): espera a anterior terminar de se desfazer.
  if (previous && previous.id === id) await previous.done;
  if (!page.active) return;
  page.done = Promise.resolve()
    .then(() => pages.get(id)(page, options || {}))
    .catch((error) => {
      console.error(`tela ${id}`, error);
      if (page.active) mount({ title: 'Não foi possível abrir esta tela', body: h('p', { class: 'error-text', text: errorMessage(error) }) });
    });
}

/** O projeto aberto, por baixo das telas. */
export function showEditor() {
  return go('editor');
}

function mount({ title, intro, actions, body, className }) {
  clear(host);
  const content = h('div', { class: `page${className ? ` ${className}` : ''}` },
    title ? h('div', { class: 'page-head' }, h('h1', { text: title }), actions ? h('div', { class: 'page-actions' }, actions) : null) : null,
    intro ? h('p', { class: 'page-intro', text: intro }) : null,
    body);
  host.appendChild(content);
  host.scrollTop = 0;
}

// ---------------------------------------------------------------- barra lateral

const FOLD_ICON = '<svg viewBox="0 0 20 20" aria-hidden="true"><rect x="3" y="4" width="14" height="12" rx="2"/><path d="M8 4v12"/></svg>';
const SHAPES = {
  inicio: 'M3 9l7-6 7 6v8h-5v-5H8v5H3z',
  editor: 'M7 5l-4 5 4 5M13 5l4 5-4 5',
  exemplos: 'M3 3h6v6H3zM11 3h6v6h-6zM3 11h6v6H3zM11 11h6v6h-6z',
  prontos: 'M10 2l7 4v8l-7 4-7-4V6zM3 6l7 4 7-4M10 10v8',
  mods: 'M10 2l7 4v8l-7 4-7-4V6zM3 6l7 4 7-4M10 10v8',
  memoria: 'M4 5c0-3 12-3 12 0v10c0 3-12 3-12 0zM4 5c0 3 12 3 12 0M4 10c0 3 12 3 12 0',
  jogar: 'M5 3l11 7-11 7z',
  amigos: 'M7 9a3 3 0 1 0 0-6 3 3 0 0 0 0 6zM1 17c0-7 12-7 12 0M13 3a3 3 0 0 1 0 6M15 11c3 1 4 3 4 6',
  ia: 'M6 6h8v8H6zM8 6V2M12 6V2M8 18v-4M12 18v-4M6 8H2M6 12H2M18 8h-4M18 12h-4',
  audio: 'M8 4a2 2 0 0 1 4 0v6a2 2 0 0 1-4 0zM4 9c0 8 12 8 12 0M10 15v3',
  ajustes: 'M3 6h14M3 14h14M7 3v6M13 11v6',
};
const icon = (id) => `<svg viewBox="0 0 20 20" aria-hidden="true"><path d="${SHAPES[id]}"/></svg>`;

/** Telas da barra lateral por modo (null = divisória). A última fica no pé. */
const NAV = {
  studio: [['inicio', 'Início'], ['editor', 'Projeto'], ['exemplos', 'Exemplos'], ['prontos', 'Projetos prontos'], ['memoria', 'Memória'], null,
    ['jogar', 'Jogar'], ['amigos', 'Amigos'], ['ia', 'IA'], ['audio', 'Áudio'], ['ajustes', 'Ajustes']],
  jogar: [['jogar', 'Jogar'], ['mods', 'Mods'], ['amigos', 'Amigos'], ['ia', 'IA'], ['audio', 'Áudio'], ['ajustes', 'Ajustes']],
};
/** Tela aberta por dentro de outra: qual botão da barra fica marcado. */
const PARENT = { opcoes: { studio: 'editor', jogar: 'mods' }, personagem: { studio: 'editor', jogar: 'mods' }, prontos: { jogar: 'mods' }, memoria: { jogar: 'mods' }, diagnostico: { studio: 'ajustes', jogar: 'ajustes' }, desempenho: { studio: 'ajustes', jogar: 'ajustes' } };

/**
 * A barra lateral está só com os ícones? Escolha em Ajustes: "auto" encolhe com um projeto aberto, "open" e "narrow" fixam.
 * O botão do pé troca na hora e vale para a situação em que foi usado (com ou sem projeto), até a escolha mudar.
 */
export function sidebarNarrow(choice, override, hasProject) {
  if (choice === 'open') return false;
  if (choice === 'narrow') return true;
  const kept = (override || {})[hasProject ? 'project' : 'home'];
  return kept === undefined ? hasProject : kept;
}

/** O que o botão do pé guarda: {choice, override} novos. */
export function toggleSidebar(choice, override, hasProject) {
  const narrow = !sidebarNarrow(choice, override, hasProject);
  if (choice === 'open' || choice === 'narrow') return { choice: narrow ? 'narrow' : 'open', override: {} };
  return { choice: 'auto', override: { ...override, [hasProject ? 'project' : 'home']: narrow } };
}

export function initSidebar(nav, mode, store) {
  const shell = document.getElementById('shell');
  const buttons = new Map();
  const update = () => {
    const page = currentPage();
    const marked = buttons.has(page) ? page : (PARENT[page] || {})[mode];
    for (const [id, button] of buttons) {
      if (id === marked) button.setAttribute('aria-current', 'page');
      else button.removeAttribute('aria-current');
    }

    const narrow = sidebarNarrow(store.choice(), store.override(), mode === 'studio' && !!state.project);
    shell.classList.toggle('narrow', narrow);
    fold.title = narrow ? 'Abrir o menu' : 'Recolher o menu';
    fold.lastChild.textContent = narrow ? 'Abrir o menu' : 'Recolher';
    for (const button of buttons.values()) button.title = narrow ? button.textContent : '';
  };
  clear(nav);
  const items = NAV[mode];
  items.forEach((item, index) => {
    if (!item) {
      nav.appendChild(h('hr'));
      return;
    }

    const [id, label] = item;
    const button = h('button', { type: 'button', class: index === items.length - 1 ? 'end' : '', onclick: () => go(id) },
      h('span', { class: 'nav-icon', html: icon(id) }), h('span', { class: 'nav-label', text: label }));
    buttons.set(id, button);
    nav.appendChild(button);
  });
  const fold = h('button', { type: 'button', class: 'fold', onclick: () => {
    const next = toggleSidebar(store.choice(), store.override(), mode === 'studio' && !!state.project);
    store.save(next.choice, next.override);
    update();
  } }, h('span', { class: 'nav-icon', html: FOLD_ICON }), h('span', { class: 'nav-label', text: 'Recolher' }));
  nav.appendChild(fold);
  on('page', update);
  on('project', update);
  on('sidebar', update);
  update();
}
