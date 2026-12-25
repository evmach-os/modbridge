// Painel Sessão (direita): conexão com o bridge, escolha da sessão, execução, "Executar ação" e capacidades.

import * as rpc from './rpc.js';
import { state, on, emit } from './state.js';
import { icons } from './icons.js';
import { h, clear, errorMessage, storageGet, storageSet, formatTime, basename, samePath } from './util.js';
import * as dialogs from './dialogs.js';
import * as panels from './panels.js';
import * as commands from './commands.js';
import { bridgeLabel, bestGame } from './games.js';

let el = {};
let actionRunning = false;

export function initSession(container) {
  clear(container);

  el.statusDot = h('span', { class: 'status-dot' });
  el.statusText = h('span', { class: 'status-text' });
  el.address = h('div', { class: 'muted small mono ellipsis' });
  el.error = h('div', { class: 'error-text small' });
  el.connectBtn = h('button', { type: 'button', class: 'btn small', onclick: connect });
  el.disconnectBtn = h('button', { type: 'button', class: 'btn small', text: 'Desconectar', onclick: disconnect });

  el.sessionSelect = h('select', { class: 'input', onchange: () => selectSession(el.sessionSelect.value) });
  el.sessionInfo = h('div', { class: 'muted small' });

  el.runState = h('div', { class: 'run-state' });
  el.runMessage = h('div', { class: 'muted small' });
  el.runBtn = h('button', { type: 'button', class: 'btn small primary', title: 'Executar (F5)', onclick: () => commands.run() },
    h('span', { class: 'btn-icon', html: icons.run }), 'Executar');
  el.stopBtn = h('button', { type: 'button', class: 'btn small', title: 'Parar (Shift+F5)', onclick: () => commands.stop() },
    h('span', { class: 'btn-icon', html: icons.stop }), 'Parar');
  el.reloadBtn = h('button', { type: 'button', class: 'btn small', title: 'Recarregar (Ctrl+Shift+F5)', onclick: () => commands.reload() },
    h('span', { class: 'btn-icon', html: icons.reload }), 'Recarregar');

  el.actionSelect = h('select', { class: 'input', onchange: () => updateActionHint() });
  el.actionHint = h('div', { class: 'muted small' });
  el.actionArgs = h('textarea', {
    class: 'input mono',
    rows: 3,
    spellcheck: false,
    placeholder: '{"chave": "valor"}  (opcional)',
    value: storageGet('mb.actionArgs', ''),
    oninput: () => storageSet('mb.actionArgs', el.actionArgs.value),
  });
  el.actionBtn = h('button', { type: 'button', class: 'btn small primary', onclick: runAction },
    h('span', { class: 'btn-icon', html: icons.action }), 'Executar ação');
  el.actionResult = h('div', { class: 'muted small' });

  el.capFilter = h('input', { type: 'search', class: 'input small', placeholder: 'Filtrar…', oninput: () => renderCapabilities() });
  el.caps = h('div', { class: 'caps' });

  // Segundo plano: bridge supervisionado, projeto ativo (agente), jogos.
  el.rtBridge = h('div', { class: 'status-line' });
  el.rtBridgeMessage = h('div', { class: 'error-text small' });
  el.rtRestart = h('button', { type: 'button', class: 'btn small', text: 'Reiniciar o bridge', onclick: () => commands.restartBridge() });
  el.rtProject = h('div', { class: 'rt-project' });
  el.rtAgent = h('div', { class: 'muted small' });
  el.rtMakeActive = h('button', { type: 'button', class: 'btn small', text: 'Tornar o projeto aberto o ativo', onclick: () => commands.makeOpenProjectActive() });
  el.rtStart = h('button', { type: 'button', class: 'btn small', title: 'Rodar o projeto ativo agora (em segundo plano)', onclick: () => commands.startAgent() },
    h('span', { class: 'btn-icon', html: icons.run }), 'Executar');
  el.rtStop = h('button', { type: 'button', class: 'btn small', title: 'Parar o projeto ativo (até Executar de novo)', onclick: () => commands.stopAgent() },
    h('span', { class: 'btn-icon', html: icons.stop }), 'Parar');
  el.rtAutoRun = h('input', {
    type: 'checkbox',
    onchange: () => commands.updateSettings({ autoRunActiveProject: el.rtAutoRun.checked }),
  });
  el.rtGame = h('div', { class: 'muted small' });
  el.rtGames = h('button', { type: 'button', class: 'btn small', onclick: () => commands.openGames() },
    h('span', { class: 'btn-icon', html: icons.gamepad }), 'Jogos e mods…');
  el.rtAi = h('button', { type: 'button', class: 'btn small', title: 'Motor-llm, placas, modelos, perfis do projeto e teste', onclick: () => commands.openAi() },
    h('span', { class: 'btn-icon', html: icons.ai }), 'IA e modelos…');

  container.append(
    h('div', { class: 'side-header' }, h('span', { class: 'side-title-text', text: 'Sessão' })),
    h('div', { class: 'side-scroll' },
      section('Segundo plano',
        el.rtBridge,
        el.rtBridgeMessage,
        h('div', { class: 'row gap' }, el.rtRestart),
        el.rtProject,
        el.rtAgent,
        h('div', { class: 'row gap wrap' }, el.rtStart, el.rtStop, el.rtMakeActive),
        h('label', { class: 'check inline' }, el.rtAutoRun, h('span', { text: 'Rodar automaticamente quando um jogo conectar' })),
        el.rtGame,
        h('div', { class: 'row gap wrap' }, el.rtGames, el.rtAi)),
      section('Conexão com o bridge',
        h('div', { class: 'status-line' }, el.statusDot, el.statusText),
        el.address,
        el.error,
        h('div', { class: 'row gap' }, el.connectBtn, el.disconnectBtn)),
      section('Sessão do jogo',
        el.sessionSelect,
        el.sessionInfo),
      section('Execução do projeto',
        el.runState,
        el.runMessage,
        h('div', { class: 'row gap wrap' }, el.runBtn, el.stopBtn, el.reloadBtn)),
      section('Executar ação',
        el.actionSelect,
        el.actionHint,
        h('label', { class: 'field' }, h('span', { class: 'field-label', text: 'Argumentos (JSON)' }), el.actionArgs),
        h('div', { class: 'row gap' }, el.actionBtn),
        el.actionResult),
      section('Capacidades',
        el.capFilter,
        el.caps)));

  on('bridge', renderBridge);
  on('session', () => { renderBridge(); renderCapabilities(); });
  on('run', () => { renderRun(); renderRuntime(); });
  on('actions', renderActions);
  on('project', () => { renderRun(); renderRuntime(); refreshActions(); });
  on('runtime', renderRuntime);
  on('games', renderRuntime);
  on('settings', renderRuntime);

  renderBridge();
  renderRun();
  renderActions();
  renderCapabilities();
  renderRuntime();
}

