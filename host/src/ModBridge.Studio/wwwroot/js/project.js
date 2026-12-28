// Operações de projeto e arquivo: novo/abrir/fechar projeto, recentes, exemplos, novo arquivo por tipo,
// renomear/excluir, mudanças feitas fora do Studio.

import * as rpc from './rpc.js';
import { state, emit } from './state.js';
import { basename, dirname, errorMessage, extname, samePath, debounce } from './util.js';
import * as editor from './editor.js';
import * as dialogs from './dialogs.js';
import * as panels from './panels.js';
import { showEditor } from './pages.js';
import { askReplacement } from './state-transfer.js';
import * as natives from './natives.js';

function setProject(info) {
  state.project = info || null;
  emit('project', state.project);
}

function rememberRecent(directory) {
  const list = (state.settings.recentProjects || []).filter((p) => !samePath(p, directory));
  list.unshift(directory);
  state.settings = { ...state.settings, recentProjects: list.slice(0, 12) };
  emit('settings', state.settings);
}

const CODE_FILE = /\.(cs|lua|ts|js)$/i;

/** Aplica um projeto recém-aberto pelo .NET (abas antigas já fechadas). */
export async function applyProject(info, { openDefault = true } = {}) {
  setProject(info);
  if (!info) return;
  rememberRecent(info.directory);
  panels.clearLanguageDiagnostics();
  editor.refreshProjectDiagnostics();
  if (openDefault && !editor.getTabs().length) {
    const files = info.files || [];
    const first = files.find((f) => f.group === 'main' && CODE_FILE.test(f.name))
      || files.find((f) => CODE_FILE.test(f.name))
      || files.find((f) => /^(leiame|readme)\.md$/i.test(f.name));
    if (first) await editor.openFile(first.path, { preserveFocus: true });
  }
}

/** Abre o mod criado em "Criar mod". Não pergunta do projeto ativo: um mod ainda não testado não roda em segundo plano. */
export function openCreatedMod(open) {
  return switchProject(open, 'O projeto atual será fechado para abrir o mod.', { askActive: false });
}

async function switchProject(open, reason, { askActive = true } = {}) {
  if (!(await editor.confirmDiscardAll(reason))) return false;
  let info;
  try {
    info = await open();
  } catch (error) {
    await dialogs.errorDialog('Projeto', errorMessage(error));
    return false;
  }

  if (!info) return false;
  editor.closeAllTabs({ skipDocClose: true });
  await applyProject(info);
  emit('projectOpened', info); // "Abrir com IA" sozinho (open-with-ai.js), sem esperar
  if (askActive) await askActiveProject(info);
  return true;
}

// ---------------------------------------------------------------- projeto ativo (segundo plano)

/** Define o projeto ativo (pasta; null = nenhum). Devolve true se deu certo. */
export async function setActiveProject(directory) {
  try {
    const status = await rpc.request('app/setActiveProject', { directory: directory || null });
    state.runtime = status;
    emit('runtime', status);
    state.settings = { ...state.settings, activeProject: status.activeProject || '' };
    emit('settings', state.settings);
    dialogs.toast(status.activeProject
      ? `Projeto ativo: ${status.activeProjectName || basename(status.activeProject)}.`
      : 'Nenhum projeto ativo.', 'success');
    return true;
  } catch (error) {
    await dialogs.errorDialog('Projeto ativo', errorMessage(error));
    return false;
  }
}

/** Abriu um projeto diferente do ativo: pergunta se ele passa a ser o projeto ativo. */
export async function askActiveProject(info) {
  const rt = state.runtime;
  if (!info || !rt || (rt.activeProject && samePath(rt.activeProject, info.directory))) return;
  if (rt.activeProject) {
    // Já existe um: avisa sem interromper. Some sozinho = continua o de antes.
    dialogs.toast(`O projeto ativo continua "${rt.activeProjectName || basename(rt.activeProject)}".`, 'info', 12000, [
      { label: `Trocar por "${info.name}"`, onClick: () => setActiveProject(info.directory) },
    ]);
    return;
  }

  const choice = await dialogs.choiceDialog({
    title: 'Projeto ativo',
    message: `Tornar "${info.name}" o projeto ativo?`,
    detail: 'O projeto ativo roda sozinho em segundo plano quando um jogo conecta, mesmo com o Studio fechado na bandeja'
      + (rt.autoRun ? '.' : ' (hoje isso está desligado nas Configurações).'),
    buttons: [
      { label: 'Tornar ativo', value: 'yes', primary: true },
      { label: 'Agora não', value: 'no' },
    ],
  });
  if (choice === 'yes') await setActiveProject(info.directory);
}

