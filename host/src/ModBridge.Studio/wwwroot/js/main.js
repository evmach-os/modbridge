// Inicialização do front-end do ModBridge Studio: carrega o Monaco (AMD local), pede o estado ao .NET (app/init),
// monta a interface (barra de ferramentas, explorador, abas+editor, painel Execução, painéis de baixo, barra de
// status), liga as notificações do .NET e os atalhos de teclado.

import * as rpc from './rpc.js';
import { state, emit, on } from './state.js';
import { loadMonaco } from './monaco-setup.js';
import { h, clear, errorMessage, storageGet, storageSet, basename, dirname, samePath } from './util.js';
import { icons } from './icons.js';
import * as editor from './editor.js';
import * as panels from './panels.js';
import * as explorer from './explorer.js';
import * as session from './session.js';
import * as statusbar from './statusbar.js';
import * as project from './project.js';
import * as dialogs from './dialogs.js';
import * as audio from './audio.js';
import * as commands from './commands.js';
import * as ai from './ai.js';
import * as projectAi from './project-ai.js';
import * as aiPanel from './ai-panel.js';
import * as openWithAi from './open-with-ai.js';
import { BLENDER_ICON } from './blender-panel.js';

const $ = (selector) => document.querySelector(selector);

async function boot() {
  const bootEl = $('#boot');
  const bootText = $('#boot-text');
  if (!rpc.hasBridge()) {
    fatal('Esta página é a interface do ModBridge Studio e precisa ser aberta por ele (dotnet run --project host/src/ModBridge.Studio).');
    return;
  }

  let monaco;
  let init;
  try {
    if (bootText) bootText.textContent = 'Carregando o editor…';
    [monaco, init] = await Promise.all([loadMonaco(), rpc.request('app/init')]);
  } catch (error) {
    fatal(`Não foi possível iniciar: ${errorMessage(error)}`);
    return;
  }

  state.version = init.version;
  state.debug = !!init.debug;
  state.settings = init.settings;
  state.settingsPath = init.settingsPath;
  state.legend = init.legend;
  state.examplesAvailable = !!init.examplesAvailable;
  commands.applyThemeAttribute(init.settings.theme);
  document.title = 'ModBridge Studio';

  restoreLayout();
  buildToolbar();
  panels.initPanels($('#bottom-panel'));
  explorer.initExplorer($('#explorer'));
  session.initSession($('#session-panel'));
  statusbar.initStatusbar($('#statusbar'));
  editor.initEditor(monaco, $('#editor-container'), $('#tabs'), $('#welcome'), init.legend, init.settings);
  buildWelcome();
  projectAi.initProjectAi();
  openWithAi.wireAutoOpen();
  on('openAiDialog', () => commands.openAi());
  wireNotifications();
  audio.initAudio();
  wireShortcuts();
  wireSplitters();

  state.bridge = init.bridge;
  emit('bridge', init.bridge);
  state.session = init.session;
  emit('session', init.session);
  state.run = init.run;
  emit('run', init.run);
  state.runtime = init.runtime || null;
  emit('runtime', state.runtime);
  state.games = init.games || [];
  emit('games', state.games);
  if (init.ai) ai.applyStatus(init.ai);
  emit('settings', state.settings);

  if (bootEl) bootEl.remove();
  panels.log('info', 'studio', `ModBridge Studio ${init.version}${init.debug ? ' (Debug: Ctrl+Shift+I abre o DevTools)' : ''}.`);
  await showBackgroundLog();

  const startup = init.startupProject;
  if (startup && !(init.project && samePath(init.project.directory, startup))) {
    // --project <pasta> (ou outra instância/bandeja pediu): abre e pergunta se vira o projeto ativo.
    if (init.project) await project.applyProject(init.project);
    await project.openProject(startup);
  } else if (init.project) {
    await project.applyProject(init.project);
  } else if (init.settings.reopenLastProject && (init.settings.recentProjects || []).length) {
    await project.openProject(init.settings.recentProjects[0], { silent: true });
  } else {
    emit('project', null);
  }

  session.refreshActions();

  // A bandeja pediu "IA e modelos" enquanto a página não estava pronta.
  if (init.openAiDialog) commands.openAi();
}