// ---------------------------------------------------------------- segundo plano

const AGENT_TEXT = {
  idle: 'Iniciando…',
  waitingForBridge: 'Esperando o bridge.',
  waitingForGame: 'Esperando um jogo conectar.',
  running: 'Rodando em segundo plano',
  error: 'Com erro (tenta de novo sozinho; veja o Console).',
  paused: 'Pausado: o Studio está executando um projeto (F5). Volta ao parar (Shift+F5).',
  off: 'Parado.',
};

function renderRuntime() {
  const rt = state.runtime;
  if (!rt) {
    el.rtBridge.textContent = 'Iniciando…';
    return;
  }

  const ok = rt.bridgeState === 'running' || rt.bridgeState === 'attached';
  clear(el.rtBridge);
  el.rtBridge.append(
    h('span', { class: `status-dot ${ok ? 'connected' : rt.bridgeState === 'starting' ? 'connecting' : 'disconnected'}` }),
    h('span', { class: 'status-text', text: `Bridge: ${bridgeLabel(rt.bridgeState)}` }));
  el.rtBridge.title = rt.controlAddress || '';
  el.rtBridgeMessage.textContent = !ok && rt.bridgeMessage ? rt.bridgeMessage : '';
  el.rtRestart.hidden = ok || rt.bridgeState === 'starting';

  clear(el.rtProject);
  if (rt.activeProject) {
    el.rtProject.append(
      h('span', { class: 'muted small', text: 'Projeto ativo: ' }),
      h('strong', { text: rt.activeProjectName || basename(rt.activeProject), title: rt.activeProject }));
  } else {
    el.rtProject.append(h('span', { class: 'muted small', text: 'Nenhum projeto ativo: nada roda sozinho em segundo plano.' }));
  }

  const manualOnActive = rt.manualRun && rt.manualRunProject && rt.activeProject && samePath(rt.manualRunProject, rt.activeProject);
  let agentText = AGENT_TEXT[rt.agentState] || rt.agentState;
  if (rt.agentState === 'running' && rt.agentSessionId) agentText += ` na sessão ${rt.agentSessionId}.`;
  else if (rt.agentState === 'running') agentText += '.';
  if (rt.agentState === 'off' && rt.activeProject && !rt.autoRun) agentText = 'Parado (rodar automaticamente está desligado).';
  if (manualOnActive) agentText = 'Rodando pelo Studio (F5).';
  el.rtAgent.textContent = rt.activeProject ? agentText : '';
  el.rtAgent.hidden = !rt.activeProject;

  const agentActive = !['off', 'paused'].includes(rt.agentState);
  el.rtStart.hidden = !rt.activeProject;
  el.rtStop.hidden = !rt.activeProject;
  el.rtStart.disabled = agentActive || rt.manualRun;
  el.rtStop.disabled = !agentActive && !manualOnActive;
  el.rtMakeActive.hidden = !state.project || (rt.activeProject && samePath(rt.activeProject, state.project.directory));
  el.rtAutoRun.checked = rt.autoRun;

  const best = bestGame(state.games);
  el.rtGame.textContent = best && (best.state === 'connected' || best.state === 'scriptsRunning')
    ? best.summary
    : 'Nenhum jogo conectado.';
}

