// Comandos do Studio (barra de ferramentas, atalhos, painéis).

import * as rpc from './rpc.js';
import { state, emit } from './state.js';
import { errorMessage } from './util.js';
import * as editor from './editor.js';
import * as dialogs from './dialogs.js';
import * as panels from './panels.js';
import * as project from './project.js';
import { go, showEditor } from './pages.js';
import { withConsent } from './mod-safety.js';

let runBusy = false;

function setRun(runState) {
  if (runState) {
    state.run = runState;
    emit('run', runState);
  }
}

/** Executar (F5): salva tudo e inicia o ProjectHost na sessão escolhida. */
export async function run() {
  if (runBusy) return;
  if (!state.project) {
    dialogs.toast('Abra um projeto para executar.', 'warning');
    return;
  }

  if (state.run && state.run.state === 'running') {
    dialogs.toast('O projeto já está em execução. Salvar um arquivo recarrega; Ctrl+Shift+F5 força a recarga.', 'info');
    return;
  }

  runBusy = true;
  try {
    if (!(await editor.saveAll())) return;
    showEditor();
    panels.showPanel('console');
    // Um executor por vez: o .NET pausa o projeto ativo em segundo plano antes de executar aqui.
    const rt = state.runtime;
    const agentWasActive = !!rt && !['off', 'paused'].includes(rt.agentState);
    // Um mod feito em "Criar mod" que mexe no computador pede o aceite antes (mod-safety.js).
    const started = await withConsent(() => rpc.request('run/start'));
    if (!started) return;
    setRun(started);
    if (agentWasActive) {
      dialogs.toast('O projeto ativo em segundo plano foi pausado durante esta execução (volta ao parar com Shift+F5).', 'info', 6000);
    }
  } catch (error) {
    panels.log('error', 'studio', errorMessage(error));
    dialogs.toast(errorMessage(error), 'error', 6000);
  } finally {
    runBusy = false;
  }
}

/** Parar (Shift+F5). */
export async function stop() {
  if (!state.run || state.run.state === 'stopped') return;
  try {
    setRun(await rpc.request('run/stop'));
  } catch (error) {
    dialogs.toast(errorMessage(error), 'error');
  }
}

/** Recarregar (Ctrl+Shift+F5): salva tudo e recompila agora. */
export async function reload() {
  if (!state.run || state.run.state !== 'running') {
    dialogs.toast('O projeto não está em execução (F5 para executar).', 'info');
    return;
  }

  try {
    if (!(await editor.saveAll())) return;
    await rpc.request('run/reload');
  } catch (error) {
    panels.log('error', 'studio', errorMessage(error));
    dialogs.toast(errorMessage(error), 'error');
  }
}

export function save() {
  return editor.saveActive();
}

export function saveAll() {
  return editor.saveAll();
}

export function format() {
  return editor.formatActive();
}

export function newFile() {
  return project.newFile();
}

export function newProject() {
  return project.newProject();
}

export function openProject() {
  return project.openProjectDialog();
}

export function openExamples() {
  return go('exemplos');
}

/** Tela "Projetos prontos" (os nativos, que vêm com o app). */
export function openNatives() {
  return go('prontos');
}

/** Painel "Opções" do projeto (opções sem código do nativo ou do manifesto). */
export function openOptions() {
  if (!state.project) {
    dialogs.toast('Abra um projeto primeiro.', 'warning');
    return null;
  }

  return go('opcoes');
}

export function closeTab() {
  return editor.closeActiveTab();
}

/** Voltar (Ctrl+- / Alt+← / botão "voltar" do mouse): posição anterior do histórico de navegação. */
export function navigateBack() {
  return editor.navigateBack();
}

/** Avançar (Ctrl+Shift+- / Alt+→ / botão "avançar" do mouse). */
export function navigateForward() {
  return editor.navigateForward();
}

/** Altera configurações no .NET (persistidas em studio.json) e aplica. */
export async function updateSettings(patch) {
  try {
    const settings = await rpc.request('settings/update', patch);
    state.settings = settings;
    applyThemeAttribute(settings.theme);
    emit('settings', settings);
    return settings;
  } catch (error) {
    await dialogs.errorDialog('Configurações', errorMessage(error));
    return null;
  }
}

/** O tema de fato: "system" segue o Windows. */
export function resolveTheme(theme) {
  if (theme === 'system') return matchMedia('(prefers-color-scheme: light)').matches ? 'light' : 'dark';
  return theme === 'light' ? 'light' : 'dark';
}

export function applyThemeAttribute(theme) {
  document.documentElement.dataset.theme = resolveTheme(theme);
}

export async function toggleAutocomplete() {
  const enabled = !state.settings.completionEnabled;
  const settings = await updateSettings({ completionEnabled: enabled });
  if (settings) {
    dialogs.toast(settings.completionEnabled ? 'Autocomplete ligado.' : 'Autocomplete desligado (nada roda em segundo plano).', 'info');
  }
}

export function toggleTheme() {
  return updateSettings({ theme: resolveTheme(state.settings.theme) === 'light' ? 'dark' : 'light' });
}

/** Tela Ajustes (`options.focus`: campo a destacar, ex.: 'autoOpenAi'). */
export function openSettings(options = {}) {
  return go(options.focus === 'autoOpenAi' ? 'ajustes-editor' : 'ajustes', options);
}

/** Os atalhos do ModBridge e do ModBridge Studio na área de trabalho. */
export async function createShortcuts() {
  try {
    const result = await rpc.request('app/shortcuts');
    dialogs.toast(result.message, result.success ? 'success' : 'error');
  } catch (error) {
    dialogs.toast(errorMessage(error), 'error');
  }
}

