// Barra de status: projeto, execução, conexão, jogo conectado, projeto ativo, IA local | posição do cursor,
// linguagem, autocomplete, tema.

import { state, on } from './state.js';
import { h, clear, basename } from './util.js';
import * as editor from './editor.js';
import * as commands from './commands.js';
import { bestGame, bridgeLabel } from './games.js';
import { shortStatus } from './ai.js';
import { toggleSidePanel } from './session.js';
import { audioIndicator } from './audio.js';

let el = {};

export function initStatusbar(container) {
  clear(container);
  el.project = h('span', { class: 'sb-item' });
  el.run = h('span', { class: 'sb-item' });
  el.bridge = h('button', { type: 'button', class: 'sb-item sb-button', onclick: () => toggleSidePanel(true) });
  el.game = h('button', { type: 'button', class: 'sb-item sb-button', onclick: () => commands.openGames() });
  el.agent = h('button', { type: 'button', class: 'sb-item sb-button', onclick: () => toggleSidePanel(true) });
  el.ai = h('button', { type: 'button', class: 'sb-item sb-button sb-ai', onclick: () => commands.openAi() });
  el.dirty = h('span', { class: 'sb-item' });
  el.cursor = h('span', { class: 'sb-item' });
  el.lang = h('span', { class: 'sb-item' });
  el.completion = h('button', { type: 'button', class: 'sb-item sb-button', title: 'Ligar/desligar o autocomplete', onclick: () => commands.toggleAutocomplete() });
  el.formatOnSave = h('span', { class: 'sb-item' });
  el.diagnostics = h('button', { type: 'button', class: 'sb-item sb-button', text: 'Diagnóstico', title: 'Confere tudo com 1 clique e mostra o que consertar', onclick: () => commands.openDiagnostics() });
  el.theme = h('button', { type: 'button', class: 'sb-item sb-button', title: 'Alternar tema claro/escuro', onclick: () => commands.toggleTheme() });

  container.append(
    h('div', { class: 'sb-left' }, el.project, el.run, el.bridge, el.game, el.agent, el.ai, audioIndicator(), el.dirty),
    h('div', { class: 'sb-right' }, el.cursor, el.lang, el.formatOnSave, el.completion, el.diagnostics, el.theme));

  on('project', renderLeft);
  on('run', renderLeft);
  on('bridge', renderLeft);
  on('session', renderLeft);
  on('dirty', renderLeft);
  on('games', renderLeft);
  on('runtime', renderLeft);
  on('ai', renderAi);
  on('aiLoad', renderAi);
  on('settings', renderRight);
  on('activeTab', renderRight);
  on('cursor', renderCursor);
  renderLeft();
  renderAi();
  renderRight();
  renderCursor(null);
}

/** IA local: ponto colorido + modelo pronto (ou "fechado"/"desligada"); clique abre "IA e modelos". */
function renderAi() {
  const status = state.ai;
  const short = shortStatus(status);
  clear(el.ai);
  el.ai.append(h('span', { class: `sb-dot ${short.kind}` }), document.createTextNode(`IA: ${short.text}`));
  el.ai.className = `sb-item sb-button sb-ai ai-${short.kind}`;
  el.ai.title = `${status ? status.summary : 'IA: …'}\nClique para abrir "IA e modelos".`;
}

const RUN_LABEL = { stopped: 'Parado', starting: 'Iniciando…', running: 'Executando', stopping: 'Parando…' };

