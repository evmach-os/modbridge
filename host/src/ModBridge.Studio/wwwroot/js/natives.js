// Nativos (projetos prontos mantidos com o app) e opções sem código:
// - galeria "Nativos…" (como a de exemplos; os que exigem IA só com a IA ativa);
// - vincular um projeto VAZIO a um nativo (natives/link): o código do nativo roda da pasta do app, só leitura;
// - "Tornar este projeto seu?" (natives/fork) na primeira tecla numa aba do nativo: copia, reabre editável e aplica a tecla;
// - painel "Opções" (project/options, project/saveOptions): formulário pelos tipos string/int/double/bool/choice e
//   ai-model (a lista dos modelos do motor-llm, com "Padrão do ModBridge" e "Outro…" para digitar);
//   ai-voice (a padrão, um gênero ou uma das vozes salvas no motor-llm).

import * as rpc from './rpc.js';
import { state, on, emit } from './state.js';
import { h, clear, errorMessage, isInside, nativeTitle, relativeTo, samePath } from './util.js';
import { icons } from './icons.js';
import * as editor from './editor.js';
import * as dialogs from './dialogs.js';
import * as project from './project.js';
import { openAiDialog, defaultModelLabel, modelChoiceLabel, sameModel, isOnlineName, providerOf, providerLabel, ONLINE_NOTICE } from './ai.js';

const AI_REQUIRED_HINT = 'Precisa da IA local ativa (IA e modelos…)';

/** Silêncio depois de um "Não" no "Tornar este projeto seu?" (não pergunta de novo a cada tecla). */
const DECLINE_QUIET_MS = 30000;

let nativesCache = null;
let nativesLoading = null;
let forking = false;
let declinedUntil = 0;

// ---------------------------------------------------------------- catálogo

/** natives/list (guardado; refresh força). Erro = lista vazia (e aviso no console do navegador). */
export async function listNatives({ refresh = false } = {}) {
  if (nativesCache && !refresh) return nativesCache;
  if (!nativesLoading) {
    nativesLoading = rpc.request('natives/list')
      .then((list) => {
        nativesCache = Array.isArray(list) ? list : [];
        return nativesCache;
      })
      .catch((error) => {
        console.warn('natives/list', error);
        return [];
      })
      .finally(() => {
        nativesLoading = null;
      });
  }

  return nativesLoading;
}

/** IA local ativa: ligada e o motor-llm respondendo (a mesma regra que o .NET confere em natives/link). */
function isAiActive() {
  const s = state.ai;
  return !!(s && s.enabled && s.available);
}

/** O caminho é de um arquivo do nativo usado pelo projeto aberto (pasta do app, só leitura)? */
export function isNativePath(path) {
  const native = state.project && state.project.native;
  return !!(native && native.directory && isInside(native.directory, path));
}

// ---------------------------------------------------------------- galeria

/** Galeria "Nativos…": escolhe um nativo e o usa no projeto vazio aberto (ou num projeto novo). */
export async function openNatives() {
  const choice = await nativesDialog();
  if (!choice) return;
  if (choice.mode === 'new') {
    await useInNewProject(choice.id);
  } else if (choice.mode === 'replace') {
    const native = (await listNatives()).find((n) => samePath(n.id, choice.id));
    await project.replaceProject('natives/replace', choice.id, native ? nativeTitle(native, currentGame()) : choice.id);
  } else {
    await linkNative(choice.id);
  }
}

/** O projeto aberto pode usar um nativo agora (vazio ou já vinculado)? */
function canLinkHere() {
  const p = state.project;
  return !!(p && (p.isEmpty || p.native));
}

