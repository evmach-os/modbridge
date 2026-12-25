// Explorador do projeto: pastas-padrão (STUDIO-CONTRACTS §1) com ícone por tipo, subpastas de evento
// (Eventos/<tipo>, curinga "todos" ↔ "*"), arquivos, menu de contexto (abrir, renomear, excluir, novo aqui).

import { state, on } from './state.js';
import { icons, iconForGroup, iconForFile } from './icons.js';
import { h, clear, storageGet, storageSet, samePath, plural, nativeTitle } from './util.js';
import * as editor from './editor.js';
import * as dialogs from './dialogs.js';
import * as project from './project.js';
import * as rpc from './rpc.js';
import * as natives from './natives.js';
import * as commands from './commands.js';

let root = null;
let treeEl = null;
let titleEl = null;
let optionsBtn = null;
let selectedPath = null;

/** Tipo de pasta-padrão → tipo de modelo do "Novo arquivo". */
const KIND_FOR_GROUP = {
  main: 'main',
  events: 'event',
  'sync-actions': 'sync-action',
  'async-actions': 'async-action',
  brains: 'brain',
  reflexes: 'reflex',
  connections: 'connection',
  shared: 'shared',
};

/** Id do nó fixo "Dados do personagem" (o recolhido fica em mb.collapsed:<projeto>, como os grupos). */
const DATA_NODE_ID = 'data';

/** Rótulos padrão (se o .NET não mandar displayName). */
const GROUP_LABELS = {
  main: 'Principal',
  events: 'Eventos',
  'sync-actions': 'Ações síncronas',
  'async-actions': 'Ações assíncronas',
  brains: 'Cérebros',
  reflexes: 'Reflexos',
  connections: 'Conexões',
  shared: 'Compartilhado',
};

export function initExplorer(container) {
  root = container;
  clear(root);
  titleEl = h('span', { class: 'side-title-text', text: 'Explorador' });
  optionsBtn = h('button', { type: 'button', class: 'icon-btn', title: 'Opções do projeto (sem código)', html: icons.options, hidden: true, onclick: () => natives.openOptions() });
  root.appendChild(h('div', { class: 'side-header' },
    titleEl,
    h('div', { class: 'side-actions' },
      optionsBtn,
      h('button', { type: 'button', class: 'icon-btn', title: 'Novo arquivo (Ctrl+N)', html: icons.newFile, onclick: () => project.newFile() }),
      h('button', { type: 'button', class: 'icon-btn', title: 'Atualizar', html: icons.refresh, onclick: () => project.refreshProject() }),
      h('button', { type: 'button', class: 'icon-btn', title: 'Recolher tudo', html: icons.collapse, onclick: collapseAll }))));
  treeEl = h('div', { class: 'tree', attrs: { role: 'tree' }, tabIndex: 0 });
  treeEl.addEventListener('keydown', onTreeKey);
  root.appendChild(treeEl);

  on('project', render);
  on('tabs', render);
  on('session', render); // o título de um nativo pode mudar com o jogo conectado
  // "Usar um nativo" do projeto vazio: os que exigem IA mudam com o status da IA.
  on('ai', () => {
    if (state.project && state.project.isEmpty) render();
  });
  on('activeTab', (tab) => {
    if (tab) selectedPath = tab.path;
    render();
  });
  render();
}

function collapsedKey() {
  return `mb.collapsed:${state.project ? state.project.directory.toLowerCase() : ''}`;
}

function getCollapsed() {
  return new Set(storageGet(collapsedKey(), []));
}

function setCollapsed(id, collapsed) {
  const set = getCollapsed();
  if (collapsed) set.add(id); else set.delete(id);
  storageSet(collapsedKey(), [...set]);
}

function collapseAll() {
  const p = state.project;
  if (!p) return;
  const ids = ['other', DATA_NODE_ID];
  for (const folder of p.folders || []) ids.push(`g:${folder.kind}`);
  for (const ev of p.eventFolders || []) ids.push(`e:${ev.folder.toLowerCase()}`);
  storageSet(collapsedKey(), ids);
  render();
}

let renderScheduled = false;
function render() {
  if (renderScheduled) return;
  renderScheduled = true;
  requestAnimationFrame(() => {
    renderScheduled = false;
    renderNow();
  });
}

