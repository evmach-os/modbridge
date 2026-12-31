// Telas do ModBridge: uma por vez, na área à direita da barra lateral. O projeto aberto (explorador, editor, painéis) é a
// tela "editor" e continua montado por baixo das outras. Cada tela se registra com registerPage; abrir é go(id).

import { emit, on, state } from './state.js';
import { h, clear, errorMessage } from './util.js';
import { shape } from './ui.js';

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
  if (id === 'criar' && state.settings.modCreationEnabled === false) id = 'programar';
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

/**
 * Telas que são partes de uma só: um título e as abas dela. `when` esconde uma aba que não serve agora.
 */
const GROUPS = [
  { title: 'Ajustes', intro: 'Do programa. As opções de cada jogo ficam em Jogar.',
    tabs: [['ajustes', 'Geral'], ['atualizacoes', 'Atualizações'], ['desempenho', 'Desempenho'], ['diagnostico', 'Diagnóstico'], ['ajustes-editor', 'Editor', () => state.mode === 'studio']] },
  { title: 'Mods', tabs: [['mods', 'Meus mods'], ['prontos', 'Mods prontos']], when: () => state.mode === 'jogar' },
  { title: 'Criar com IA', intro: 'Descreva o que quer. Nada roda antes de você ver.',
    tabs: [['criar', 'Conversa', () => state.settings.modCreationEnabled !== false], ['programar', 'Programar neste projeto'], ['abrir-ia', 'Abrir com outra ferramenta', () => !!state.project, () => emit('openWithAi')]] },
  { title: () => (state.project ? state.project.name : 'Mod'),
    tabs: [['opcoes', 'Opções'], ['personagem', 'Personagem', () => !!(state.project && state.project.hasCharacter)], ['memoria', 'Memória e aprendizado']] },
];
const groupOf = (id) => GROUPS.find((g) => g.tabs.some(([tab]) => tab === id) && (!g.when || g.when()));

function mount({ title, intro, actions, body, className }) {
  clear(host);
  const group = current && groupOf(current.id);
  const name = group ? (typeof group.title === 'function' ? group.title() : group.title) : title;
  const about = intro || (group && group.intro);
  const strip = group ? h('nav', { class: 'page-tabs', attrs: { 'aria-label': 'Partes desta tela' } }, group.tabs.filter(([, , when]) => !when || when())
    .map(([id, label, , act]) => h('button', { type: 'button', text: label, attrs: { 'aria-current': id === current.id ? 'page' : null }, onclick: () => (act ? act() : go(id)) }))) : null;
  host.appendChild(h('div', { class: `page${className ? ` ${className}` : ''}` },
    name ? h('header', { class: `page-top${strip ? ' tabbed' : ''}` },
      h('div', { class: 'page-head' }, h('div', { class: 'page-name' }, h('h1', { text: name }), about ? h('p', { class: 'page-intro', text: about }) : null), actions ? h('div', { class: 'page-actions' }, actions) : null),
      strip) : null,
    h('div', { class: 'page-body' }, body)));
  host.scrollTop = 0;
}

// ---------------------------------------------------------------- barra lateral

/** Barra lateral por modo: [tela, nome, desenho]. A última fica no pé. */
const NAV = {
  studio: [['inicio', 'Início', 'home'], ['editor', 'Projeto', 'code'], ['criar', 'Criar com IA', 'star'], ['exemplos', 'Exemplos', 'book'], ['prontos', 'Prontos', 'box'], ['blender', 'Blender', 'cube'],
    ['jogar', 'Jogar', 'pad'], ['mods', 'Mods', 'box'], ['amigos', 'Amigos', 'friends'], ['ia', 'IA', 'ai'], ['audio', 'Áudio', 'mic'], ['ajustes', 'Ajustes', 'gear']],
  jogar: [['inicio', 'Início', 'home'], ['jogar', 'Jogar', 'pad'], ['mods', 'Mods', 'box'], ['amigos', 'Amigos', 'friends'], ['ia', 'IA', 'ai'], ['audio', 'Áudio', 'mic'], ['ajustes', 'Ajustes', 'gear']],
};
/** Tela aberta por dentro de outra: qual botão da barra fica marcado. */
const PARENT = { programar: 'criar', opcoes: 'mods', personagem: 'mods', memoria: 'mods', prontos: 'mods', atualizacoes: 'ajustes', diagnostico: 'ajustes', desempenho: 'ajustes', 'ajustes-editor': 'ajustes' };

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
    const marked = buttons.has(page) ? page : PARENT[page];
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
    const [id, label, icon] = item;
    const button = h('button', { type: 'button', class: index === items.length - 1 ? 'end' : '', onclick: () => go(id) },
      h('span', { class: 'nav-icon', html: shape(icon) }), h('span', { class: 'nav-label', text: label }));
    buttons.set(id, button);
    nav.appendChild(button);
  });
  const fold = h('button', { type: 'button', class: 'fold', onclick: () => {
    const next = toggleSidebar(store.choice(), store.override(), mode === 'studio' && !!state.project);
    store.save(next.choice, next.override);
    update();
  } }, h('span', { class: 'nav-icon', html: shape('side') }), h('span', { class: 'nav-label', text: 'Recolher' }));
  nav.appendChild(fold);
  on('page', update);
  on('project', update);
  on('sidebar', update);
  update();
}
