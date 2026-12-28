// Barra de baixo: o jogo, o mod que está ligado, a IA e, com um arquivo aberto, o cursor e a linguagem. Só o que muda enquanto
// se joga ou edita; ajustes ficam em Ajustes, e a conexão (que só interessa quando falha) toma o lugar do jogo.

import { state, on } from './state.js';
import { h, clear, basename } from './util.js';
import * as editor from './editor.js';
import * as commands from './commands.js';
import { bestGame, bridgeLabel } from './games.js';
import { shortStatus } from './ai.js';
import { toggleSidePanel } from './session.js';
import { audioIndicator } from './audio.js';
import { currentPage, showEditor } from './pages.js';

let el = {};

export function initStatusbar(container) {
  clear(container);
  const button = (onclick) => h('button', { type: 'button', class: 'sb-item sb-button', onclick });
  el.game = button(() => commands.openGames());
  el.mod = button(() => {
    if (state.mode === 'jogar') return commands.openGames();
    showEditor();
    return toggleSidePanel(true);
  });
  el.ai = button(() => commands.openAi());
  el.dirty = h('span', { class: 'sb-item' });
  el.cursor = h('span', { class: 'sb-item' });
  el.lang = h('span', { class: 'sb-item' });
  container.append(
    h('div', { class: 'sb-left' }, el.game, el.mod, el.ai, audioIndicator()),
    h('div', { class: 'sb-right' }, el.dirty, el.cursor, el.lang));

  for (const event of ['run', 'dirty', 'games', 'runtime', 'project']) on(event, renderLeft);
  on('ai', renderAi);
  on('aiLoad', renderAi);
  on('activeTab', renderRight);
  on('page', renderRight);
  on('cursor', renderCursor);
  renderLeft();
  renderAi();
  renderRight();
}

const dot = (element, kind, text) => {
  clear(element);
  element.append(h('span', { class: `sb-dot ${kind}` }), h('span', { class: 'sb-text', text }));
};

function renderAi() {
  const status = state.ai;
  const short = shortStatus(status);
  dot(el.ai, short.kind, `IA: ${short.text}`);
  el.ai.title = status ? status.summary : '';
}

const AGENT_LABEL = {
  idle: 'iniciando',
  waitingForBridge: 'esperando a conexão',
  waitingForGame: 'esperando o jogo',
  running: 'ligado',
  error: 'com erro',
  paused: 'em pausa',
  off: 'desligado',
};

function renderLeft() {
  const rt = state.runtime;
  const games = state.games || [];
  const best = bestGame(games);
  if (rt && (rt.bridgeState === 'failed' || rt.bridgeState === 'crashed')) {
    dot(el.game, 'closed', `Conexão: ${bridgeLabel(rt.bridgeState)}`);
    el.game.title = rt.bridgeMessage || '';
  } else {
    const connected = best && (best.state === 'connected' || best.state === 'scriptsRunning');
    dot(el.game, connected ? 'ready' : 'off', connected ? `${best.displayName} conectado` : 'Nenhum jogo aberto');
    el.game.title = games.map((g) => g.summary).filter(Boolean).join('\n');
  }

  // F5 no Studio ou o mod do segundo plano: um roda por vez.
  const run = state.run || {};
  const manual = run.state && run.state !== 'stopped';
  const active = rt && (rt.agentProject || rt.activeProject);
  el.mod.hidden = !manual && !active;
  if (manual) {
    const label = { starting: 'iniciando', running: 'rodando', stopping: 'parando' }[run.state];
    dot(el.mod, run.state === 'running' ? 'ready' : 'loading', `${state.project ? state.project.name : 'Projeto'}: ${label}`);
    el.mod.title = run.message || '';
  } else if (active) {
    const kind = { running: 'ready', error: 'closed', off: 'off' }[rt.agentState] || 'loading';
    dot(el.mod, kind, `${rt.agentProject ? rt.agentProjectName : rt.activeProjectName || basename(active)}: ${AGENT_LABEL[rt.agentState] || rt.agentState}`);
    el.mod.title = active;
  }

  const dirty = editor.dirtyTabs().length;
  el.dirty.textContent = dirty ? `${dirty} sem salvar` : '';
  el.dirty.hidden = !dirty;
}

const LANGUAGE = { cs: 'C#', csharp: 'C#', lua: 'Lua', typescript: 'TypeScript', javascript: 'JavaScript', json: 'JSON', markdown: 'Markdown' };

function renderRight() {
  const tab = currentPage() === 'editor' ? editor.getActiveTab() : null;
  el.lang.hidden = !tab;
  el.lang.textContent = tab ? (tab.isCs ? 'C#' : LANGUAGE[tab.lang] || 'Texto') : '';
  if (!tab) el.cursor.hidden = true;
}

function renderCursor(position) {
  const show = !!position && currentPage() === 'editor' && !!editor.getActiveTab();
  el.cursor.hidden = !show;
  if (show) el.cursor.textContent = `Linha ${position.lineNumber}, coluna ${position.column}`;
}