function renderNow() {
  if (!treeEl) return;
  clear(treeEl);
  const p = state.project;
  if (optionsBtn) optionsBtn.hidden = !(p && p.optionCount);
  if (!p) {
    titleEl.textContent = 'Explorador';
    treeEl.appendChild(h('div', { class: 'tree-empty' },
      h('p', { text: 'Nenhum projeto aberto.' }),
      h('button', { type: 'button', class: 'btn primary block', text: 'Novo projeto…', onclick: () => project.newProject() }),
      h('button', { type: 'button', class: 'btn block', text: 'Abrir projeto…', onclick: () => project.openProjectDialog() }),
      h('button', { type: 'button', class: 'btn block', text: 'Exemplos…', onclick: () => project.openExamples() }),
      h('button', { type: 'button', class: 'btn block', text: 'Nativos…', onclick: () => natives.openNatives() })));
    return;
  }

  titleEl.textContent = p.name || 'Projeto';
  titleEl.title = p.directory;
  if (p.native) {
    treeEl.appendChild(nativeBanner(p));
  } else if (p.isEmpty) {
    treeEl.appendChild(emptyProjectNotice());
  }

  const collapsed = getCollapsed();
  const files = p.files || [];
  renderCharacterData(p, files, collapsed);

  for (const folder of p.folders || []) {
    const groupFiles = files.filter((f) => f.group === folder.kind);
    const id = `g:${folder.kind}`;
    const isCollapsed = collapsed.has(id);
    const label = folder.displayName || GROUP_LABELS[folder.kind] || folder.relativePath;
    treeEl.appendChild(groupRow({
      id,
      depth: 0,
      icon: iconForGroup(folder.kind),
      label,
      hint: folder.relativePath,
      title: folder.description || folder.relativePath,
      collapsed: isCollapsed,
      kindClass: `group-${folder.kind}`,
      count: groupFiles.length,
      onContext: (event) => folderMenu(event, folder, null),
      onNew: () => project.newFile({ kind: KIND_FOR_GROUP[folder.kind] }),
    }));
    if (isCollapsed) continue;

    if (folder.kind === 'events') {
      renderEventFolders(p, folder, groupFiles, collapsed);
    } else {
      for (const f of groupFiles) treeEl.appendChild(fileRow(f, 1));
    }

    if (!groupFiles.length && folder.kind !== 'events') {
      treeEl.appendChild(h('div', { class: 'tree-hint', style: { paddingLeft: '34px' }, text: 'vazio' }));
    }
  }

  const others = files.filter((f) => f.group === 'root' || f.group === 'other');
  if (others.length) {
    const id = 'other';
    const isCollapsed = collapsed.has(id);
    treeEl.appendChild(groupRow({
      id,
      depth: 0,
      icon: icons.other,
      label: 'Outros arquivos',
      hint: '',
      title: 'Manifesto, LEIAME e arquivos fora das pastas-padrão',
      collapsed: isCollapsed,
      kindClass: 'group-other',
      count: others.length,
    }));
    if (!isCollapsed) {
      for (const f of others) treeEl.appendChild(fileRow(f, 1, f.group === 'other' ? f.relativePath : null));
    }
  }
}

/** Faixa do projeto que usa um nativo: nome, versão, "só leitura", Tornar seu / Opções / Trocar. */
function nativeBanner(p) {
  const native = p.native;
  return h('div', { class: `native-banner${native.error ? ' error' : ''}`, attrs: { role: 'note' } },
    h('div', { class: 'native-banner-title' },
      h('span', { class: 'row-icon', html: icons.native }),
      h('span', { class: 'native-banner-name', text: nativeTitle(native, state.session && state.session.game) }),
      h('span', { class: 'badge native', text: 'nativo' }),
      native.version ? h('span', { class: 'muted small', text: `v${native.version}` }) : null),
    h('div', {
      class: 'native-banner-text',
      text: native.error || 'O código é do nativo: só leitura e atualiza junto com o ModBridge. A memória fica na pasta de dados do ModBridge.',
    }),
    h('div', { class: 'native-banner-actions' },
      native.error ? null : h('button', { type: 'button', class: 'btn small', text: 'Tornar seu…', title: 'Copia o código e a memória para o projeto (deixa de atualizar sozinho)', onclick: () => natives.askToOwn() }),
      p.optionCount ? h('button', { type: 'button', class: 'btn small', text: 'Opções…', onclick: () => natives.openOptions() }) : null,
      h('button', { type: 'button', class: 'link-btn small', text: 'Trocar…', title: 'Usar outro nativo', onclick: () => natives.openNatives() }),
      h('button', { type: 'button', class: 'link-btn small', text: 'Deixar de usar', onclick: () => natives.unlinkNative() })));
}