export async function newProject() {
  const options = await dialogs.newProjectDialog();
  if (!options) return;
  const ok = await switchProject(() => rpc.request('project/create', options), 'O projeto atual será fechado.');
  if (!ok) return;
  showEditor();
  dialogs.toast(`Projeto "${options.name}" criado.`, 'success');
}

export async function openProjectDialog() {
  const recent = (state.settings.recentProjects || [])[0];
  let folder;
  try {
    folder = await rpc.request('dialog/pickFolder', {
      title: 'Abrir projeto ModBridge (pasta com modbridge.project.json)',
      initialDirectory: recent ? dirname(recent) : null,
    });
  } catch (error) {
    dialogs.toast(errorMessage(error), 'error');
    return;
  }

  if (folder && await openProject(folder)) showEditor();
}

export async function openProject(directory, { silent = false } = {}) {
  if (state.project && samePath(state.project.directory, directory)) return true;
  if (silent) {
    try {
      const info = await rpc.request('project/open', { directory });
      editor.closeAllTabs({ skipDocClose: true });
      await applyProject(info);
      emit('projectOpened', info);
      return true;
    } catch (error) {
      panels.log('warning', 'studio', `Não foi possível reabrir o último projeto (${directory}): ${errorMessage(error)}`);
      return false;
    }
  }

  return switchProject(() => rpc.request('project/open', { directory }), 'O projeto atual será fechado.');
}

export async function closeProject() {
  if (!state.project) return;
  if (!(await editor.confirmDiscardAll('O projeto será fechado.'))) return;
  editor.closeAllTabs();
  try {
    await rpc.request('project/close');
  } catch (error) {
    dialogs.toast(errorMessage(error), 'error');
  }

  setProject(null);
  panels.clearLanguageDiagnostics();
}

export async function removeRecent(directory) {
  try {
    const settings = await rpc.request('settings/removeRecent', { directory });
    state.settings = settings;
    emit('settings', settings);
  } catch (error) {
    dialogs.toast(errorMessage(error), 'error');
  }
}

export async function refreshProject() {
  try {
    setProject(await rpc.request('project/info'));
  } catch (error) {
    dialogs.toast(errorMessage(error), 'error');
  }
}

// ---------------------------------------------------------------- exemplos

/** Abre um exemplo: uma cópia numa pasta nova ou, com um projeto aberto, no lugar dele. O original nunca muda. */
export async function useExample(id, name) {
  const p = state.project;
  if (p) {
    const where = await dialogs.choiceDialog({
      title: `Abrir uma cópia de "${name}"`,
      message: 'Onde a cópia deve ficar?',
      detail: `Numa pasta nova, "${p.name}" continua como está. No lugar dele, o projeto de hoje fica guardado inteiro numa pasta ao lado.`,
      buttons: [
        { label: 'Numa pasta nova', value: 'copy', primary: true },
        { label: 'No lugar do atual', value: 'replace' },
        { label: 'Cancelar', value: null },
      ],
    });
    if (!where) return;
    if (where === 'replace') {
      if (await replaceProject('examples/replace', id, name)) showEditor();
      return;
    }
  }

  let target;
  try {
    target = await rpc.request('dialog/pickFolder', {
      title: `Onde salvar a cópia de "${name}"?`,
      initialDirectory: (state.settings.recentProjects || [])[0] ? dirname(state.settings.recentProjects[0]) : null,
    });
  } catch (error) {
    dialogs.toast(errorMessage(error), 'error');
    return;
  }

  if (!target) return;
  const ok = await switchProject(
    () => rpc.request('examples/copy', { id, targetDirectory: target }),
    'O projeto atual será fechado para abrir a cópia do exemplo.');
  if (ok && state.project) {
    showEditor();
    dialogs.toast(`Cópia do exemplo aberta em ${state.project.directory}`, 'success', 5000);
  }
}