/** Troca entre jogar (leve) e criar (Studio): o .NET reabre a janela no outro modo. */
export async function switchMode(mode) {
  if (editor.dirtyTabs().length && !(await editor.confirmDiscardAll('A janela vai trocar de modo.'))) return;
  try {
    await rpc.request('app/setMode', { mode });
  } catch (error) {
    dialogs.toast(errorMessage(error), 'error');
  }
}

// ---------------------------------------------------------------- segundo plano (bridge, projeto ativo, jogos)

function setRuntime(status) {
  if (status) {
    state.runtime = status;
    emit('runtime', status);
  }
}

/** Tela Jogar: jogos, mods e como abrir cada um. */
export function openGames() {
  return go('jogar');
}

/** Tela IA: ligar, escolher a padrão, testar, online e modelos. */
export function openAi() {
  return go('ia');
}

/** Tela Áudio (microfone e som do jogo para a IA). */
export function openAudio() {
  return go('audio');
}

/** Tela "Jogar com amigos" (sala de co-op). */
export function openCoop() {
  return go('amigos');
}

/** Diagnóstico com 1 clique. */
export function openDiagnostics() {
  return go('diagnostico');
}

/** Painel IA (chamadas e cérebros). */
export function showAiPanel() {
  showEditor();
  panels.showPanel('ai');
}

// ---------------------------------------------------------------- dados do personagem (memória e aprendizado)

/** Memória do projeto aberto (barra, explorador). */
export function showMemory() {
  go('memoria');
}

/** Botão Aprendizado (barra, explorador): painel Aprendizado (reflexos), com o painel de baixo à vista. */
export function showLearning() {
  panels.showLearning();
}

const DATA_TARGET_LABEL = { memory: 'memória gravada', learning: 'aprendizado gravado' };

/**
 * Abre no Explorer do Windows a pasta de dados do projeto aberto (project/openDataFolder): <projeto>/.state ou, num
 * projeto que usa um nativo, <ModBridgeHome>/nativos/<id>/.state. target: 'state' (padrão), 'memory' ou 'learning'.
 */
export async function openDataFolder(target = 'state') {
  if (!state.project) {
    dialogs.toast('Abra um projeto primeiro: a pasta de dados é a do projeto aberto.', 'warning');
    return null;
  }

  try {
    const result = await rpc.request('project/openDataFolder', { target });
    if (result && !result.found) {
      const what = DATA_TARGET_LABEL[target] || 'nada gravado';
      dialogs.toast(`Ainda não há ${what}: abri a pasta de dados${result.created ? ' (criada agora, vazia)' : ''}. Rode o projeto (F5) para começar; o que ele guarda fica lá.`, 'info', 7000);
    } else if (result && result.created) {
      dialogs.toast('Pasta de dados criada (vazia): o projeto grava nela quando roda (F5).', 'info', 6000);
    }

    return result;
  } catch (error) {
    dialogs.toast(errorMessage(error), 'error', 6000);
    return null;
  }
}

/** Projeto aberto no Studio passa a ser o projeto ativo. */
export function makeOpenProjectActive() {
  if (!state.project) {
    dialogs.toast('Abra um projeto primeiro.', 'warning');
    return Promise.resolve(false);
  }

  return project.setActiveProject(state.project.directory);
}

export function clearActiveProject() {
  return project.setActiveProject(null);
}

/** Executar o projeto ativo em segundo plano agora (mesmo com "rodar automaticamente" desligado). */
export async function startAgent() {
  try {
    setRuntime(await rpc.request('agent/start'));
  } catch (error) {
    dialogs.toast(errorMessage(error), 'warning', 6000);
  }
}

/** Parar o projeto ativo (até Executar de novo). */
export async function stopAgent() {
  try {
    setRuntime(await rpc.request('agent/stop'));
  } catch (error) {
    dialogs.toast(errorMessage(error), 'error');
  }
}

/** Reiniciar o bridge supervisionado (depois de falhar). */
export async function restartBridge() {
  try {
    setRuntime(await rpc.request('runtime/restartBridge'));
  } catch (error) {
    dialogs.toast(errorMessage(error), 'error', 6000);
  }
}

export function openDevTools() {
  if (!state.debug) return;
  rpc.request('app/openDevTools').catch(() => {});
}

/** O usuário fechou a janela com arquivos não salvos (notificação app/closeRequested). */
export async function onCloseRequested() {
  const dirty = editor.dirtyTabs();
  if (!dirty.length) {
    await rpc.request('app/close', { force: true });
    return;
  }

  const choice = await dialogs.choiceDialog({
    title: 'Sair do ModBridge Studio',
    message: `${dirty.length === 1 ? 'Há 1 arquivo' : `Há ${dirty.length} arquivos`} com alterações não salvas: ${dirty.map((t) => t.name).join(', ')}.`,
    detail: 'Salvar antes de sair?',
    buttons: [
      { label: 'Salvar tudo e sair', value: 'save', primary: true },
      { label: 'Sair sem salvar', value: 'discard', danger: true },
      { label: 'Cancelar', value: 'cancel' },
    ],
  });
  if (!choice || choice === 'cancel' || (choice === 'save' && !(await editor.saveAll()))) {
    rpc.notify('app/closeCancelled', { dirtyCount: editor.dirtyTabs().length });
    return;
  }

  await rpc.request('app/close', { force: true });
}