async function nativesDialog() {
  const list = await listNatives({ refresh: true });
  const grid = h('div', { class: 'examples-grid natives-grid' });
  const updaters = [];
  let resolveChoice = null;
  if (!list.length) {
    grid.appendChild(h('div', { class: 'empty', text: 'Nenhum nativo encontrado na pasta "nativos" do Studio. Recompile o ModBridge.Studio para copiá-los de host/nativos.' }));
  }

  const body = ({ close }) => {
    resolveChoice = close;
    for (const native of list) {
      const card = nativeCard(native, (choice) => resolveChoice(choice));
      updaters.push(card.update);
      grid.appendChild(card.el);
    }

    const p = state.project;
    const where = !p
      ? 'Sem projeto aberto: o Studio cria um projeto novo (vazio) e o liga ao nativo.'
      : canLinkHere()
        ? `O nativo passa a rodar no projeto aberto ("${p.name}").`
        : `O projeto aberto ("${p.name}") já tem código: crie um projeto novo com o nativo ou substitua o atual (o Studio guarda uma cópia dele antes).`;
    return h('div', null,
      h('p', { class: 'modal-detail', text: 'Nativos são projetos prontos que vêm com o ModBridge e se atualizam junto com ele. O projeto USA o nativo: o código fica só leitura (com o selo "nativo"); a memória e o estado ficam na pasta de dados do ModBridge. Ao começar a editar, o Studio oferece "Tornar este projeto seu" (copia tudo e ele deixa de atualizar sozinho). As opções sem código ficam no painel "Opções".' }),
      h('p', { class: 'modal-detail', text: where }),
      grid);
  };

  const off = on('ai', () => updaters.forEach((update) => update()));
  try {
    return await dialogs.modal({
      title: 'Nativos',
      body,
      width: 820,
      className: 'modal-large',
      buttons: [{ label: 'Fechar', value: null }],
    });
  } finally {
    off();
  }
}

const GAME_NAMES = { minecraft: 'no Minecraft', skyrim: 'no Skyrim', vrchat: 'no VRChat' };

/** Jogo da sessão conectada (id), ou nulo: escolhe o título por jogo dos nativos. */
function currentGame() {
  return state.session ? state.session.game : null;
}

function nativeCard(native, choose) {
  const p = state.project;
  const linkedHere = !!(p && p.native && samePath(p.native.id, native.id));
  const mode = canLinkHere() ? 'link' : 'new';
  const blocked = () => !!native.requiresAi && !isAiActive();
  const openBtn = h('button', {
    class: 'btn primary',
    type: 'button',
    text: linkedHere ? 'Em uso' : mode === 'link' ? 'Usar neste projeto' : 'Novo projeto com ele…',
    disabled: linkedHere,
    onclick: () => {
      if (!blocked() && !linkedHere) choose({ id: native.id, mode });
    },
  });
  // Projeto aberto com código: também dá para trocar o conteúdo dele pelo nativo (com cópia de segurança).
  const replaceBtn = p && mode === 'new' ? h('button', {
    class: 'btn',
    type: 'button',
    text: 'Substituir o atual…',
    title: `Troca o conteúdo de "${p.name}" por este nativo; o projeto como está fica guardado numa pasta ao lado`,
    onclick: () => {
      if (!blocked()) choose({ id: native.id, mode: 'replace' });
    },
  }) : null;
  const openWrap = h('span', { class: 'example-open' }, replaceBtn, openBtn);
  const hint = h('div', { class: 'example-ai-hint', attrs: { role: 'note' } },
    h('span', { text: 'Precisa da IA local ativa' }),
    h('button', { type: 'button', class: 'link-btn', text: 'IA e modelos…', onclick: () => openAiDialog() }));
  const facts = [`${native.fileCount ?? 0} arquivo(s) de código`];
  if (native.optionCount) facts.push(`${native.optionCount} opção(ões)`);
  // Nome próprio em outros jogos (native.titles): o cartão mostra o do jogo conectado e lista os que mudam.
  const shown = nativeTitle(native, currentGame());
  const others = Object.entries(native.titles || {}).filter(([, title]) => title !== shown);
  if (others.length) facts.push(others.map(([game, title]) => `${GAME_NAMES[game.toLowerCase()] || game}: ${title}`).join(' · '));

  const el = h('div', { class: 'example-card native-card' },
    h('div', { class: 'example-head' },
      h('span', { class: 'example-name', text: nativeTitle(native, currentGame()) }),
      h('span', { class: 'example-badges' },
        native.requiresAi ? h('span', { class: 'badge ai', text: 'IA', title: 'Usa a IA local (motor-llm)' }) : null,
        h('span', { class: 'badge native', text: 'nativo' }),
        native.version ? h('span', { class: 'badge', text: `v${native.version}` }) : null)),
    h('div', { class: 'example-id mono', text: native.id }),
    h('p', { class: 'example-summary', text: native.description || '' }),
    hint,
    h('div', { class: 'example-foot' }, h('span', { class: 'muted', text: facts.join(' · ') }), openWrap));

  function update() {
    const needsAi = blocked();
    openBtn.disabled = linkedHere || needsAi;
    if (replaceBtn) replaceBtn.disabled = needsAi;
    openWrap.title = needsAi ? AI_REQUIRED_HINT : '';
    hint.hidden = !needsAi;
    el.classList.toggle('needs-ai', needsAi);
  }

  update();
  return { el, update };
}