/** O que o segundo plano (bridge, projeto ativo, instalações) registrou antes da página abrir. */
async function showBackgroundLog() {
  try {
    const lines = await rpc.request('runtime/log');
    if (Array.isArray(lines) && lines.length) {
      panels.log('info', 'studio', 'Registro do segundo plano (bridge e projeto ativo):');
      panels.appendConsoleLines({ lines, dropped: 0 });
    }
  } catch (error) {
    console.warn('runtime/log', error);
  }
}

/** runtime/changed: espelha nas configurações o que a bandeja/o .NET pode ter mudado. */
function syncSettingsFromRuntime(rt) {
  if (!rt) return;
  const s = state.settings;
  const next = {
    ...s,
    activeProject: rt.activeProject || '',
    autoRunActiveProject: rt.autoRun,
    closeToTray: rt.closeToTray,
    gameNotifications: rt.gameNotifications,
    startWithWindows: rt.startWithWindows,
  };
  const changed = Object.keys(next).some((key) => next[key] !== s[key]);
  if (changed) {
    state.settings = next;
    emit('settings', next);
  }
}

function fatal(message) {
  const bootEl = $('#boot');
  if (bootEl) {
    clear(bootEl);
    bootEl.classList.add('error');
    bootEl.appendChild(h('div', { class: 'boot-box' },
      h('div', { class: 'boot-title', text: 'ModBridge Studio' }),
      h('div', { class: 'boot-error', text: message })));
  }
}

// ---------------------------------------------------------------- notificações do .NET

function wireNotifications() {
  rpc.on('console/lines', (batch) => panels.appendConsoleLines(batch));
  rpc.on('events/batch', (batch) => panels.appendEvents(batch));
  rpc.on('bridge/status', (status) => {
    state.bridge = status;
    emit('bridge', status);
  });
  rpc.on('session/changed', (details) => {
    state.session = details || null;
    emit('session', state.session);
  });
  rpc.on('run/state', (runState) => {
    state.run = runState;
    emit('run', runState);
    if (runState.state === 'stopped') session.refreshActions();
  });
  rpc.on('run/built', (result) => {
    panels.setBuildResult(result);
    session.refreshActions();
    aiPanel.refreshBrains();
  });
  rpc.on('run/scriptError', (error) => panels.appendScriptError(error));
  rpc.on('project/changed', (change) => project.onExternalChanges(change));
  rpc.on('app/closeRequested', () => commands.onCloseRequested());
  rpc.on('runtime/changed', (rt) => {
    state.runtime = rt;
    emit('runtime', rt);
    syncSettingsFromRuntime(rt);
  });
  rpc.on('games/changed', (games) => {
    state.games = games || [];
    emit('games', state.games);
  });
  rpc.on('app/openProject', (request) => {
    if (request && request.directory) project.openProject(request.directory);
  });
  rpc.on('ai/status', (status) => ai.applyStatus(status));
  rpc.on('ai/loadProgress', (progress) => ai.onLoadProgress(progress));
  rpc.on('ai/trace', (batch) => aiPanel.onTrace(batch));
  rpc.on('run/brainCycle', (cycle) => aiPanel.onBrainCycle(cycle));
  rpc.on('app/openAiDialog', () => commands.openAi());
  rpc.on('app/openAudioDialog', () => commands.openAudio());
  rpc.on('app/openDiagnostics', () => commands.openDiagnostics());

  window.addEventListener('unhandledrejection', (event) => {
    const reason = event.reason;
    if (rpc.isCancelled(reason)) {
      event.preventDefault();
      return;
    }

    console.error('promessa rejeitada', reason);
  });
}

// ---------------------------------------------------------------- barra de ferramentas

function toolButton(icon, label, title, onClick, extraClass) {
  return h('button', { type: 'button', class: `tool${extraClass ? ' ' + extraClass : ''}`, title, onclick: onClick },
    h('span', { class: 'tool-icon', html: icon }),
    label ? h('span', { class: 'tool-label', text: label }) : null);
}