/** Projeto vazio (sem código e sem nativo): aviso "Usar um nativo" com a lista. */
function emptyProjectNotice() {
  return h('div', { class: 'native-empty', attrs: { role: 'note' } },
    h('div', { class: 'native-empty-title', text: 'Projeto vazio — usar um nativo?' }),
    h('p', { class: 'muted small', text: 'Um nativo é um projeto pronto que vem com o ModBridge: o projeto passa a rodá-lo (só leitura, atualiza com o app) e você ajusta pelas Opções. Ou crie arquivos (Ctrl+N) para escrever o seu.' }),
    natives.nativeChoices());
}

/**
 * Nó fixo "Dados do personagem": atalhos para o que o personagem guarda entre uma execução e outra — Memória (painel IA)
 * e Aprendizado (painel dos reflexos) — e a pasta de dados: <projeto>/.state ou, num projeto que usa um nativo,
 * <ModBridgeHome>/nativos/<id>/.state (stateDirectory do ProjectInfo).
 */
function renderCharacterData(p, files, collapsed) {
  const isCollapsed = collapsed.has(DATA_NODE_ID);
  const dataDir = p.stateDirectory || '';
  const where = p.native ? 'dados do ModBridge' : '.state';
  treeEl.appendChild(groupRow({
    id: DATA_NODE_ID,
    depth: 0,
    icon: icons.character,
    label: 'Dados do personagem',
    hint: '',
    title: `O que o personagem lembra (Memória) e aprende (Aprendizado), salvo entre uma execução e outra.\nPasta de dados: ${dataDir || where}`,
    collapsed: isCollapsed,
    kindClass: 'group-data',
    onContext: (event) => dataMenu(event),
  }));
  if (isCollapsed) return;

  const reflexCount = files.filter((f) => f.group === 'reflexes').length;
  treeEl.appendChild(dataRow({
    icon: icons.memory,
    label: 'Memória',
    hint: 'painel IA',
    title: 'O que os personagens lembram (ctx.Memory): fatos, relações e episódios. Abre o painel IA → Memória (ver, apagar, abrir a pasta).',
    onClick: () => commands.showMemory(),
  }));
  treeEl.appendChild(dataRow({
    icon: icons.learning,
    label: 'Aprendizado (reflexos)',
    hint: reflexCount ? plural(reflexCount, 'reflexo') : 'nenhum reflexo',
    title: 'O que os reflexos ([Reflex], pasta Reflexos/) aprenderam: decisões, pesos, impactos e curva. Abre o painel Aprendizado.',
    onClick: () => commands.showLearning(),
  }));
  treeEl.appendChild(dataRow({
    icon: icons.openFolder,
    label: 'Abrir pasta de dados',
    hint: where,
    title: `Abrir no Explorer do Windows${dataDir ? `:\n${dataDir}` : ''}${p.native ? '\n(O projeto usa um nativo: os dados ficam na pasta de dados do ModBridge, não na pasta do projeto.)' : ''}`,
    onClick: () => commands.openDataFolder('state'),
  }));
}

function dataRow({ icon, label, hint, title, onClick }) {
  return h('div', {
    class: 'tree-row data-link',
    style: { paddingLeft: `${6 + 18 + 16}px` },
    title,
    attrs: { role: 'treeitem' },
    onclick: onClick,
    oncontextmenu: (event) => {
      event.preventDefault();
      dataMenu(event);
    },
  },
  h('span', { class: 'row-icon', html: icon }),
  h('span', { class: 'row-label', text: label }),
  hint ? h('span', { class: 'row-hint', text: hint }) : null);
}