/**
 * "Substituir o atual…": troca o conteúdo do projeto aberto por um nativo (natives/replace) ou exemplo (examples/replace).
 * O .NET guarda antes o projeto inteiro numa pasta ao lado. Devolve true se trocou.
 */
export async function replaceProject(method, id, title) {
  const p = state.project;
  if (!p) return false;
  let take;
  try {
    take = await askReplacement(p.name, title, await rpc.request('state/summary'));
  } catch (error) {
    await dialogs.errorDialog('Substituir o projeto', errorMessage(error));
    return false;
  }

  if (!take) return false;
  if (!(await editor.confirmDiscardAll('O projeto será substituído.'))) return false;
  let result;
  try {
    result = await rpc.request(method, { id, ...take });
  } catch (error) {
    await dialogs.errorDialog('Substituir o projeto', errorMessage(error));
    await refreshProject();
    return false;
  }

  editor.closeAllTabs({ skipDocClose: true });
  await applyProject(result.project);
  const memory = result.stateBrought
    ? ' O que você escolheu veio junto.'
    : result.stateLeftBehind ? ' A memória antiga ficou só na cópia.' : '';
  dialogs.toast(`"${p.name}" agora é "${title}".${memory} O anterior está em ${result.backupDirectory}`, 'success', 12000);
  return true;
}

// ---------------------------------------------------------------- arquivos

export async function newFile(preset = {}) {
  if (!state.project) {
    dialogs.toast('Abra ou crie um projeto primeiro.', 'warning');
    return;
  }

  // Projeto que usa um nativo: o código é do nativo (só leitura); para criar arquivos, ele precisa virar seu.
  if (state.project.native) {
    const owned = await natives.askToOwn({
      reason: 'Para criar arquivos, o projeto precisa ser seu: Sim copia o código e a memória/estado do nativo e reabre o projeto editável. Não: continua só leitura.',
    });
    if (!owned) return;
  }

  const choice = await dialogs.newFileDialog(preset);
  if (!choice) return;
  let result;
  try {
    result = await rpc.request('fs/newFile', choice);
  } catch (error) {
    await dialogs.errorDialog('Novo arquivo', errorMessage(error));
    return;
  }

  await refreshProject();
  await editor.openFile(result.path);
  editor.scheduleProjectDiagnostics();
  editor.refreshSemanticTokens();
}

export async function renameFile(path) {
  const name = basename(path);
  const ext = extname(name);
  const newName = await dialogs.promptDialog({
    title: 'Renomear',
    label: 'Novo nome',
    value: name,
    okLabel: 'Renomear',
    selectUntil: ext ? name.length - ext.length : name.length,
    validate: (value) => {
      if (!value) return 'Informe um nome.';
      if (/[<>:"/\\|?*]/.test(value)) return 'O nome não pode ter < > : " / \\ | ? *';
      return null;
    },
  });
  if (!newName || newName === name) return;

  let result;
  try {
    result = await rpc.request('fs/rename', { path, newName });
  } catch (error) {
    await dialogs.errorDialog('Renomear', errorMessage(error));
    return;
  }

  editor.onFileRenamed(path, result.path);
  if (ext === '.cs') {
    panels.log('info', 'studio', `${name} → ${basename(result.path)}. Lembre: renomear o arquivo não renomeia a classe.`);
  }

  await refreshProject();
  editor.scheduleProjectDiagnostics();
}

export async function deleteFile(path) {
  const name = basename(path);
  const ok = await dialogs.confirmDialog({
    title: 'Excluir arquivo',
    message: `Excluir ${name}? Esta ação não pode ser desfeita.`,
    okLabel: 'Excluir',
    danger: true,
  });
  if (!ok) return;

  try {
    await rpc.request('fs/delete', { path });
  } catch (error) {
    await dialogs.errorDialog('Excluir', errorMessage(error));
    return;
  }

  editor.onFileDeleted(path);
  await refreshProject();
  editor.scheduleProjectDiagnostics();
  editor.refreshSemanticTokens();
}

// ---------------------------------------------------------------- mudanças externas

const refreshAfterExternal = debounce(async () => {
  await refreshProject();
  editor.scheduleProjectDiagnostics();
}, 250);

/** Notificação project/changed: arquivos mudaram fora do Studio. */
export async function onExternalChanges(change) {
  if (!state.project || !change) return;
  await editor.onExternalChanges(change.paths || []);
  refreshAfterExternal();
}