function buildToolbar() {
  const bar = $('#toolbar');
  clear(bar);
  const runBtn = toolButton(icons.run, 'Executar', 'Executar o projeto (F5)', () => commands.run(), 'run');
  const stopBtn = toolButton(icons.stop, 'Parar', 'Parar (Shift+F5)', () => commands.stop(), 'stop');
  const reloadBtn = toolButton(icons.reload, 'Recarregar', 'Recompilar agora (Ctrl+Shift+F5)', () => commands.reload());
  const optionsBtn = toolButton(icons.options, 'Opções', 'Opções do projeto: a IA dele e os ajustes sem código', () => commands.openOptions());
  const menuButton = (icon, label, title, items) => {
    const button = toolButton(icon, label, title, () => {
      const rect = button.getBoundingClientRect();
      dialogs.showContextMenu(rect.left, rect.bottom + 2, items());
    });
    button.setAttribute('aria-haspopup', 'menu');
    button.appendChild(h('span', { class: 'tool-icon tool-more', html: icons.chevronDown }));
    return button;
  };
  const sideBtn = toolButton(SIDE_ICON, null, 'Painel Execução: jogo, projeto ativo e ações (Ctrl+Alt+B)', () => session.toggleSidePanel());
  const showSide = (open) => {
    sideBtn.classList.toggle('active', open);
    sideBtn.setAttribute('aria-pressed', String(open));
  };
  on('sidePanel', showSide);
  showSide(false);

  bar.append(
    h('div', { class: 'brand', title: 'ModBridge Studio' }, h('span', { class: 'brand-mark', text: 'MB' }), h('span', { class: 'brand-name', text: 'Studio' })),
    h('div', { class: 'tool-group' },
      menuButton(icons.project, 'Projeto', 'Projeto: novo, abrir, exemplos, nativos e recentes', projectMenuItems)),
    h('div', { class: 'tool-sep' }),
    h('div', { class: 'tool-group' }, runBtn, stopBtn, reloadBtn, optionsBtn),
    h('div', { class: 'tool-sep' }),
    h('div', { class: 'tool-group' },
      menuButton(icons.character, 'Criar com IA', 'Criar um mod, programar ou modelar com a IA', createMenuItems)),
    h('div', { class: 'tool-sep' }),
    h('div', { class: 'tool-group' },
      toolButton(icons.newFile, null, 'Novo arquivo por tipo (Ctrl+N)', () => commands.newFile()),
      toolButton(icons.save, null, 'Salvar (Ctrl+S)', () => commands.save()),
      menuButton(icons.saveAll, null, 'Mais do arquivo: salvar tudo e formatar', () => [
        { label: 'Salvar tudo', shortcut: 'Ctrl+Shift+S', icon: icons.saveAll, onClick: () => commands.saveAll() },
        { label: 'Formatar documento', shortcut: 'Shift+Alt+F', icon: icons.format, onClick: () => commands.format() },
      ])),
    h('div', { class: 'tool-spacer' }),
    h('div', { class: 'tool-group' },
      toolButton(icons.gamepad, 'Jogos e mods', 'Instalar o mod em cada jogo e ver a conexão', () => commands.openGames()),
      toolButton(icons.chip, 'IA e modelos', 'Ligar a IA, escolher a padrão e testar', () => commands.openAi()),
      toolButton(icons.microphone, 'Áudio', 'A IA ouve o microfone e o som do jogo (desligado até você ligar)', () => commands.openAudio()),
      toolButton(icons.friends, 'Amigos', 'Jogar com amigos: abrir uma sala ou entrar com um convite', () => commands.openCoop())),
    h('div', { class: 'tool-sep' }),
    h('div', { class: 'tool-group' },
      sideBtn,
      toolButton(icons.settings, null, 'Configurações', () => commands.openSettings())));

  const update = () => {
    const r = state.run || {};
    const running = r.state === 'running';
    const busy = r.state === 'starting' || r.state === 'stopping';
    runBtn.disabled = !state.project || running || busy;
    optionsBtn.disabled = !state.project;
    stopBtn.disabled = !running || busy;
    reloadBtn.disabled = !running || busy;
  };
  on('run', update);
  on('project', update);
  update();
}