// ---------------------------------------------------------------- vincular

/** O projeto aberto (vazio, ou já vinculado a outro) passa a usar o nativo. Devolve o ProjectInfo ou null. */
export async function linkNative(id) {
  const p = state.project;
  if (!p) return useInNewProject(id);
  if (p.native && !samePath(p.native.id, id)) {
    const ok = await dialogs.confirmDialog({
      title: 'Trocar o nativo',
      message: `O projeto "${p.name}" usa o nativo "${nativeTitle(p.native, currentGame())}". Trocar pelo nativo "${id}"? (A memória de cada nativo continua guardada na pasta de dados do ModBridge.)`,
      okLabel: 'Trocar',
    });
    if (!ok) return null;
  }

  if (!(await editor.confirmDiscardAll('O projeto será reaberto usando o nativo.'))) return null;
  let info;
  try {
    info = await rpc.request('natives/link', { id });
  } catch (error) {
    await dialogs.errorDialog('Nativos', errorMessage(error));
    return null;
  }

  editor.closeAllTabs({ skipDocClose: true });
  await project.applyProject(info);
  const native = info.native || { title: id };
  dialogs.toast(
    `O projeto usa o nativo "${nativeTitle(native, currentGame())}": código só leitura, atualiza com o ModBridge.${info.optionCount ? ' Ajuste-o em "Opções".' : ''}`,
    'success',
    6000);
  return info;
}

/** Sem projeto (ou com um projeto que já tem código): cria um projeto novo (vazio) e o liga ao nativo. */
async function useInNewProject(id) {
  const native = (await listNatives()).find((n) => samePath(n.id, id));
  if (native && native.requiresAi && !isAiActive()) {
    await dialogs.errorDialog('Nativos', `O nativo "${nativeTitle(native, currentGame())}" usa a IA local: ela precisa estar ativa (IA ligada e motor-llm aberto, em "IA e modelos…").`);
    return null;
  }

  if (!(await editor.confirmDiscardAll('O projeto atual será fechado.'))) return null;
  const options = await dialogs.newProjectDialog();
  if (!options) return null;
  let info;
  try {
    info = await rpc.request('project/create', options);
  } catch (error) {
    await dialogs.errorDialog('Novo projeto', errorMessage(error));
    return null;
  }

  editor.closeAllTabs({ skipDocClose: true });
  await project.applyProject(info, { openDefault: false });
  const linked = await linkNative(id);
  if (linked) {
    emit('projectOpened', linked); // projeto novo: "Abrir com IA" sozinho (open-with-ai.js)
    await project.askActiveProject(linked);
  }

  return linked;
}