function section(title, ...children) {
  return h('section', { class: 'side-section' }, h('h3', { class: 'section-title', text: title }), ...children);
}

// ---------------------------------------------------------------- conexão

async function connect() {
  el.connectBtn.disabled = true;
  try {
    const status = await rpc.request('bridge/connect', { address: null });
    state.bridge = status;
    emit('bridge', status);
    if (status.state !== 'connected') {
      dialogs.toast(status.error ? `Sem conexão: ${status.error}` : 'Sem conexão com o bridge.', 'warning', 5000);
    }
  } catch (error) {
    dialogs.toast(errorMessage(error), 'error');
  } finally {
    el.connectBtn.disabled = false;
  }
}

async function disconnect() {
  try {
    const status = await rpc.request('bridge/disconnect');
    state.bridge = status;
    emit('bridge', status);
  } catch (error) {
    dialogs.toast(errorMessage(error), 'error');
  }
}

async function selectSession(id) {
  try {
    const details = await rpc.request('session/select', { id: id || null });
    state.session = details;
    emit('session', details);
  } catch (error) {
    dialogs.toast(errorMessage(error), 'error');
    renderBridge();
  }
}

const STATE_LABEL = {
  connected: 'Conectado',
  connecting: 'Conectando…',
  disconnected: 'Desconectado',
};

function renderBridge() {
  const b = state.bridge || {};
  const connected = b.state === 'connected';
  el.statusDot.className = `status-dot ${b.state || 'disconnected'}`;
  el.statusText.textContent = STATE_LABEL[b.state] || 'Desconectado';
  if (!connected && b.autoRetry) {
    el.statusText.textContent += ' — tentando de novo a cada 5 s';
  }

  el.address.textContent = b.address ? `Endereço: ${b.address}` : '';
  el.error.textContent = !connected && b.error ? b.error : '';
  clear(el.connectBtn);
  el.connectBtn.appendChild(h('span', { class: 'btn-icon', html: icons.plug }));
  el.connectBtn.appendChild(document.createTextNode(connected ? 'Reconectar' : 'Conectar / tentar de novo'));
  el.connectBtn.disabled = b.state === 'connecting';
  el.disconnectBtn.hidden = !connected && !b.autoRetry;

  clear(el.sessionSelect);
  const sessions = b.sessions || [];
  el.sessionSelect.appendChild(h('option', { value: '', text: sessions.length ? '(escolha uma sessão)' : connected ? '(nenhuma sessão: abra um mundo no jogo)' : '(sem conexão)' }));
  for (const s of sessions) {
    el.sessionSelect.appendChild(h('option', { value: s.id, text: `${s.id} — ${s.game} ${s.gameVersion}` }));
  }

  el.sessionSelect.value = (state.session && state.session.id) || b.selectedSession || '';
  el.sessionSelect.disabled = !connected || !sessions.length;
  const session = state.session;
  if (session) {
    const since = sessions.find((s) => s.id === session.id);
    el.sessionInfo.textContent = `${session.game} ${session.gameVersion} · ${session.capabilities.length} capacidade(s)`
      + (since && since.connectedAtMs ? ` · conectada às ${formatTime(since.connectedAtMs).slice(0, 8)}` : '');
  } else {
    el.sessionInfo.textContent = connected ? 'Nenhuma sessão escolhida.' : '';
  }
}