const SIDE_ICON = '<svg class="icon" viewBox="0 0 16 16" width="16" height="16" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linejoin="round" aria-hidden="true">'
  + '<rect x="2" y="3" width="12" height="10" rx="1"/><path d="M10 3v10"/></svg>';

/** O menu "Criar com IA". */
function createMenuItems() {
  return [
    ...(state.settings.modCreationEnabled === false ? []
      : [{ label: 'Criar mod…', shortcut: 'conversando, do pedido ao jogo', icon: icons.character, onClick: () => panels.showModCreation() }]),
    { label: 'Programar…', shortcut: 'muda os scripts deste projeto', icon: icons.ai, onClick: () => panels.showCoding() },
    { label: 'Blender…', shortcut: 'modela e envia ao Skyrim', icon: BLENDER_ICON, onClick: () => panels.showBlender() },
    '-',
    { label: 'Abrir com IA…', shortcut: 'Claude Code, Cursor e outros', icon: openWithAi.icon, disabled: !state.project, onClick: () => openWithAi.openWithAiDialog() },
  ];
}

/** O menu Projeto: criar e abrir, os prontos, os recentes e fechar. */
function projectMenuItems() {
  const recents = (state.settings.recentProjects || []).slice(0, 8);
  const items = [
    { label: 'Novo projeto…', shortcut: 'Ctrl+Shift+N', icon: icons.newProject, onClick: () => commands.newProject() },
    { label: 'Abrir projeto…', shortcut: 'Ctrl+O', icon: icons.openFolder, onClick: () => commands.openProject() },
    '-',
    { label: 'Exemplos…', icon: icons.examples, onClick: () => commands.openExamples() },
    { label: 'Nativos (projetos prontos)…', icon: icons.native, onClick: () => commands.openNatives() },
    '-',
    ...(recents.length ? recents.map((dir) => ({
      label: basename(dir),
      shortcut: dirname(dir),
      icon: icons.recent,
      onClick: () => project.openProject(dir),
    })) : [{ label: 'Nenhum projeto recente', disabled: true }]),
  ];
  if (state.project) {
    items.push('-', { label: 'Fechar projeto', icon: icons.close, onClick: () => project.closeProject() });
  }

  return items;
}

// ---------------------------------------------------------------- tela inicial (sem abas)

