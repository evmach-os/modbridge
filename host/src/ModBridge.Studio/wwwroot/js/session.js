// Painel Execução (direita): o jogo, o projeto ativo, "Executar ação" e, em Avançado, o bridge e as capacidades. Começa fechado; o que a
// pessoa escolher fica lembrado (mb.sidePanel). Sozinho, só abre quando há mais de um jogo conectado e falta escolher um.

import * as rpc from './rpc.js';
import { state, on, emit } from './state.js';
import { icons } from './icons.js';
import { h, clear, errorMessage, storageGet, storageSet, formatTime, basename, samePath } from './util.js';
import * as dialogs from './dialogs.js';
import * as panels from './panels.js';
import * as commands from './commands.js';
import { bridgeLabel } from './games.js';
import { sidePanelOpens } from './ai-choice.js';

let el = {};
let actionRunning = false;
const PANEL_KEY = 'mb.sidePanel';
let panelOpen = false;

function showSidePanel(open) {
  panelOpen = open;
  document.getElementById('workbench').classList.toggle('no-session', !open);
  emit('sidePanel', open);
}

/** Abre ou fecha a pedido da pessoa: fica lembrado. */
export function toggleSidePanel(open = !panelOpen) {
  storageSet(PANEL_KEY, open ? 'open' : 'closed');
  showSidePanel(open);
}

function autoOpen() {
  const sessions = ((state.bridge && state.bridge.sessions) || []).length;
  if (!panelOpen && sidePanelOpens(storageGet(PANEL_KEY, null), { sessions, selected: !!state.session })) showSidePanel(true);
}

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

  container.append(
    h('div', { class: 'side-header' },
      h('span', { class: 'side-title-text', text: 'Execução' }),
      h('button', { type: 'button', class: 'icon-btn', title: 'Fechar o painel', html: icons.close, onclick: () => toggleSidePanel(false) })),
    h('div', { class: 'side-scroll' },
      section('Jogo',
        el.sessionSelect,
        el.sessionInfo,
        el.rtBridgeMessage,
        h('div', { class: 'row gap' }, el.rtRestart)),
      section('Projeto aberto',
        el.runState,
        el.runMessage),
      section('Projeto ativo (roda sozinho)',
        el.rtProject,
        el.rtAgent,
        h('div', { class: 'row gap wrap' }, el.rtStart, el.rtStop, el.rtMakeActive),
        h('label', { class: 'check inline' }, el.rtAutoRun, h('span', { text: 'Rodar quando um jogo conectar' }))),
      section('Executar ação',
        el.actionSelect,
        el.actionHint,
        h('label', { class: 'field' }, h('span', { class: 'field-label', text: 'Argumentos (JSON)' }), el.actionArgs),
        h('div', { class: 'row gap' }, el.actionBtn),
        el.actionResult),
      h('details', { class: 'side-section more' }, h('summary', { text: 'Avançado: bridge e capacidades' }),
        el.rtBridge,
        h('div', { class: 'status-line' }, el.statusDot, el.statusText),
        el.address,
        el.error,
        h('div', { class: 'row gap wrap' }, el.connectBtn, el.disconnectBtn),
        el.capFilter,
        el.caps)));

  on('bridge', renderBridge);
  on('session', () => { renderBridge(); renderCapabilities(); });
  on('run', () => { renderRun(); renderRuntime(); });
  on('actions', renderActions);
  on('project', () => { renderRun(); renderRuntime(); refreshActions(); });
  on('runtime', renderRuntime);
  on('settings', renderRuntime);

  on('bridge', autoOpen);
  on('session', autoOpen);
  showSidePanel(storageGet(PANEL_KEY, null) === 'open');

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
  el.connectBtn.appendChild(document.createTextNode(connected ? 'Reconectar' : 'Conectar'));
  el.connectBtn.disabled = b.state === 'connecting';
  el.disconnectBtn.hidden = !connected && !b.autoRetry;

  clear(el.sessionSelect);
  const sessions = b.sessions || [];
  el.sessionSelect.appendChild(h('option', { value: '', text: sessions.length ? '(escolha um jogo)' : connected ? '(nenhum: abra um mundo no jogo)' : '(sem conexão)' }));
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
    el.sessionInfo.textContent = connected ? '' : '';
  }
}

function renderCapabilities() {
  clear(el.caps);
  const session = state.session;
  if (!session) {
    el.caps.appendChild(h('div', { class: 'muted small', text: 'Escolha um jogo para ver o que ele sabe fazer.' }));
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
  clear(el.runState);
  // append() converte null em texto "null": só os itens que existem.
  el.runState.append(...[
    h('span', { class: `run-dot ${r.state || 'stopped'}` }),
    h('span', { text: RUN_LABEL[r.state] || 'Parado' }),
    running && r.version ? h('span', { class: 'muted', text: ` · versão ${r.version}` }) : null,
    running && r.sessionId ? h('span', { class: 'muted', text: ` · ${r.sessionId}` }) : null,
  ].filter(Boolean));
  el.runMessage.textContent = r.message || (state.project ? '' : 'Nenhum projeto aberto.');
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