/** Deixa de usar o nativo (o projeto volta a ser vazio). */
export async function unlinkNative() {
  const p = state.project;
  if (!p || !p.native) return;
  const ok = await dialogs.confirmDialog({
    title: 'Deixar de usar o nativo',
    message: `O projeto "${p.name}" deixa de usar "${nativeTitle(p.native, currentGame())}" e volta a ficar vazio. A memória do nativo continua guardada na pasta de dados do ModBridge.`,
    okLabel: 'Deixar de usar',
    danger: true,
  });
  if (!ok || !(await editor.confirmDiscardAll('O projeto será reaberto.'))) return;
  let info;
  try {
    info = await rpc.request('natives/unlink');
  } catch (error) {
    await dialogs.errorDialog('Nativos', errorMessage(error));
    return;
  }

  editor.closeAllTabs({ skipDocClose: true });
  await project.applyProject(info);
}

/**
 * Lista "Usar um nativo" do projeto vazio (explorador/tela inicial): um botão por nativo (os que exigem IA desligados sem a
 * IA ativa). Preenche sozinho quando a lista chega.
 */
export function nativeChoices() {
  const box = h('div', { class: 'native-choices' }, h('span', { class: 'muted small', text: 'Carregando os nativos…' }));
  listNatives().then((list) => {
    clear(box);
    if (!list.length) {
      box.appendChild(h('span', { class: 'muted small', text: 'Nenhum nativo nesta instalação.' }));
      return;
    }

    for (const native of list) {
      const needsAi = !!native.requiresAi && !isAiActive();
      box.appendChild(h('button', {
        type: 'button',
        class: 'btn block native-choice',
        title: needsAi ? AI_REQUIRED_HINT : (native.description || native.id),
        disabled: needsAi,
        onclick: () => linkNative(native.id),
      },
      h('span', { class: 'row-icon', html: icons.native }),
      h('span', { class: 'native-choice-title', text: nativeTitle(native, currentGame()) }),
      native.requiresAi ? h('span', { class: 'badge ai', text: 'IA' }) : null));
    }
  });
  return box;
}

// ---------------------------------------------------------------- tornar seu

/**
 * "Tornar este projeto seu?": Sim copia os arquivos (e o estado) do nativo para o projeto, reabre editável (mesmas abas e
 * posição) e aplica a tecla que o usuário tinha digitado (`key`: {text} ou {command}). Não: continua só leitura.
 * Devolve true se o projeto virou seu.
 */
export async function askToOwn({ key = null, reason = null } = {}) {
  const p = state.project;
  if (forking || !p || !p.native) return false;
  if (p.native.error) {
    await dialogs.errorDialog('Nativo', p.native.error);
    return false;
  }

  const choice = await dialogs.choiceDialog({
    title: 'Tornar este projeto seu?',
    message: `Os arquivos do nativo "${nativeTitle(p.native, currentGame())}" serão copiados para o projeto e ele deixa de atualizar sozinho.`,
    detail: reason
      || 'Sim: copia o código e a memória/estado e reabre o projeto editável. Não: continua só leitura, usando o nativo (que atualiza com o ModBridge).',
    buttons: [
      { label: 'Sim, tornar meu', value: 'yes', primary: true },
      { label: 'Não', value: 'no' },
    ],
  });
  if (choice !== 'yes') {
    declinedUntil = Date.now() + DECLINE_QUIET_MS;
    return false;
  }

  return forkNow(key);
}