function buildWelcome() {
  const welcome = $('#welcome');
  const render = () => {
    clear(welcome);
    const recents = (state.settings.recentProjects || []).slice(0, 8);
    const p = state.project;
    welcome.appendChild(h('div', { class: 'welcome-box' },
      h('div', { class: 'welcome-title' }, h('span', { class: 'brand-mark big', text: 'MB' }), h('span', { text: 'ModBridge Studio' })),
      h('p', { class: 'muted', text: 'Crie mods e personagens com IA para os seus jogos.' }),
      h('div', { class: 'welcome-cols' },
        h('div', null,
          h('h3', { text: p ? p.name : 'Começar' }),
          p
            ? h('div', { class: 'welcome-actions' },
              h('button', { type: 'button', class: 'link-btn', text: 'Novo arquivo…  (Ctrl+N)', onclick: () => commands.newFile() }),
              h('button', { type: 'button', class: 'link-btn', text: 'Executar o projeto  (F5)', onclick: () => commands.run() }),
              p.isEmpty ? h('button', { type: 'button', class: 'link-btn', text: 'Usar um nativo…  (projeto pronto)', onclick: () => commands.openNatives() }) : null,
              h('button', { type: 'button', class: 'link-btn', text: 'Opções…  (IA e ajustes)', onclick: () => commands.openOptions() }),
              h('p', { class: 'muted small', text: p.isEmpty ? 'Projeto vazio: crie um arquivo ou use um nativo (lista no Explorador).' : 'Abra um arquivo no Explorador à esquerda.' }),
              characterDataHint())
            : h('div', { class: 'welcome-actions' },
              state.settings.modCreationEnabled === false ? null : h('button', { type: 'button', class: 'link-btn', text: 'Criar um mod conversando…', onclick: () => panels.showModCreation() }),
              h('button', { type: 'button', class: 'link-btn', text: 'Novo projeto…  (Ctrl+Shift+N)', onclick: () => commands.newProject() }),
              h('button', { type: 'button', class: 'link-btn', text: 'Abrir projeto…  (Ctrl+O)', onclick: () => commands.openProject() }),
              h('button', { type: 'button', class: 'link-btn', text: 'Exemplos…', onclick: () => commands.openExamples() }),
              h('button', { type: 'button', class: 'link-btn', text: 'Nativos…  (projetos prontos)', onclick: () => commands.openNatives() }),
              characterDataHint()),
          h('h3', { text: 'Recentes' }),
          recents.length
            ? h('div', { class: 'welcome-recents' }, recents.map((dir) => h('div', { class: 'recent-row' },
              h('button', { type: 'button', class: 'link-btn', text: basename(dir), title: dir, onclick: () => project.openProject(dir) }),
              h('span', { class: 'muted small ellipsis', text: dirname(dir) }),
              h('button', { type: 'button', class: 'icon-btn small', title: 'Tirar da lista', html: icons.close, onclick: () => project.removeRecent(dir) }))))
            : h('p', { class: 'muted small', text: 'Nenhum projeto recente.' })),
        h('div', null,
          h('h3', { text: 'Primeiros passos' }),
          firstSteps(),
          h('details', { class: 'more' }, h('summary', { text: 'Atalhos do teclado' }), h('table', { class: 'shortcuts' },
            shortcutRow('Ctrl+S', 'Salvar'),
            shortcutRow('Ctrl+Shift+S', 'Salvar tudo'),
            shortcutRow('Shift+Alt+F', 'Formatar documento'),
            shortcutRow('F5', 'Executar'),
            shortcutRow('Shift+F5', 'Parar'),
            shortcutRow('Ctrl+Shift+F5', 'Recarregar'),
            shortcutRow('Ctrl+N', 'Novo arquivo'),
            shortcutRow('Ctrl+O', 'Abrir projeto'),
            shortcutRow('Ctrl+Shift+N', 'Novo projeto'),
            shortcutRow('Ctrl+W', 'Fechar aba'),
            shortcutRow('Ctrl+Espaço', 'Autocomplete (se ligado)'),
            shortcutRow('F12', 'Ir para definição (ou Ctrl+clique)'),
            shortcutRow('Alt+F12', 'Espiar definição'),
            shortcutRow('Shift+F12', 'Referências'),
            shortcutRow('Ctrl+F12', 'Ir para implementação'),
            shortcutRow('Ctrl+- / Ctrl+Shift+-', 'Voltar / Avançar (ou Alt+← / Alt+→)'),
            shortcutRow('Ctrl+Alt+B', 'Painel Execução'),
            state.debug ? shortcutRow('Ctrl+Shift+I', 'DevTools (Debug)') : null))))));
  };

  on('settings', render);
  on('project', render);
  // Só os passos mudam sozinhos: refazer a tela toda tiraria o foco e fecharia os atalhos.
  const steps = () => {
    const old = welcome.querySelector('.first-steps');
    if (!old) return;
    const next = firstSteps();
    if (next.textContent !== old.textContent) old.replaceWith(next);
  };
  for (const event of ['games', 'ai', 'runtime']) on(event, steps);
  render();
}