function renderCapabilities() {
  clear(el.caps);
  const session = state.session;
  if (!session) {
    el.caps.appendChild(h('div', { class: 'muted small', text: 'Conecte e escolha uma sessão para ver as capacidades.' }));
    return;
  }

  const filter = el.capFilter.value.trim().toLowerCase();
  const caps = (session.capabilities || []).filter((c) => !filter || c.name.toLowerCase().includes(filter));
  for (const c of caps) {
    el.caps.appendChild(h('div', { class: 'cap', title: c.params || '' },
      h('span', { class: 'cap-name mono', text: c.name }),
      h('span', { class: 'cap-version muted', text: `v${c.version}` }),
      c.params ? h('div', { class: 'cap-params muted small mono', text: c.params }) : null));
  }

  if (!caps.length) {
    el.caps.appendChild(h('div', { class: 'muted small', text: 'Nenhuma capacidade.' }));
  }
}

// ---------------------------------------------------------------- execução

const RUN_LABEL = {
  stopped: 'Parado',
  starting: 'Iniciando…',
  running: 'Em execução',
  stopping: 'Parando…',
};

function renderRun() {
  const r = state.run || {};
  const running = r.state === 'running';
  const busy = r.state === 'starting' || r.state === 'stopping';
  clear(el.runState);
  // append() converte null em texto "null": só os itens que existem.
  el.runState.append(...[
    h('span', { class: `run-dot ${r.state || 'stopped'}` }),
    h('span', { text: RUN_LABEL[r.state] || 'Parado' }),
    running && r.version ? h('span', { class: 'muted', text: ` · versão ${r.version}` }) : null,
    running && r.sessionId ? h('span', { class: 'muted', text: ` · ${r.sessionId}` }) : null,
  ].filter(Boolean));
  el.runMessage.textContent = r.message || (state.project ? '' : 'Abra um projeto para executar.');
  el.runBtn.disabled = running || busy || !state.project;
  el.stopBtn.disabled = !running || busy;
  el.reloadBtn.disabled = !running || busy;
  el.actionBtn.disabled = !running || actionRunning;
}

// ---------------------------------------------------------------- ações

export async function refreshActions() {
  try {
    const result = await rpc.request('run/actions');
    state.actions = result || { running: false, actions: [] };
  } catch {
    state.actions = { running: false, actions: [] };
  }

  emit('actions', state.actions);
}

function renderActions() {
  const { actions } = state.actions || { actions: [] };
  const previous = el.actionSelect.value || storageGet('mb.lastAction', '');
  clear(el.actionSelect);
  if (!actions || !actions.length) {
    el.actionSelect.appendChild(h('option', { value: '', text: state.run && state.run.state === 'running' ? '(o projeto não tem ações)' : '(execute o projeto para listar as ações)' }));
  } else {
    for (const a of actions) {
      el.actionSelect.appendChild(h('option', { value: a.name, text: `${a.name}  (${a.kind === 'sync' ? 'síncrona' : 'assíncrona'})` }));
    }
  }

  if (actions && actions.some((a) => a.name === previous)) {
    el.actionSelect.value = previous;
  }

  el.actionSelect.disabled = !actions || !actions.length;
  updateActionHint();
  renderRun();
}

function updateActionHint() {
  const { actions } = state.actions || { actions: [] };
  const action = (actions || []).find((a) => a.name === el.actionSelect.value);
  el.actionHint.textContent = action ? (action.description || action.typeName || '') : '';
}

async function runAction() {
  const name = el.actionSelect.value;
  if (!name) {
    dialogs.toast('Escolha uma ação.', 'warning');
    return;
  }

  const args = el.actionArgs.value.trim();
  if (args) {
    try {
      const parsed = JSON.parse(args);
      if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) throw new Error('precisa ser um objeto');
    } catch (error) {
      el.actionResult.textContent = `Argumentos inválidos (${error.message}). Exemplo: {"vezes": 2}`;
      el.actionResult.className = 'error-text small';
      return;
    }
  }

  storageSet('mb.lastAction', name);
  actionRunning = true;
  renderRun();
  el.actionResult.className = 'muted small';
  el.actionResult.textContent = `Executando '${name}'…`;
  try {
    const result = await rpc.request('run/action', { name, args: args || null });
    el.actionResult.textContent = `'${name}' concluída em ${result.elapsedMs} ms.`;
  } catch (error) {
    el.actionResult.className = 'error-text small';
    el.actionResult.textContent = errorMessage(error);
    panels.showPanel('console');
  } finally {
    actionRunning = false;
    renderRun();
  }
}