async function forkNow(key) {
  forking = true;
  try {
    if (!(await editor.saveAll())) return false;
    const before = state.project;
    const nativeDir = before.native.directory;
    const snapshot = editor.snapshotTabs();
    let result;
    try {
      result = await rpc.request('natives/fork');
    } catch (error) {
      await dialogs.errorDialog('Tornar o projeto seu', errorMessage(error));
      return false;
    }

    const from = result.nativeDirectory || nativeDir;
    const to = result.project.directory;
    const mapPath = (path) => (isInside(from, path) ? `${to}\\${relativeTo(from, path).replace(/\//g, '\\')}` : path);
    editor.closeAllTabs({ skipDocClose: true });
    await project.applyProject(result.project, { openDefault: false });
    await editor.restoreTabs(snapshot, mapPath);
    if (!editor.getTabs().length) {
      await project.applyProject(result.project);
    }

    if (key) editor.typeInActive(key);
    const skipped = (result.skipped || []).length;
    dialogs.toast(
      `O projeto agora é seu: ${(result.copied || []).length} arquivo(s) copiado(s)${skipped ? `, ${skipped} já existia(m)` : ''}`
        + `${result.stateCopied ? ', memória/estado copiados' : ''}. Ele não atualiza mais com o ModBridge.`,
      'success',
      7000);
    return true;
  } finally {
    forking = false;
  }
}

// Primeira tecla numa aba do nativo (o editor avisa) e "Tornar este projeto seu…" dos menus.
on('nativeEditAttempt', (attempt) => {
  if (forking || dialogs.isModalOpen() || Date.now() < declinedUntil) return;
  askToOwn({ key: attempt && attempt.key }).catch((error) => console.warn('tornar seu', error));
});
on('nativeOwnRequest', () => {
  declinedUntil = 0;
  askToOwn().catch((error) => console.warn('tornar seu', error));
});

// ---------------------------------------------------------------- opções

/** Painel "Opções": formulário a partir das opções declaradas; grava em "optionValues" do manifesto do projeto. */
export async function openOptions() {
  if (!state.project) {
    dialogs.toast('Abra um projeto primeiro.', 'warning');
    return;
  }

  let data;
  try {
    data = await rpc.request('project/options');
  } catch (error) {
    await dialogs.errorDialog('Opções', errorMessage(error));
    return;
  }

  if (!data || !data.options || !data.options.length) {
    await dialogs.modal({
      title: 'Opções',
      body: h('p', { class: 'modal-message', text: 'Este projeto não tem opções sem código. Os nativos trazem as deles; num projeto seu, declare-as na lista "options" do modbridge.project.json (key, label, type: string|int|double|bool|choice|ai-model, default, choices, help) e leia nos scripts com ctx.Options.Get<T>("chave") (um ai-model vira perfil de IA com ctx.Ai().ProfileForModel(valor)).' }),
      buttons: [{ label: 'OK', value: true, primary: true }],
      width: 520,
    });
    return;
  }

  // O manifesto aberto com alterações não salvas seria sobrescrito: salva antes.
  const manifestTab = editor.findTab(state.project.manifestPath);
  if (manifestTab && editor.isDirty(manifestTab) && !(await editor.saveTab(manifestTab))) return;

  const rows = data.options.map((option) => optionRow(option, data.values || {}));
  const source = data.source === 'native'
    ? `Opções do nativo "${data.nativeTitle || data.nativeId}". Os valores ficam no manifesto deste projeto ("optionValues"); o projeto continua usando o nativo.`
    : 'Opções declaradas em "options" do modbridge.project.json; os valores ficam em "optionValues".';
  const saved = await dialogs.modal({
    title: 'Opções',
    width: 600,
    className: 'options-modal',
    body: h('div', { class: 'options-form' },
      h('p', { class: 'modal-detail', text: source }),
      rows.map((row) => row.el),
      h('p', { class: 'modal-detail small', text: data.running ? 'O projeto está rodando: ao salvar, ele recarrega com os valores novos.' : 'Os scripts leem com ctx.Options.Get<T>("chave"); vale na próxima execução.' })),
    buttons: [
      {
        label: 'Salvar',
        primary: true,
        validate: async () => {
          const values = {};
          for (const row of rows) {
            const change = row.change();
            if (change.error) return `${row.option.label}: ${change.error}`;
            if (change.changed) values[row.option.key] = change.value;
          }

          if (!Object.keys(values).length) return true;
          try {
            data = await rpc.request('project/saveOptions', { values });
          } catch (error) {
            return errorMessage(error);
          }

          return true;
        },
        value: true,
      },
      { label: 'Cancelar', value: null },
    ],
  });
  for (const row of rows) if (row.dispose) row.dispose();
  if (!saved) return;

  // O manifesto foi gravado pelo .NET (fora do editor): a aba dele, se aberta, relê do disco.
  await editor.onExternalChanges([state.project.manifestPath]);
  dialogs.toast(data && data.running ? 'Opções salvas: o projeto em execução recarrega.' : 'Opções salvas.', 'success');
}