/** Os três passos para começar, com o estado de cada um. */
function firstSteps() {
  const games = state.games || [];
  const ready = games.filter((g) => g.state && g.state !== 'modNotInstalled');
  const connected = games.filter((g) => g.connected);
  const ai = state.ai;
  const aiReady = !!(ai && ai.enabled && ai.available);
  const active = state.runtime && state.runtime.activeProject;
  const step = (done, title, detail, label, onClick) => h('li', { class: done ? 'done' : '' },
    h('span', { class: 'step-mark', html: done ? icons.check : '', attrs: { role: 'img', 'aria-label': done ? 'Feito' : 'A fazer' } }),
    h('div', null, h('div', { class: 'step-title', text: title }), h('div', { class: 'muted small', text: detail })),
    h('button', { type: 'button', class: `btn small${done ? '' : ' primary'}`, text: label, onclick: onClick }));
  return h('ol', { class: 'first-steps' },
    step(ready.length > 0, 'Preparar um jogo',
      connected.length ? `Conectado: ${connected.map((g) => g.displayName).join(', ')}.`
        : ready.length ? `Pronto: ${ready.map((g) => g.displayName).join(', ')}. Abra o jogo: ele conecta sozinho.` : 'Instale o mod do ModBridge no seu jogo.',
      'Jogos e mods', () => commands.openGames()),
    step(aiReady, 'Ligar a IA (opcional)', aiReady ? 'O motor-llm está aberto.' : 'Para personagens que conversam e para criar mods com IA.', 'IA e modelos', () => commands.openAi()),
    step(!!active, 'Escolher um projeto', active ? `"${state.runtime.activeProjectName || basename(active)}" roda sozinho quando o jogo conecta.` : 'Comece por um pronto; ele roda quando o jogo conecta.',
      'Projetos prontos', () => commands.openNatives()));
}

/** Linha curta da tela inicial: onde ficam os Nativos, a Memória e o Aprendizado do personagem. */
function characterDataHint() {
  const link = (text, title, onClick) => h('button', { type: 'button', class: 'link-btn inline', text, title, onclick: onClick });
  return h('p', { class: 'muted small welcome-hint' },
    'Personagem pronto: ',
    link('Nativos', 'Projetos prontos que vêm com o ModBridge', () => commands.openNatives()),
    '. O que ele lembra: ',
    link('Memória', 'Painel IA → Memória', () => commands.showMemory()),
    '. O que aprende: ',
    link('Aprendizado', 'Painel Aprendizado (reflexos)', () => commands.showLearning()),
    '.');
}

function shortcutRow(keys, label) {
  return h('tr', null, h('td', null, h('kbd', { text: keys })), h('td', { text: label }));
}

// ---------------------------------------------------------------- atalhos

function wireShortcuts() {
  window.addEventListener('keydown', (event) => {
    if (dialogs.isModalOpen()) return;
    const ctrl = event.ctrlKey || event.metaKey;
    const shift = event.shiftKey;
    const alt = event.altKey;
    const code = event.code;
    let handled = true;

    // F12 / Alt+F12 / Shift+F12 / Ctrl+F12 / Ctrl+Shift+F12 NÃO são tratados aqui: seguem para o Monaco (definição,
    // espiar, referências, implementação). O DevTools (só Debug) é Ctrl+Shift+I.
    if (ctrl && !shift && !alt && code === 'KeyS') commands.save();
    else if (ctrl && shift && !alt && code === 'KeyS') commands.saveAll();
    else if (!ctrl && shift && alt && code === 'KeyF') commands.format();
    else if (event.key === 'F5' && !ctrl && !shift && !alt) commands.run();
    else if (event.key === 'F5' && !ctrl && shift && !alt) commands.stop();
    else if (event.key === 'F5' && ctrl && shift && !alt) commands.reload();
    else if (ctrl && !shift && !alt && code === 'KeyN') commands.newFile();
    else if (ctrl && shift && !alt && code === 'KeyN') commands.newProject();
    else if (ctrl && !shift && !alt && code === 'KeyO') commands.openProject();
    else if (ctrl && !shift && !alt && (code === 'KeyW' || event.key === 'F4')) commands.closeTab();
    else if (ctrl && alt && !shift && code === 'KeyB') session.toggleSidePanel();
    else if (ctrl && shift && !alt && code === 'KeyI' && state.debug) commands.openDevTools();
    else if (ctrl && !shift && !alt && isMinus(code)) commands.navigateBack();
    else if (ctrl && shift && !alt && isMinus(code)) commands.navigateForward();
    else if (alt && !ctrl && !shift && code === 'ArrowLeft') commands.navigateBack();
    else if (alt && !ctrl && !shift && code === 'ArrowRight') commands.navigateForward();
    else if (event.key === 'F5' || (ctrl && !shift && !alt && code === 'KeyP' && !editorFocused())) {
      // Outras combinações com F5 / imprimir: ignoradas (os atalhos do navegador já estão desligados no WebView2).
    } else handled = false;

    if (handled) {
      event.preventDefault();
      event.stopPropagation();
    }
  }, true);

  // Botões laterais do mouse: 3 = voltar, 4 = avançar. preventDefault também no mousedown/auxclick, para o WebView2
  // não navegar no histórico da página.
  const isSideButton = (event) => event.button === 3 || event.button === 4;
  for (const type of ['mousedown', 'auxclick']) {
    window.addEventListener(type, (event) => {
      if (!isSideButton(event)) return;
      event.preventDefault();
      event.stopPropagation();
    }, true);
  }

  window.addEventListener('mouseup', (event) => {
    if (!isSideButton(event)) return;
    event.preventDefault();
    event.stopPropagation();
    if (dialogs.isModalOpen()) return;
    if (event.button === 3) commands.navigateBack();
    else commands.navigateForward();
  }, true);

  // Menu de contexto padrão do navegador desligado fora dos campos de texto (o Monaco tem o dele).
  document.addEventListener('contextmenu', (event) => {
    const target = event.target;
    if (target && (target.closest('input, textarea') || target.closest('.monaco-editor'))) return;
    event.preventDefault();
  });
}