function dataMenu(event) {
  dialogs.showContextMenu(event.clientX, event.clientY, [
    { label: 'Memória', icon: icons.memory, onClick: () => commands.showMemory() },
    { label: 'Aprendizado (reflexos)', icon: icons.learning, onClick: () => commands.showLearning() },
    '-',
    { label: 'Abrir pasta de dados', icon: icons.openFolder, onClick: () => commands.openDataFolder('state') },
    { label: 'Abrir a memória no Explorer', icon: icons.reveal, onClick: () => commands.openDataFolder('memory') },
    { label: 'Abrir o aprendizado no Explorer', icon: icons.reveal, onClick: () => commands.openDataFolder('learning') },
  ]);
}

function renderEventFolders(p, folder, groupFiles, collapsed) {
  // Subpastas (inclusive vazias) + arquivos direto em Eventos/.
  const folders = new Map();
  for (const ev of p.eventFolders || []) {
    folders.set(ev.folder.toLowerCase(), { folder: ev.folder, eventType: ev.eventType, files: [] });
  }

  const loose = [];
  for (const f of groupFiles) {
    if (!f.eventFolder) {
      loose.push(f);
      continue;
    }

    const key = f.eventFolder.toLowerCase();
    if (!folders.has(key)) folders.set(key, { folder: f.eventFolder, eventType: f.eventType || f.eventFolder, files: [] });
    folders.get(key).files.push(f);
  }

  for (const entry of folders.values()) {
    const id = `e:${entry.folder.toLowerCase()}`;
    const isCollapsed = collapsed.has(id);
    const wildcard = entry.eventType && entry.eventType !== entry.folder;
    treeEl.appendChild(groupRow({
      id,
      depth: 1,
      icon: icons.folder,
      label: entry.eventType || entry.folder,
      hint: wildcard ? '(todos)' : '',
      title: `${folder.relativePath}/${entry.folder}  ↔  [OnEvent("${entry.eventType}")]`,
      collapsed: isCollapsed,
      kindClass: 'group-event-type mono',
      count: entry.files.length,
      onContext: (event) => folderMenu(event, folder, entry),
      onNew: () => project.newFile({ kind: 'event', eventType: entry.eventType }),
    }));
    if (!isCollapsed) {
      for (const f of entry.files) treeEl.appendChild(fileRow(f, 2));
      if (!entry.files.length) treeEl.appendChild(h('div', { class: 'tree-hint', style: { paddingLeft: '52px' }, text: 'vazio' }));
    }
  }

  for (const f of loose) treeEl.appendChild(fileRow(f, 1));
  if (!folders.size && !loose.length) {
    treeEl.appendChild(h('div', { class: 'tree-hint', style: { paddingLeft: '34px' }, text: 'nenhuma ação de evento' }));
  }
}

function groupRow({ id, depth, icon, label, hint, title, collapsed, kindClass, count, onContext, onNew }) {
  const toggle = () => {
    setCollapsed(id, !collapsed);
    render();
  };

  return h('div', {
    class: `tree-row group ${kindClass || ''}`,
    style: { paddingLeft: `${6 + depth * 18}px` },
    title: title || '',
    attrs: { role: 'treeitem', 'aria-expanded': collapsed ? 'false' : 'true' },
    onclick: toggle,
    oncontextmenu: (event) => {
      event.preventDefault();
      if (onContext) onContext(event);
    },
  },
  h('span', { class: 'twisty', html: collapsed ? icons.chevronRight : icons.chevronDown }),
  h('span', { class: 'row-icon', html: icon }),
  h('span', { class: 'row-label', text: label }),
  hint ? h('span', { class: 'row-hint', text: hint }) : null,
  h('span', { class: 'row-spacer' }),
  count ? h('span', { class: 'row-count', text: String(count) }) : null,
  onNew ? h('button', {
    type: 'button',
    class: 'icon-btn row-action',
    title: 'Novo arquivo aqui',
    html: icons.newFile,
    onclick: (event) => {
      event.stopPropagation();
      onNew();
    },
  }) : null);
}