function renderLeft() {
  const p = state.project;
  el.project.textContent = p ? `▣ ${p.name}` : 'Nenhum projeto';
  el.project.title = p ? p.directory : '';

  const r = state.run || {};
  el.run.className = `sb-item run-${r.state || 'stopped'}`;
  el.run.textContent = `● ${RUN_LABEL[r.state] || 'Parado'}${r.state === 'running' && r.version ? ` v${r.version}` : ''}`;
  el.run.title = r.message || '';

  const b = state.bridge || {};
  el.bridge.className = `sb-item sb-button bridge-${b.state || 'disconnected'}`;
  el.bridge.textContent = b.state === 'connected'
    ? `Bridge: conectado${state.session ? ` · ${state.session.id}` : ''}`
    : b.state === 'connecting' ? 'Bridge: conectando…' : 'Bridge: desconectado';
  el.bridge.title = `${b.error || b.address || ''}\nClique para abrir o painel Execução.`.trim();

  renderGame();
  renderAgent();

  const dirty = editor.dirtyTabs().length;
  el.dirty.textContent = dirty ? `${dirty} não salvo(s)` : '';
  el.dirty.hidden = !dirty;
}

/** Jogo conectado (monitor de jogos): o melhor estado; clique abre "Jogos e mods". */
function renderGame() {
  const rt = state.runtime;
  const games = state.games || [];
  const bridgeDown = rt && (rt.bridgeState === 'failed' || rt.bridgeState === 'crashed');
  const best = bestGame(games);
  const connected = best && (best.state === 'connected' || best.state === 'scriptsRunning');
  if (bridgeDown) {
    el.game.textContent = `Bridge do ModBridge: ${bridgeLabel(rt.bridgeState)}`;
    el.game.className = 'sb-item sb-button game-error';
  } else if (connected) {
    el.game.textContent = best.summary || `${best.displayName}: conectado`;
    el.game.className = `sb-item sb-button game-${best.state}`;
  } else {
    el.game.textContent = 'Nenhum jogo conectado';
    el.game.className = 'sb-item sb-button game-none';
  }

  const lines = games.map((g) => g.summary).filter(Boolean);
  if (rt && rt.bridgeMessage && bridgeDown) lines.unshift(rt.bridgeMessage);
  lines.push('Clique para abrir "Jogos e mods".');
  el.game.title = lines.join('\n');
}

const AGENT_LABEL = {
  idle: 'iniciando',
  waitingForBridge: 'esperando o bridge',
  waitingForGame: 'esperando um jogo',
  running: 'rodando',
  error: 'com erro',
  paused: 'pausado (F5)',
  off: 'parado',
};

/** Projeto ativo (agente em segundo plano). */
function renderAgent() {
  const rt = state.runtime;
  if (!rt || !rt.activeProject) {
    el.agent.hidden = true;
    return;
  }

  el.agent.hidden = false;
  const name = rt.activeProjectName || basename(rt.activeProject);
  el.agent.textContent = `Ativo: ${name} · ${AGENT_LABEL[rt.agentState] || rt.agentState}`;
  el.agent.className = `sb-item sb-button agent-${rt.agentState}`;
  el.agent.title = `Projeto ativo (roda sozinho em segundo plano): ${rt.activeProject}`
    + (rt.autoRun ? '' : '\nRodar automaticamente: desligado.')
    + '\nClique para abrir o painel Execução.';
}

function renderRight() {
  const s = state.settings;
  const tab = editor.getActiveTab();
  el.lang.textContent = tab ? (tab.isCs ? 'C#' : tab.isCode ? { lua: 'Lua', typescript: 'TypeScript', javascript: 'JavaScript' }[tab.lang] : tab.lang === 'json' ? 'JSON' : tab.lang === 'markdown' ? 'Markdown' : 'Texto') : '';
  el.lang.hidden = !tab;
  el.completion.textContent = `Autocomplete: ${s.completionEnabled ? 'ligado' : 'desligado'}`;
  el.completion.classList.toggle('off', !s.completionEnabled);
  el.formatOnSave.textContent = s.formatOnSave ? 'Formatar ao salvar' : '';
  el.formatOnSave.hidden = !s.formatOnSave;
  el.theme.textContent = s.theme === 'light' ? 'Tema: claro' : 'Tema: escuro';
}

function renderCursor(position) {
  if (!position || !editor.getActiveTab()) {
    el.cursor.textContent = '';
    el.cursor.hidden = true;
    return;
  }

  el.cursor.hidden = false;
  el.cursor.textContent = `Ln ${position.lineNumber}, Col ${position.column}`;
}
