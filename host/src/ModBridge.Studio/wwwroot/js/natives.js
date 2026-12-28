// Nativos (projetos prontos mantidos com o app) e opções sem código:
// - galeria "Nativos…" (como a de exemplos; os que exigem IA só com a IA ativa);
// - vincular um projeto VAZIO a um nativo (natives/link): o código do nativo roda da pasta do app, só leitura;
// - "Tornar este projeto seu?" (natives/fork) na primeira tecla numa aba do nativo: copia, reabre editável e aplica a tecla;
// - "Opções" (project/options, project/saveOptions): formulário pelos tipos string/int/double/bool/choice e
//   ai-model (o seletor de ai-picker.js). A primeira linha é sempre "IA deste projeto": a opção ai-model
//   dele ou, sem ela, o modelo do perfil padrão (project-ai.js);
//   ai-voice (a padrão, um gênero ou uma das vozes salvas no motor-llm).

import * as rpc from './rpc.js';
import { state, on, emit } from './state.js';
import { h, clear, debounce, errorMessage, isInside, nativeTitle, relativeTo, samePath } from './util.js';
import { icons } from './icons.js';
import * as editor from './editor.js';
import * as dialogs from './dialogs.js';
import * as project from './project.js';
import { defaultModelLabel } from './ai.js';
import { aiActive } from './ai-choice.js';
import { modelPicker } from './ai-picker.js';
import { openProfilesDialog } from './ai-profiles.js';
import * as projectAi from './project-ai.js';
import { gameFilter, filterItems, gameName, ALL } from './game-filter.js';
import { aiMissing, more, setRow, toggle } from './ui.js';
import { go } from './pages.js';
import { hasCharacter, isCharacterOption } from './character-page.js';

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

/** O caminho é de um arquivo do nativo usado pelo projeto aberto (pasta do app, só leitura)? */
export function isNativePath(path) {
  const native = state.project && state.project.native;
  return !!(native && native.directory && isInside(native.directory, path));
}

// ---------------------------------------------------------------- galeria

/** O projeto aberto pode usar um projeto pronto agora (vazio ou já ligado a um)? */
function canLinkHere() {
  const p = state.project;
  return !!(p && (p.isEmpty || p.native));
}

/** Tela "Projetos prontos": os mods mantidos com o app. No Studio viram projeto; no modo jogar entram nos mods da pessoa. */
export async function openNativesPage(page) {
  // Os jogos de um projeto pronto são os do `native.titles`; sem títulos, qualquer jogo.
  const list = (await listNatives({ refresh: true })).map((n) => ({ ...n, native: true, games: Object.keys(n.titles || {}) }));
  const grid = h('div', { class: 'cards' });
  const filter = gameFilter({ items: list, connected: currentGame(), generic: false, onChange: () => render() });
  const render = () => {
    const game = filter.value();
    const found = filterItems(list, game);
    clear(grid);
    grid.append(...found.map((native) => nativeCard(native, game === ALL ? currentGame() : game)));
    if (!found.length) grid.append(h('p', { class: 'muted', text: list.length ? `Nenhum projeto pronto para ${gameName(game)} ainda.` : 'Nenhum projeto pronto veio nesta cópia do ModBridge.' }));
  };
  render();
  const off = [on('ai', render), on('project', render)];
  await page.show({
    title: 'Projetos prontos',
    actions: filter.el,
    intro: state.mode === 'studio' ? 'Atualizam junto com o ModBridge. Você ajusta pelas opções; para mexer no código, o Studio faz uma cópia sua.' : 'Atualizam junto com o ModBridge. Escolha um, e ele aparece nos seus mods.',
    body: grid,
  });
  off.forEach((stop) => stop());
}

/** Jogo da sessão conectada (id), ou nulo: escolhe o título por jogo dos projetos prontos. */
function currentGame() {
  return state.session ? state.session.game : null;
}