function displayValue(option, value) {
  if (option.type === 'ai-model' && (value === null || value === undefined || value === '')) return 'Padrão do ModBridge';
  if (option.type === 'ai-voice' && !value) return 'a voz padrão do motor-llm';
  if (value === null || value === undefined) return '—';
  if (option.type === 'bool') return value ? 'sim' : 'não';
  if (option.type === 'choice') {
    const match = (option.choices || []).find((c) => c.value === value);
    return match ? match.label : String(value);
  }

  return String(value);
}

/** Uma linha do formulário: {el, option, change() → {changed, value, error}}. */
function optionRow(option, values) {
  const hasSaved = Object.prototype.hasOwnProperty.call(values, option.key);
  const initial = hasSaved ? values[option.key] : option.default;
  let reset = false;
  let touched = false;
  let input;
  let picker = null;

  const markTouched = () => {
    touched = true;
    reset = false;
    resetBtn.hidden = false;
  };

  switch (option.type) {
    case 'bool':
      input = h('input', { type: 'checkbox', checked: initial === true, onchange: markTouched });
      break;
    case 'choice':
      input = h('select', { class: 'input', onchange: markTouched },
        initial === null || initial === undefined ? h('option', { value: '', text: '(sem valor)' }) : null,
        (option.choices || []).map((c) => h('option', { value: c.value, text: c.label || c.value, selected: c.value === initial })));
      break;
    case 'ai-model':
      picker = aiModelPicker(option, initial, () => markTouched());
      input = picker.el;
      break;
    case 'ai-voice':
      picker = voicePicker(initial, () => markTouched());
      input = picker.el;
      break;
    case 'int':
    case 'double':
      input = h('input', {
        type: 'number',
        class: 'input',
        step: option.type === 'int' ? '1' : 'any',
        value: initial === null || initial === undefined ? '' : String(initial),
        placeholder: option.default === null || option.default === undefined ? '' : String(option.default),
        oninput: markTouched,
      });
      if (option.min !== null && option.min !== undefined) input.min = String(option.min);
      if (option.max !== null && option.max !== undefined) input.max = String(option.max);
      break;
    default:
      input = h('input', {
        type: 'text',
        class: 'input',
        spellcheck: false,
        value: initial === null || initial === undefined ? '' : String(initial),
        placeholder: option.default === null || option.default === undefined ? '' : String(option.default),
        oninput: markTouched,
      });
      break;
  }

  const resetBtn = h('button', {
    type: 'button',
    class: 'link-btn small',
    text: 'Voltar ao padrão',
    title: `Padrão: ${displayValue(option, option.default)}`,
    hidden: !hasSaved,
    onclick: () => {
      reset = true;
      touched = false;
      resetBtn.hidden = true;
      setInput(option.default);
    },
  });

  function setInput(value) {
    if (option.type === 'bool') {
      input.checked = value === true;
    } else if (picker) {
      picker.set(value);
    } else if (option.type === 'choice') {
      input.value = value === null || value === undefined ? '' : String(value);
    } else {
      input.value = value === null || value === undefined ? '' : String(value);
    }
  }

  const defaultText = `padrão: ${displayValue(option, option.default)}`;
  const labelEl = option.type === 'bool'
    ? h('label', { class: 'check option-check' }, input, h('span', null, h('span', { class: 'field-label', text: option.label || option.key })))
    : h('span', { class: 'field-label', text: option.label || option.key });
  const el = h('div', { class: `field option-row option-${option.type}` },
    labelEl,
    option.type === 'bool' ? null : input,
    h('div', { class: 'option-meta' },
      option.help ? h('span', { class: 'field-hint', text: option.help }) : null,
      h('span', { class: 'field-hint mono option-key', text: `${option.key} · ${option.type} · ${defaultText}` }),
      resetBtn));

  function change() {
    if (reset) return { changed: hasSaved, value: null };
    if (!touched) return { changed: false };
    switch (option.type) {
      case 'bool':
        return { changed: true, value: !!input.checked };
      case 'choice':
        return input.value === '' ? { changed: hasSaved, value: null } : { changed: true, value: input.value };
      case 'ai-model': {
        // "" = Padrão do ModBridge: igual ao padrão declarado ("" sem "default") volta ao padrão em vez de gravar.
        const value = picker.value();
        if (value.length > 200) return { error: 'nome de modelo longo demais (máximo 200 caracteres).' };
        const fallback = option.default === null || option.default === undefined ? '' : String(option.default);
        return value === '' && fallback === '' ? { changed: hasSaved, value: null } : { changed: true, value };
      }
      case 'ai-voice': {
        const value = picker.value();
        return value === (option.default || '') ? { changed: hasSaved, value: null } : { changed: true, value };
      }
      case 'int':
      case 'double': {
        const text = String(input.value || '').trim();
        if (!text) return { changed: hasSaved, value: null };
        const number = Number(text.replace(',', '.'));
        if (!Number.isFinite(number)) return { error: 'precisa ser um número.' };
        if (option.type === 'int' && !Number.isInteger(number)) return { error: 'precisa ser um número inteiro.' };
        return { changed: true, value: number };
      }
      default:
        return { changed: true, value: String(input.value) };
    }
  }

  return { el, option, change, dispose: picker ? picker.dispose : null };
}