function fileRow(f, depth, label) {
  const tab = editor.findTab(f.path);
  const dirty = tab && editor.isDirty(tab);
  const activeTab = editor.getActiveTab();
  const isActive = activeTab && samePath(activeTab.path, f.path);
  const isSelected = selectedPath && samePath(selectedPath, f.path);
  return h('div', {
    class: `tree-row file${isActive ? ' active' : ''}${isSelected ? ' selected' : ''}${tab ? ' open' : ''}${f.native ? ' native' : ''}`,
    style: { paddingLeft: `${6 + depth * 18 + 16}px` },
    title: f.native ? `${f.relativePath}\nDo nativo: só leitura (atualiza com o ModBridge).` : f.relativePath,
    dataset: { path: f.path },
    attrs: { role: 'treeitem' },
    onclick: () => {
      selectedPath = f.path;
      editor.openFile(f.path);
    },
    oncontextmenu: (event) => {
      event.preventDefault();
      selectedPath = f.path;
      render();
      fileMenu(event, f);
    },
  },
  h('span', { class: 'row-icon', html: iconForFile(f.name) }),
  h('span', { class: 'row-label', text: label || f.name }),
  f.native ? h('span', { class: 'badge native row-badge', text: 'nativo' }) : null,
  dirty ? h('span', { class: 'dirty-dot', title: 'Alterações não salvas', text: '●' }) : null);
}

function fileMenu(event, f) {
  if (f.native) {
    dialogs.showContextMenu(event.clientX, event.clientY, [
      { label: 'Abrir (só leitura)', icon: icons.file, onClick: () => editor.openFile(f.path) },
      '-',
      { label: 'Tornar o projeto seu…', icon: icons.rename, onClick: () => natives.askToOwn() },
      { label: 'Opções…', icon: icons.options, disabled: !(state.project && state.project.optionCount), onClick: () => natives.openOptions() },
      '-',
      { label: 'Revelar no Explorer do Windows', icon: icons.reveal, onClick: () => rpc.request('app/revealInExplorer', { path: f.path }) },
    ]);
    return;
  }

  const isManifest = f.group === 'root' && f.name.toLowerCase() === 'modbridge.project.json';
  dialogs.showContextMenu(event.clientX, event.clientY, [
    { label: 'Abrir', icon: icons.file, onClick: () => editor.openFile(f.path) },
    '-',
    { label: 'Renomear…', icon: icons.rename, shortcut: 'F2', disabled: isManifest, onClick: () => project.renameFile(f.path) },
    { label: 'Excluir…', icon: icons.trash, shortcut: 'Del', danger: true, disabled: isManifest, onClick: () => project.deleteFile(f.path) },
    '-',
    { label: 'Revelar no Explorer do Windows', icon: icons.reveal, onClick: () => rpc.request('app/revealInExplorer', { path: f.path }) },
  ]);
}

function folderMenu(event, folder, eventEntry) {
  const kind = KIND_FOR_GROUP[folder.kind];
  const path = `${state.project.directory}\\${folder.relativePath.replace(/\//g, '\\')}${eventEntry ? '\\' + eventEntry.folder : ''}`;
  dialogs.showContextMenu(event.clientX, event.clientY, [
    {
      label: 'Novo arquivo aqui…',
      icon: icons.newFile,
      disabled: !kind,
      onClick: () => project.newFile({ kind, eventType: eventEntry ? eventEntry.eventType : undefined }),
    },
    '-',
    { label: 'Revelar no Explorer do Windows', icon: icons.reveal, onClick: () => rpc.request('app/revealInExplorer', { path }) },
  ]);
}

function onTreeKey(event) {
  if (!selectedPath || !state.project) return;
  const f = (state.project.files || []).find((x) => samePath(x.path, selectedPath));
  if (!f) return;
  const isManifest = (f.group === 'root' && f.name.toLowerCase() === 'modbridge.project.json') || f.native;
  if (event.key === 'F2' && !isManifest) {
    event.preventDefault();
    project.renameFile(f.path);
  } else if (event.key === 'Delete' && !isManifest) {
    event.preventDefault();
    project.deleteFile(f.path);
  } else if (event.key === 'Enter') {
    event.preventDefault();
    editor.openFile(f.path);
  }
}