/** game: o jogo escolhido no filtro (ou o conectado), que decide o título mostrado. */
function nativeCard(native, game) {
  const p = state.project;
  const linkedHere = !!(p && p.native && samePath(p.native.id, native.id));
  const blocked = !!native.requiresAi && !aiActive(state.ai);
  const title = nativeTitle(native, game);
  const button = (text, onclick, primary) => h('button', { type: 'button', class: `btn${primary ? ' primary' : ''}`, text, disabled: blocked || linkedHere, onclick });
  const buttons = [];
  if (state.mode === 'jogar') buttons.push(button('Usar', () => addToMods(native.id, title), true));
  else if (linkedHere) buttons.push(button('Em uso neste projeto', null));
  else if (canLinkHere()) buttons.push(button('Usar neste projeto', () => linkNative(native.id), true));
  else {
    if (p) buttons.push(button('Substituir o atual', () => project.replaceProject('natives/replace', native.id, title)));
    buttons.push(button('Criar projeto', () => useInNewProject(native.id), true));
  }

  const names = Object.entries(native.titles || {}).filter(([, name]) => name !== title).map(([id, name]) => `${gameName(id.toLowerCase())}: ${name}`);
  const need = aiMissing(() => go('ia'));
  need.hidden = !blocked;
  return h('div', { class: 'card' },
    h('h3', { text: title }),
    h('div', { class: 'card-text' }, h('p', { text: native.description || '' }), names.length ? h('p', { text: `Em outros jogos: ${names.join('; ')}` }) : null, need),
    h('div', { class: 'card-foot' },
      h('span', { class: 'tag', text: [native.version, native.requiresAi ? 'usa a IA' : ''].filter(Boolean).join(', ') }), h('span', { class: 'acts' }, buttons)));
}