const OTHER_MODEL = '__outro__';
const VOICE_PROFILES = [['masculino', 'Masculino'], ['feminino', 'Feminino'], ['outros', 'Outros']];

/** Escolha de uma voz do motor-llm (opção "ai-voice"): a padrão, um perfil ou uma das salvas. {el, value(), set(), dispose()}. */
function voicePicker(initial, onChange) {
  let current = initial ? String(initial).trim() : '';
  let voices = [];
  let problem = '';
  const same = (a, b) => a.toLowerCase() === b.toLowerCase();
  const select = h('select', { class: 'input grow', onchange: () => { current = select.value; fill(); onChange(); } });
  const hint = h('span', { class: 'field-hint' });
  function fill() {
    const std = voices.find((v) => v.isDefault);
    clear(select);
    select.appendChild(h('option', { value: '', text: std ? `Padrão do motor-llm (${std.name})` : 'Padrão do motor-llm' }));
    for (const [value, text] of VOICE_PROFILES) select.appendChild(h('option', { value, text }));
    for (const v of voices) select.appendChild(h('option', { value: v.name, text: [v.name, v.gender, v.ageGroup].filter(Boolean).join(' · ') }));
    let match = [...select.options].find((o) => same(o.value, current));
    if (!match) {
      match = h('option', { value: current, text: `${current} (${problem ? 'salva' : 'o motor não tem esta voz: vale a padrão'})` });
      select.appendChild(match);
    }

    select.value = match.value;
    const profile = VOICE_PROFILES.some(([value]) => same(value, current));
    hint.textContent = problem
      || (profile && !voices.some((v) => v.gender === current.toLowerCase()) ? 'Nenhuma voz salva tem esse gênero: vale a padrão. Diga o gênero em Voz › Mudar, no motor-llm.' : '');
    hint.hidden = !hint.textContent;
  }

  fill();
  let gone = false;
  rpc.request('audio/voices').then((l) => { voices = l || []; }, () => { problem = 'Motor-llm fechado: a lista de vozes aparece quando ele abrir.'; })
    .then(() => { if (!gone) fill(); });
  return {
    el: h('div', { class: 'option-ai-model' }, h('div', { class: 'row' }, select), hint),
    value: () => current,
    set: (value) => { current = value ? String(value).trim() : ''; fill(); },
    dispose: () => { gone = true; },
  };
}