/** Tecla "-" (a do teclado principal, como no Visual Studio, ou a do teclado numérico). */
function isMinus(code) {
  return code === 'Minus' || code === 'NumpadSubtract';
}

function editorFocused() {
  const active = document.activeElement;
  return !!(active && active.closest && active.closest('.monaco-editor'));
}

// ---------------------------------------------------------------- divisórias

const LAYOUT_DEFAULTS = { explorer: 260, session: 300, bottom: 220 };

function restoreLayout() {
  const layout = { ...LAYOUT_DEFAULTS, ...storageGet('mb.layout', {}) };
  applyLayout(layout);
}

function applyLayout(layout) {
  const app = $('#app');
  app.style.setProperty('--explorer-w', `${clamp(layout.explorer, 160, 600)}px`);
  app.style.setProperty('--session-w', `${clamp(layout.session, 200, 640)}px`);
  app.style.setProperty('--bottom-h', `${clamp(layout.bottom, 80, Math.max(120, window.innerHeight - 220))}px`);
}

function clamp(value, min, max) {
  const n = Number(value);
  return Math.min(max, Math.max(min, Number.isFinite(n) ? n : min));
}

function wireSplitters() {
  for (const splitter of document.querySelectorAll('.splitter')) {
    splitter.addEventListener('mousedown', (event) => {
      event.preventDefault();
      const kind = splitter.dataset.split;
      const layout = { ...LAYOUT_DEFAULTS, ...storageGet('mb.layout', {}) };
      const startX = event.clientX;
      const startY = event.clientY;
      const start = { ...layout };
      document.body.classList.add(kind === 'bottom' ? 'resizing-v' : 'resizing-h');

      const move = (e) => {
        if (kind === 'explorer') layout.explorer = start.explorer + (e.clientX - startX);
        else if (kind === 'session') layout.session = start.session - (e.clientX - startX);
        else if (kind === 'bottom') layout.bottom = start.bottom - (e.clientY - startY);
        applyLayout(layout);
      };

      const up = () => {
        document.removeEventListener('mousemove', move);
        document.removeEventListener('mouseup', up);
        document.body.classList.remove('resizing-v', 'resizing-h');
        layout.explorer = clamp(layout.explorer, 160, 600);
        layout.session = clamp(layout.session, 200, 640);
        layout.bottom = clamp(layout.bottom, 80, Math.max(120, window.innerHeight - 220));
        storageSet('mb.layout', layout);
      };

      document.addEventListener('mousemove', move);
      document.addEventListener('mouseup', up);
    });
  }

  window.addEventListener('resize', () => restoreLayout());
}

boot();