/** Modo jogar: cria (sem perguntar pasta) o projeto que usa o pronto; ele passa a aparecer em Mods. */
async function addToMods(id, title) {
  try {
    await rpc.request('mods/useReady', { id });
    dialogs.toast(`${title} está nos seus mods.`, 'success');
    go('mods');
  } catch (error) {
    await dialogs.errorDialog(title, errorMessage(error));
  }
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
  if (native && native.requiresAi && !aiActive(state.ai)) {
    await dialogs.errorDialog('Projetos prontos', `"${nativeTitle(native, currentGame())}" usa a IA. Ligue-a na tela IA e tente de novo.`);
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
      const needsAi = !!native.requiresAi && !aiActive(state.ai);
      box.appendChild(h('button', {
        type: 'button',
        class: 'btn block native-choice',
        title: needsAi ? 'Precisa da IA ligada' : (native.description || native.id),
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

/** Tela "Opções": os ajustes declarados pelo projeto. Cada mudança é gravada (em "optionValues" do manifesto) logo depois. */
export async function openOptionsPage(page) {
  const p = state.project;
  if (!p) {
    go(state.mode === 'studio' ? 'inicio' : 'mods');
    return;
  }

  let data = await rpc.request('project/options');
  // O manifesto aberto com alterações não salvas seria sobrescrito: salva antes.
  const manifestTab = editor.findTab(p.manifestPath);
  if (manifestTab && editor.isDirty(manifestTab)) await editor.saveTab(manifestTab);
  await projectAi.refresh();

  const status = h('span', { class: 'tag', attrs: { 'aria-live': 'polite' } });
  const show = (kind, text) => {
    status.className = `tag ${kind}`;
    status.textContent = text;
  };
  const idle = () => (data.running ? 'Cada mudança recarrega o mod' : 'As mudanças valem na próxima vez que ligar');
  show('', idle());

  let saving = Promise.resolve();
  const save = () => { saving = saving.then(saveNow); return saving; };
  const saveNow = async () => {
    const values = {};
    const changed = [];
    for (const row of rows) {
      const change = row.change();
      if (change.error) {
        show('warn', `${row.option.label}: ${change.error}`);
        return;
      }

      if (change.changed) {
        values[row.option.key] = change.value;
        changed.push(row);
      }
    }

    try {
      if (changed.length) data = await rpc.request('project/saveOptions', { values });
      changed.forEach((row) => row.saved());
      if (!projectOption) await aiRow.save();
      await projectAi.refresh();
      // O manifesto foi gravado pelo .NET (fora do editor): a aba dele, se aberta, relê do disco.
      await editor.onExternalChanges([p.manifestPath]);
      show('ok', data.running ? 'Salvo, e o mod recarregou' : 'Salvo');
    } catch (error) {
      show('warn', errorMessage(error));
    }
  };
  const touched = debounce(save, 500);

  const projectOption = data.options.find((o) => o.type === 'ai-model');
  // O personagem do Cyberpunk tem a tela dele.
  const character = hasCharacter(data.options);
  const rows = data.options.filter((o) => o !== projectOption && !(character && isCharacterOption(o))).map((option) => optionRow(option, data.values || {}, touched));
  const aiRow = projectOption ? optionRow({ ...projectOption, label: 'Modelo de IA' }, data.values || {}, touched) : projectAiRow(touched);
  if (projectOption) rows.unshift(aiRow);
  const others = (state.projectAi && state.projectAi.others) || [];
  const title = data.source === 'native' ? data.nativeTitle || data.nativeId : p.name;

  await page.show({
    title: `Opções: ${title}`,
    actions: [status, rows.length ? h('button', { type: 'button', class: 'btn', text: 'Voltar ao padrão', onclick: async () => {
      const ok = await dialogs.confirmDialog({ title: 'Voltar ao padrão', message: 'Todas as opções deste mod voltam ao valor original. A memória e o aprendizado não mudam.', okLabel: 'Voltar ao padrão' });
      if (!ok) return;
      rows.forEach((row) => row.reset());
      save();
    } }) : null],
    body: h('div', { class: 'options' },
      projectOption ? null : aiRow.el,
      character ? setRow('Personagem no Cyberpunk 2077', 'Aparência, jeito de falar e o que fazer na história', h('button', { type: 'button', class: 'btn', text: 'Escolher', onclick: () => go('personagem') })) : null,
      rows.map((row) => row.el),
      rows.length ? null : h('p', { class: 'muted', text: 'Este projeto não declara outras opções.' }),
      state.mode === 'studio' ? more('Avançado', setRow('Outros modelos no código', others.length
        ? `O código também usa: ${others.map((o) => `${o.name} (${o.model || 'o padrão'})`).join(', ')}`
        : 'Para scripts com mais de uma IA, cada uma com instruções e limites próprios',
      h('button', { type: 'button', class: 'btn', text: 'Perfis de IA', onclick: () => openProfilesDialog() }))) : null),
  });
  // Saiu logo depois de mexer: grava o que ainda não foi.
  await save();
  for (const row of [aiRow, ...rows]) if (row.dispose) row.dispose();
}

/** O modelo de IA do projeto quando ele não tem uma opção ai-model: o do perfil padrão. */
function projectAiRow(onTouch) {
  let touched = false;
  const saved = () => (state.projectAi && state.projectAi.model) || '';
  const picker = modelPicker({
    value: saved(), first: () => defaultModelLabel(state.ai), label: 'Modelo de IA', onTouch: () => { touched = true; onTouch(); },
  });
  // Mudou nos perfis do código, com as Opções abertas: mostra o novo, a não ser que a pessoa já tenha mexido aqui.
  const off = on('projectAi', () => { if (!touched) picker.set(saved()); });
  return {
    el: setRow('Modelo de IA', 'Só deste mod', picker.el, 'option-wide'),
    save: async () => {
      if (touched && picker.value() !== saved()) await projectAi.saveProjectModel(picker.value());
      touched = false;
    },
    dispose: () => { off(); picker.dispose(); },
  };
}

function displayValue(option, value) {
  if (option.type === 'ai-model' && (value === null || value === undefined || value === '')) return 'a IA padrão';
  if (option.type === 'ai-voice' && !value) return 'a voz padrão do motor-llm';
  if (value === null || value === undefined) return '—';
  if (option.type === 'bool') return value ? 'sim' : 'não';
  if (option.type === 'choice') {
    const match = (option.choices || []).find((c) => c.value === value);
    return match ? match.label : String(value);
  }

  return String(value);
}

/** Uma linha das opções: {el, option, change() → {changed, value, error}, saved(), reset(), dispose()}. onTouch: a pessoa mexeu. */
function optionRow(option, values, onTouch) {
  let hasSaved = Object.prototype.hasOwnProperty.call(values, option.key);
  const initial = hasSaved ? values[option.key] : option.default;
  const label = option.label || option.key;
  const missing = (value) => value === null || value === undefined;
  let reset = false;
  let touched = false;
  let input;
  let picker = null;

  const markTouched = () => {
    touched = true;
    reset = false;
    resetBtn.hidden = false;
    onTouch();
  };

  switch (option.type) {
    case 'bool':
      input = toggle({ checked: initial === true, label, onChange: markTouched });
      break;
    case 'choice':
      input = h('select', { class: 'input', attrs: { 'aria-label': label }, onchange: markTouched },
        missing(initial) ? h('option', { value: '', text: '(sem valor)' }) : null,
        (option.choices || []).map((c) => h('option', { value: c.value, text: c.label || c.value, selected: c.value === initial })));
      break;
    case 'ai-model':
      picker = modelPicker({
        value: initial, first: () => defaultModelLabel(state.ai), label, suggestions: (option.choices || []).map((c) => c.value), onTouch: markTouched,
      });
      input = picker.el;
      break;
    case 'ai-voice':
      picker = voicePicker(initial, markTouched);
      input = picker.el;
      break;
    default: {
      const number = option.type === 'int' || option.type === 'double';
      input = h('input', {
        type: number ? 'number' : 'text',
        class: 'input',
        spellcheck: false,
        value: missing(initial) ? '' : String(initial),
        placeholder: missing(option.default) ? '' : String(option.default),
        attrs: { 'aria-label': label },
        oninput: markTouched,
      });
      if (number) {
        input.step = option.type === 'int' ? '1' : 'any';
        if (!missing(option.min)) input.min = String(option.min);
        if (!missing(option.max)) input.max = String(option.max);
      }
    }
  }

  const resetBtn = h('button', {
    type: 'button',
    class: 'link-btn inline',
    text: 'Voltar ao padrão',
    title: `Padrão: ${displayValue(option, option.default)}`,
    hidden: !hasSaved,
    onclick: (event) => {
      event.preventDefault(); // dentro do rótulo da chave
      toDefault();
      onTouch();
    },
  });

  function toDefault() {
    reset = true;
    touched = false;
    resetBtn.hidden = true;
    if (option.type === 'bool') input.checked = option.default === true;
    else if (picker) picker.set(option.default);
    else input.value = missing(option.default) ? '' : String(option.default);
  }

  const el = setRow(label, h('span', null, option.help ? `${option.help} ` : '', resetBtn), input, picker || option.type === 'string' ? 'option-wide' : '');
  if (state.mode === 'studio') el.title = `No código: ctx.Options.Get<T>("${option.key}"), padrão ${displayValue(option, option.default)}`;

  function change() {
    if (reset) return { changed: hasSaved, value: null };
    if (!touched) return { changed: false };
    switch (option.type) {
      case 'bool':
        return { changed: true, value: !!input.checked };
      case 'choice':
        return input.value === '' ? { changed: hasSaved, value: null } : { changed: true, value: input.value };
      case 'ai-model': {
        // "" = a IA padrão: igual ao padrão declarado ("" sem "default") volta ao padrão em vez de gravar.
        const value = picker.value();
        if (value.length > 200) return { error: 'nome de modelo longo demais (máximo 200 caracteres).' };
        return value === '' && (missing(option.default) || option.default === '') ? { changed: hasSaved, value: null } : { changed: true, value };
      }
      case 'ai-voice': {
        const value = picker.value();
        return value === (option.default || '') ? { changed: hasSaved, value: null } : { changed: true, value };
      }
      case 'int':
      case 'double': {
        const text = String(input.value || '').trim();
        if (!text) return input.validity.badInput ? { error: 'precisa ser um número.' } : { changed: hasSaved, value: null };
        const number = Number(text.replace(',', '.'));
        if (!Number.isFinite(number)) return { error: 'precisa ser um número.' };
        if (option.type === 'int' && !Number.isInteger(number)) return { error: 'precisa ser um número inteiro.' };
        if (!missing(option.min) && number < option.min) return { error: `o mínimo é ${option.min}.` };
        if (!missing(option.max) && number > option.max) return { error: `o máximo é ${option.max}.` };
        return { changed: true, value: number };
      }
      default:
        return { changed: true, value: String(input.value) };
    }
  }

  return {
    el,
    option,
    change,
    reset: toDefault,
    /** O que está na tela foi gravado: a próxima gravação só leva o que mudar daqui em diante. */
    saved: () => {
      hasSaved = change().value !== null;
      reset = false;
      touched = false;
    },
    dispose: picker ? picker.dispose : null,
  };
}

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