/**
 * Escolha de um modelo de IA (opção "ai-model"): "Padrão do ModBridge (<modelo atual>)" (valor ""), todos os modelos
 * que o motor-llm informa (marcando o carregado e os padrões), as sugestões do manifesto ("choices") e "Outro…" para
 * digitar um nome. Com o motor fechado: o valor salvo e "Outro…". A lista se refaz quando o motor (ou o modelo padrão)
 * muda. {el, value(), set(value), dispose()}.
 */
function aiModelPicker(option, initial, onChange) {
  let current = initial === null || initial === undefined ? '' : String(initial).trim();
  let typing = false;
  const select = h('select', {
    class: 'input grow',
    onchange: () => {
      if (select.value === OTHER_MODEL) {
        typing = true;
        typed.hidden = false;
        typed.value = current;
        typed.focus();
      } else {
        typing = false;
        typed.hidden = true;
        current = select.value;
      }

      onChange();
    },
  });
  const typed = h('input', {
    type: 'text',
    class: 'input grow',
    spellcheck: false,
    placeholder: 'nome do modelo no motor-llm (ex.: gemma-4-E4B-it; online: anthropic:claude-haiku-5-5)',
    hidden: true,
    oninput: () => {
      current = typed.value.trim();
      onChange();
    },
  });
  const hint = h('span', { class: 'field-hint' });

  const fill = () => {
    const s = state.ai;
    const available = !!(s && s.available);
    const models = (available && s.models) || [];
    const suggestions = (option.choices || []).map((c) => c.value).filter((v) => v && !models.some((m) => sameModel(m.name, v)));
    clear(select);
    select.appendChild(h('option', { value: '', text: defaultModelLabel(s) }));
    for (const m of models) select.appendChild(h('option', { value: m.name, text: modelChoiceLabel(m) }));
    for (const v of suggestions) {
      select.appendChild(h('option', { value: v, text: available ? `${v} (o motor não tem este modelo)` : v }));
    }

    const listed = !current || models.some((m) => sameModel(m.name, current)) || suggestions.some((v) => sameModel(v, current));
    if (!listed && !typing) {
      select.appendChild(h('option', { value: current, text: `${current} (${available ? 'o motor não tem este modelo' : 'salvo'})` }));
    }

    select.appendChild(h('option', { value: OTHER_MODEL, text: 'Outro (digitar o nome)…' }));
    if (typing) {
      select.value = OTHER_MODEL;
    } else if (!current) {
      select.value = '';
    } else {
      const match = [...select.options].find((o) => o.value !== OTHER_MODEL && sameModel(o.value, current));
      select.value = match ? match.value : OTHER_MODEL;
    }

    const online = isOnlineName(current)
      ? `Modelo online (${providerLabel(providerOf(current))}): ${ONLINE_NOTICE}. Só responde com o aceite dos modelos online (IA e modelos › Modelos online); sem ele, a reserva do perfil.`
      : '';
    hint.textContent = [available ? '' : 'Motor-llm fechado: a lista mostra o valor salvo; escolha "Outro…" para digitar um nome. Ela se completa quando o motor abrir.', online]
      .filter(Boolean).join(' ');
    hint.hidden = !hint.textContent;
  };

  fill();
  const offAi = on('ai', fill);
  const offSettings = on('settings', fill);
  return {
    el: h('div', { class: 'option-ai-model' }, h('div', { class: 'row' }, select, typed), hint),
    value: () => current,
    set: (value) => {
      current = value === null || value === undefined ? '' : String(value).trim();
      typing = false;
      typed.hidden = true;
      fill();
    },
    dispose: () => {
      offAi();
      offSettings();
    },
  };
}
