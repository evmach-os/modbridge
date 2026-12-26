// Editor (Monaco): abas/modelos, sincronização dos documentos com o LanguageService, provedores (cores semânticas,
// hover, formatação, autocomplete/ajuda de assinatura opcionais, definição/implementações/referências),
// diagnósticos (marcadores + Problemas), salvar, abas só leitura de metadados e histórico Voltar/Avançar.

import * as rpc from './rpc.js';
import { state, emit, on } from './state.js';
import { LANG_ID, defineThemes, registerCSharp, themeFor, languageFor } from './monaco-setup.js';
import { normKey, samePath, basename, errorMessage, h, clear, relativeTo, isInside } from './util.js';
import { icons, iconForFile } from './icons.js';
import * as dialogs from './dialogs.js';
import { initScriptLanguages, loadProjectSources } from './script-langs.js';
import * as panels from './panels.js';

const SYNC_DELAY_MS = 120;
const DIAGNOSTICS_DELAY_MS = 300;
const PROJECT_DIAGNOSTICS_DELAY_MS = 600;
const MARKER_OWNER = 'modbridge';
const HISTORY_LIMIT = 50;
const READ_ONLY_MESSAGE = { value: 'Metadados: só leitura (gerado a partir da DLL, sem o corpo dos métodos).' };
const NATIVE_READ_ONLY_MESSAGE = { value: 'Arquivo do nativo: só leitura (atualiza com o ModBridge). Para editar, torne o projeto seu.' };

/** Última tecla no editor principal (para aplicá-la depois do "Tornar este projeto seu?"). */
let lastKey = null;

let monaco = null;
let editor = null;
let tabsEl = null;
let welcomeEl = null;
let legend = { tokenTypes: [], tokenModifiers: [] };
let semanticChanged = null;
let autocompleteEnabled = true;
let completionDisposables = [];
let lastDirtyCount = -1;
let projectDiagnosticsTimer = 0;

/** @type {Array<Tab>} */
const tabs = [];
let active = null;

/** Caminho original de cada modelo nosso (uri.toString() → caminho): o fsPath do Monaco põe o drive em minúscula. */
const modelPaths = new Map();

/**
 * Modelos-sombra (sem aba) dos destinos de definição/referências/implementações: a janela "peek" do Monaco só mostra
 * arquivos que têm modelo. normKey(caminho) → {path, model, kind: 'file'|'metadata', savedAlt, applying, listener}.
 */
const shadows = new Map();

/**
 * Documentos de metadados conhecidos (caminhos VIRTUAIS: nunca fs/*, doc/*, diagnósticos, formatação, completion).
 * normKey(caminho) → {path, title, text} (title/text nulos até lang/metadataDocument responder).
 */
const metadataDocs = new Map();
const metadataLoads = new Map();
let metadataGeneration = 0;

/** Histórico Voltar/Avançar: {path, line, column}, até HISTORY_LIMIT em cada pilha. */
const backStack = [];
const forwardStack = [];
let replaying = false;

/**
 * @typedef {object} Tab
 * @property {string} path
 * @property {string} name
 * @property {any} model
 * @property {string} lang
 * @property {boolean} isCs C# (Roslyn)
 * @property {boolean} isCode código de projeto, em qualquer linguagem
 * @property {boolean} isMetadata   aba de metadados (caminho virtual; sem doc/open, sync, diagnósticos, salvar)
 * @property {boolean} readOnly
 * @property {string|null} title    título da aba de metadados (ex.: "IScriptContext [metadados]")
 * @property {any} viewState
 * @property {number} savedAlt
 * @property {number} syncedVersion
 * @property {number} syncTimer
 * @property {number} diagTimer
 * @property {boolean} disposed
 */

// ---------------------------------------------------------------- inicialização

export function initEditor(monacoApi, host, tabsContainer, welcome, legendInfo, settings) {
  monaco = monacoApi;
  tabsEl = tabsContainer;
  welcomeEl = welcome;
  legend = legendInfo || legend;
  autocompleteEnabled = settings.completionEnabled !== false;

  defineThemes(monaco, legend);
  registerCSharp(monaco);
  initScriptLanguages(monaco, () => autocompleteEnabled).then(() => loadProjectSources(monaco, state.project));
  on('project', (info) => loadProjectSources(monaco, info));

  // As cores do tema do Monaco são variáveis CSS (--vscode-*) definidas só em .monaco-editor/.monaco-component. O menu
  // de contexto é desenhado ao lado do editor (filho de `host`, fora de .monaco-editor) e ficava sem fundo: com a
  // classe no host, as variáveis chegam até ele.
  host.classList.add('monaco-component');

  editor = monaco.editor.create(host, {
    model: null,
    theme: themeFor(settings.theme),
    automaticLayout: true,
    fontSize: settings.fontSize || 14,
    fontFamily: "'Cascadia Code', 'Cascadia Mono', Consolas, 'Courier New', monospace",
    fontLigatures: false,
    'semanticHighlighting.enabled': true,
    wordBasedSuggestions: 'off',
    autoIndent: 'full',
    formatOnType: true,
    formatOnPaste: false,
    tabSize: 4,
    insertSpaces: true,
    detectIndentation: true,
    minimap: { enabled: true, renderCharacters: false },
    scrollBeyondLastLine: false,
    smoothScrolling: true,
    renderWhitespace: 'selection',
    bracketPairColorization: { enabled: true },
    guides: { indentation: true, bracketPairs: false },
    fixedOverflowWidgets: true,
    hover: { enabled: true, delay: 350 },
    stickyScroll: { enabled: false },
    snippetSuggestions: 'none',
    tabCompletion: 'off',
    ...completionOptions(autocompleteEnabled),
  });

  semanticChanged = new monaco.Emitter();
  registerAlwaysOnProviders();
  setAutocomplete(autocompleteEnabled);
  registerNavigation();

  editor.onDidChangeCursorPosition((e) => emit('cursor', e.position));
  editor.onDidFocusEditorText(() => emit('cursor', editor.getPosition()));

  // Aba do nativo (só leitura): a primeira tentativa de editar pergunta "Tornar este projeto seu?" (natives.js); a tecla
  // vai junto para ser aplicada depois da cópia.
  editor.onKeyDown((e) => {
    const be = e.browserEvent || {};
    lastKey = { key: be.key || '', ctrl: !!be.ctrlKey, alt: !!be.altKey, meta: !!be.metaKey, at: Date.now() };
  });
  if (typeof editor.onDidAttemptReadOnlyEdit === 'function') {
    editor.onDidAttemptReadOnlyEdit(() => {
      if (active && active.isNative) emit('nativeEditAttempt', { path: active.path, key: keyAction(lastKey) });
    });
  }

  on('settings', (s) => applySettings(s));
  renderTabs();
  showWelcome(true);
  return editor;
}

export function getEditor() {
  return editor;
}

function completionOptions(enabled) {
  return {
    quickSuggestions: enabled ? { other: 'on', comments: 'off', strings: 'off' } : false,
    suggestOnTriggerCharacters: enabled,
    parameterHints: { enabled },
  };
}

export function applySettings(settings) {
  if (!editor) return;
  monaco.editor.setTheme(themeFor(settings.theme));
  editor.updateOptions({ fontSize: settings.fontSize || 14 });
  if ((settings.completionEnabled !== false) !== autocompleteEnabled) {
    setAutocomplete(settings.completionEnabled !== false);
  }
}

// ---------------------------------------------------------------- provedores

function tabByModel(model) {
  if (!model) return null;
  for (const tab of tabs) {
    if (tab.model === model) return tab;
  }

  return null;
}

/** Aba editável (arquivo do projeto) dona do modelo; abas de metadados e modelos-sombra ficam de fora. */
function editableTabByModel(model) {
  const tab = tabByModel(model);
  return tab && !tab.isMetadata && !tab.isNative ? tab : null;
}

/** Caminho de um modelo nosso (aba, inclusive de metadados, ou modelo-sombra); null para os outros. */
function pathOfModel(model) {
  return model ? modelPaths.get(model.uri.toString()) || null : null;
}

function pathOfUri(uri) {
  if (!uri) return null;
  const known = modelPaths.get(uri.toString());
  if (known) return known;
  return uri.scheme === 'file' ? uri.fsPath : null;
}

/** URI do modelo que já existe para o caminho (aba ou sombra; a caixa pode diferir da que o .NET mandou). */
function uriFor(path) {
  const tab = findTab(path);
  if (tab) return tab.model.uri;
  const shadow = shadows.get(normKey(path));
  if (shadow) return shadow.model.uri;
  return monaco.Uri.file(path);
}

function disposeModel(model) {
  if (!model) return;
  modelPaths.delete(model.uri.toString());
  if (!model.isDisposed()) model.dispose();
}

function toRange(e) {
  return new monaco.Range(e.startLine, e.startColumn, e.endLine, e.endColumn);
}

function toEdits(list) {
  return (list || []).map((e) => ({ range: toRange(e), text: e.newText }));
}

function markdown(text) {
  return text ? { value: text, isTrusted: false, supportThemeIcons: false } : undefined;
}

function registerAlwaysOnProviders() {
  // Cores: só semantic tokens (Roslyn). O Monaco pede de novo depois de cada edição (com debounce próprio).
  monaco.languages.registerDocumentSemanticTokensProvider(LANG_ID, {
    onDidChange: semanticChanged.event,
    getLegend: () => ({ tokenTypes: legend.tokenTypes, tokenModifiers: legend.tokenModifiers }),
    provideDocumentSemanticTokens: async (model, lastResultId, token) => {
      // Também para abas de metadados e modelos-sombra (o .NET aceita os caminhos virtuais de metadados).
      const path = pathOfModel(model);
      if (!path) return null;
      flushSync(editableTabByModel(model));
      try {
        const result = await rpc.request('lang/semanticTokens', { path }, token);
        return { data: new Uint32Array((result && result.data) || []) };
      } catch (error) {
        if (!rpc.isCancelled(error)) console.warn('semantic tokens', error);
        return null;
      }
    },
    releaseDocumentSemanticTokens: () => {},
  });

  monaco.languages.registerHoverProvider(LANG_ID, {
    provideHover: async (model, position, token) => {
      const path = pathOfModel(model);
      if (!path) return null;
      flushSync(editableTabByModel(model));
      try {
        const r = await rpc.request('lang/hover', { path, line: position.lineNumber, column: position.column }, token);
        if (!r || !r.markdown) return null;
        return { contents: [markdown(r.markdown)], range: toRange(r) };
      } catch {
        return null;
      }
    },
  });

  monaco.languages.registerDocumentFormattingEditProvider(LANG_ID, {
    displayName: 'ModBridge (Roslyn)',
    provideDocumentFormattingEdits: async (model, options, token) => {
      const tab = editableTabByModel(model);
      if (!tab) return [];
      flushSync(tab);
      try {
        return toEdits(await rpc.request('lang/format', { path: tab.path }, token));
      } catch (error) {
        if (!rpc.isCancelled(error)) dialogs.toast(`Formatar: ${errorMessage(error)}`, 'error');
        return [];
      }
    },
  });

  monaco.languages.registerDocumentRangeFormattingEditProvider(LANG_ID, {
    displayName: 'ModBridge (Roslyn)',
    provideDocumentRangeFormattingEdits: async (model, range, options, token) => {
      const tab = editableTabByModel(model);
      if (!tab) return [];
      flushSync(tab);
      try {
        return toEdits(await rpc.request('lang/formatRange', {
          path: tab.path,
          startLine: range.startLineNumber,
          startColumn: range.startColumn,
          endLine: range.endLineNumber,
          endColumn: range.endColumn,
        }, token));
      } catch {
        return [];
      }
    },
  });

  monaco.languages.registerOnTypeFormattingEditProvider(LANG_ID, {
    autoFormatTriggerCharacters: ['}', ';', '\n'],
    provideOnTypeFormattingEdits: async (model, position, ch, options, token) => {
      const tab = editableTabByModel(model);
      if (!tab) return [];
      flushSync(tab);
      try {
        return toEdits(await rpc.request('lang/formatOnType', {
          path: tab.path,
          line: position.lineNumber,
          column: position.column,
          ch,
        }, token));
      } catch {
        return [];
      }
    },
  });

  // Navegação: F12/Ctrl+clique (definição), Alt+F12 (espiar), Ctrl+F12 (implementação), Shift+F12 (referências).
  // Também nas abas de metadados e nos modelos-sombra (F12 dentro da "peek" ou dos metadados).
  monaco.languages.registerDefinitionProvider(LANG_ID, {
    provideDefinition: (model, position, token) => navigationTargets('lang/definition', model, position, token),
  });

  monaco.languages.registerImplementationProvider(LANG_ID, {
    provideImplementation: (model, position, token) => navigationTargets('lang/implementations', model, position, token),
  });

  monaco.languages.registerReferenceProvider(LANG_ID, {
    provideReferences: (model, position, context, token) => navigationTargets('lang/references', model, position, token, {
      includeDeclaration: !!(context && context.includeDeclaration),
    }),
  });
}

/**
 * Definição/implementações/referências: pede ao .NET (NavigationTarget[]) e garante um modelo para cada arquivo de
 * destino (sem modelo, o Monaco não abre a janela "peek"). Erro ou cancelamento → lista vazia.
 */
async function navigationTargets(method, model, position, token, extra) {
  const path = pathOfModel(model);
  if (!path) return [];
  flushSync(editableTabByModel(model));
  try {
    const targets = await rpc.request(method, { path, line: position.lineNumber, column: position.column, ...extra }, token);
    if (!Array.isArray(targets) || !targets.length || (token && token.isCancellationRequested)) return [];
    const usable = await ensureModels(targets);
    return usable.map((t) => ({ uri: uriFor(t.path), range: toRange(t) }));
  } catch (error) {
    if (!rpc.isCancelled(error)) console.warn(method, error);
    return [];
  }
}

// ---------------------------------------------------------------- modelos-sombra (janela "peek")

/**
 * Garante um modelo (aba ou sombra) para cada caminho distinto dos alvos, em paralelo. Devolve só os alvos cujo
 * modelo existe (o que falhou é descartado).
 */
async function ensureModels(targets) {
  const paths = new Map();
  for (const t of targets) {
    if (!t || !t.path) continue;
    if (t.isMetadata) rememberMetadata(t.path);
    const key = normKey(t.path);
    if (!paths.has(key)) paths.set(key, t.path);
  }

  const failed = new Set();
  await Promise.all([...paths].map(async ([key, path]) => {
    try {
      if (!(await ensureModel(path))) failed.add(key);
    } catch (error) {
      if (!rpc.isCancelled(error)) console.warn('modelo do destino', path, error);
      failed.add(key);
    }
  }));

  return targets.filter((t) => t && t.path && !failed.has(normKey(t.path)));
}

async function ensureModel(path) {
  if (findTab(path)) return true;
  const key = normKey(path);
  if (isMetadataPath(path)) {
    if (shadows.has(key)) return true;
    const doc = await loadMetadata(path);
    if (!doc) return false;
    if (!findTab(path) && !shadows.has(key)) createShadow(path, doc.text, 'metadata');
    return true;
  }

  const result = await rpc.request('fs/read', { path });
  const text = result && typeof result.text === 'string' ? result.text : null;
  if (text === null) return false;
  if (findTab(path)) return true;
  const shadow = shadows.get(key);
  if (!shadow) {
    createShadow(path, text, 'file');
  } else if (shadow.model.getValue() !== text) {
    // Mudou no disco desde a última vez: atualiza a sombra (sem virar aba).
    shadow.applying = true;
    try {
      shadow.model.setValue(text);
    } finally {
      shadow.applying = false;
    }

    shadow.savedAlt = shadow.model.getAlternativeVersionId();
  }

  return true;
}

function createShadow(path, text, kind) {
  const uri = monaco.Uri.file(path);
  const stale = monaco.editor.getModel(uri);
  if (stale) disposeModel(stale);
  const model = monaco.editor.createModel(text, kind === 'metadata' ? LANG_ID : languageFor(path), uri);
  modelPaths.set(uri.toString(), path);
  const shadow = { path, model, kind, savedAlt: model.getAlternativeVersionId(), applying: false, listener: null };
  shadow.listener = kind === 'metadata'
    ? protectMetadata(model, text)
    : model.onDidChangeContent(() => {
      if (!shadow.applying) promoteShadow(shadow);
    });
  shadows.set(normKey(path), shadow);
  return shadow;
}

/** Tira a sombra do mapa (o modelo continua vivo: quem chama adota ou descarta). */
function takeShadow(path) {
  const key = normKey(path);
  const shadow = shadows.get(key);
  if (!shadow) return null;
  shadows.delete(key);
  if (shadow.listener) shadow.listener.dispose();
  shadow.listener = null;
  return shadow;
}

function discardShadow(path) {
  const shadow = takeShadow(path);
  if (shadow) disposeModel(shadow.model);
}

function discardAllShadows() {
  for (const shadow of [...shadows.values()]) discardShadow(shadow.path);
}

/** Arquivo do projeto editado dentro da janela "peek": a sombra vira uma aba normal (sem ativar), já alterada. */
function promoteShadow(shadow) {
  if (shadows.get(normKey(shadow.path)) !== shadow) return;
  takeShadow(shadow.path);
  createTab(shadow.path, null, { model: shadow.model, savedAlt: shadow.savedAlt, native: isNativeFile(shadow.path) });
}

/** Arquivo do nativo usado pelo projeto aberto (pasta do app): aba só leitura com o selo "nativo". */
function isNativeFile(path) {
  const native = state.project && state.project.native;
  return !!(native && native.directory && isInside(native.directory, path));
}

/** Modelos de metadados são só leitura: uma edição (ex.: digitada na janela "peek") volta ao texto gerado. */
function protectMetadata(model, text) {
  let restoring = false;
  let scheduled = false;
  return model.onDidChangeContent(() => {
    if (restoring || scheduled) return;
    scheduled = true;
    // Fora do evento de mudança (editar o modelo dentro dele atrapalha o cursor do editor que digitou).
    setTimeout(() => {
      scheduled = false;
      if (model.isDisposed() || model.getValue() === text) return;
      restoring = true;
      try {
        model.setValue(text);
      } finally {
        restoring = false;
      }

      dialogs.toast('Metadados são só leitura (gerados a partir da DLL).', 'info');
    }, 0);
  });
}

// ---------------------------------------------------------------- navegação para outro modelo

/** Abrir outro modelo pedido pelo Monaco (F12, Ctrl+clique, lista da "peek") + editores embutidos da "peek". */
function registerNavigation() {
  // Numa página web o Monaco liga "ir para definição" também ao Ctrl+F12 (que aqui é "ir para implementação", como
  // no VS) e o menu de contexto mostrava "Ctrl+F12". Fica só o F12.
  monaco.editor.addKeybindingRule({
    keybinding: monaco.KeyMod.CtrlCmd | monaco.KeyCode.F12,
    command: '-editor.action.revealDefinition',
  });

  monaco.editor.registerEditorOpener({
    openCodeEditor: (source, resource, selectionOrPosition) => openFromMonaco(source, resource, selectionOrPosition),
  });
  monaco.editor.onDidCreateEditor((created) => watchEmbeddedEditor(created));
}

/**
 * O Monaco chama o "opener" ANTES do tratamento padrão, para toda navegação (inclusive no mesmo modelo). Mesmo
 * modelo: só registra o salto no histórico e devolve false (o Monaco posiciona sozinho). Outro modelo: abre a aba
 * (arquivo ou metadados) neste editor e devolve true.
 */
async function openFromMonaco(source, resource, selectionOrPosition) {
  try {
    const sourceModel = source && typeof source.getModel === 'function' ? source.getModel() : null;
    if (sourceModel && resource && sourceModel.uri.toString() === resource.toString()) {
      if (source === editor && active) recordJumpTo(active.path, targetLine(selectionOrPosition));
      return false;
    }

    const path = pathOfUri(resource);
    if (!path) return false;
    if (isMetadataPath(path)) {
      return !!(await openMetadataTab(path, selectionOrPosition));
    }

    return !!(await openFile(path, { selection: selectionOrPosition }));
  } catch (error) {
    console.warn('abrir pelo editor', error);
    return false;
  }
}

/**
 * Editores embutidos do Monaco (o da janela "peek"): só leitura quando mostram metadados (ou quando a aba ativa é só
 * leitura). Os de metadados também se protegem sozinhos (protectMetadata); arquivos editados lá viram aba.
 */
function watchEmbeddedEditor(other) {
  if (!other || other === editor || typeof other.onDidChangeModel !== 'function') return;
  const sync = () => {
    try {
      const model = other.getModel();
      const modelPath = pathOfModel(model);
      if (!modelPath) return;
      const native = isNativeFile(modelPath);
      other.updateOptions({
        readOnly: isMetadataModel(model) || native || !!(active && active.readOnly),
        readOnlyMessage: native ? NATIVE_READ_ONLY_MESSAGE : READ_ONLY_MESSAGE,
      });
    } catch {
      // editor já descartado
    }
  };

  other.onDidChangeModel(sync);
  // O editor embutido só termina de montar as próprias opções depois do evento de criação.
  setTimeout(sync, 0);
}

function targetLine(target) {
  if (!target) return 0;
  return target.startLineNumber || target.lineNumber || 0;
}

/** Posiciona num IRange (seleciona) ou IPosition do Monaco e rola até ele. */
function revealTarget(target) {
  if (!target || !editor || !editor.getModel()) return;
  if (typeof target.endLineNumber === 'number' && typeof target.endColumn === 'number') {
    const range = new monaco.Range(target.startLineNumber, target.startColumn, target.endLineNumber, target.endColumn);
    editor.setSelection(range);
    editor.revealRangeInCenterIfOutsideViewport(range);
  } else if (typeof target.lineNumber === 'number') {
    reveal(target.lineNumber, target.column || 1);
  }
}

function completionRange(model, position, item) {
  const valid = item.replaceStartLine > 0
    && item.replaceStartLine === position.lineNumber
    && item.replaceEndLine === position.lineNumber
    && item.replaceStartColumn <= position.column
    && item.replaceEndColumn >= position.column;
  if (valid) {
    return new monaco.Range(item.replaceStartLine, item.replaceStartColumn, item.replaceEndLine, item.replaceEndColumn);
  }

  const word = model.getWordUntilPosition(position);
  return new monaco.Range(position.lineNumber, word.startColumn, position.lineNumber, Math.max(word.endColumn, position.column));
}

function registerCompletionProviders() {
  const kinds = monaco.languages.CompletionItemKind;
  const completion = monaco.languages.registerCompletionItemProvider(LANG_ID, {
    triggerCharacters: ['.'],
    provideCompletionItems: async (model, position, context, token) => {
      const tab = editableTabByModel(model);
      if (!tab || !autocompleteEnabled) return { suggestions: [] };
      flushSync(tab);
      try {
        const r = await rpc.request('lang/completions', { path: tab.path, line: position.lineNumber, column: position.column }, token);
        const suggestions = ((r && r.items) || []).map((item) => ({
          label: item.label,
          kind: kinds[item.kind] !== undefined ? kinds[item.kind] : kinds.Text,
          insertText: item.insertText || item.label,
          detail: item.detail || undefined,
          documentation: markdown(item.documentation),
          sortText: item.sortText || undefined,
          filterText: item.filterText || undefined,
          range: completionRange(model, position, item),
          __mb: item,
          __mbPath: tab.path,
        }));
        return { suggestions, incomplete: !!(r && r.isIncomplete) };
      } catch {
        return { suggestions: [] };
      }
    },
    resolveCompletionItem: async (item, token) => {
      if (!autocompleteEnabled || !item.__mb || (item.detail && item.documentation)) return item;
      try {
        const r = await rpc.request('lang/resolveCompletion', { path: item.__mbPath, item: item.__mb }, token);
        if (r) {
          if (r.detail) item.detail = r.detail;
          if (r.documentation) item.documentation = markdown(r.documentation);
        }
      } catch {
        // sem documentação: mantém o item
      }

      return item;
    },
  });

  const signature = monaco.languages.registerSignatureHelpProvider(LANG_ID, {
    signatureHelpTriggerCharacters: ['(', ','],
    signatureHelpRetriggerCharacters: [')'],
    provideSignatureHelp: async (model, position, token) => {
      const tab = editableTabByModel(model);
      if (!tab || !autocompleteEnabled) return null;
      flushSync(tab);
      try {
        const r = await rpc.request('lang/signatureHelp', { path: tab.path, line: position.lineNumber, column: position.column }, token);
        if (!r || !r.signatures || !r.signatures.length) return null;
        return {
          value: {
            signatures: r.signatures.map((s) => ({
              label: s.label,
              documentation: markdown(s.documentation),
              parameters: (s.parameters || []).map((p) => ({ label: p.label, documentation: markdown(p.documentation) })),
            })),
            activeSignature: Math.max(0, r.activeSignature || 0),
            activeParameter: Math.max(0, r.activeParameter || 0),
          },
          dispose() {},
        };
      } catch {
        return null;
      }
    },
  });

  return [completion, signature];
}

/**
 * Liga/desliga autocomplete + ajuda de assinatura. Desligado: os provedores são removidos do Monaco e nenhuma
 * requisição desses tipos é enviada (o .NET também desliga LanguageService.CompletionEnabled).
 */
export function setAutocomplete(enabled) {
  autocompleteEnabled = !!enabled;
  for (const d of completionDisposables) {
    try { d.dispose(); } catch { /* ignora */ }
  }

  completionDisposables = [];
  if (autocompleteEnabled && monaco) {
    completionDisposables = registerCompletionProviders();
  }

  if (editor) {
    editor.updateOptions(completionOptions(autocompleteEnabled));
    if (!autocompleteEnabled && editor.getModel()) {
      try {
        editor.trigger('mb', 'hideSuggestWidget', null);
        editor.trigger('mb', 'closeParameterHints', null);
      } catch {
        // widgets já fechados
      }
    }
  }
}

// ---------------------------------------------------------------- sincronização e diagnósticos

function scheduleSync(tab) {
  clearTimeout(tab.syncTimer);
  tab.syncTimer = setTimeout(() => flushSync(tab), SYNC_DELAY_MS);
}

/** Garante que o .NET tem o texto atual do editor (antes de qualquer consulta de linguagem). */
function flushSync(tab) {
  if (!tab || !tab.isCode || tab.isMetadata || tab.disposed) return;
  clearTimeout(tab.syncTimer);
  tab.syncTimer = 0;
  const version = tab.model.getVersionId();
  if (tab.syncedVersion === version) return;
  tab.syncedVersion = version;
  rpc.notify('doc/change', { path: tab.path, text: tab.model.getValue() });
}

export function flushAll() {
  for (const tab of tabs) flushSync(tab);
}

function scheduleDiagnostics(tab) {
  clearTimeout(tab.diagTimer);
  tab.diagTimer = setTimeout(() => refreshDiagnostics(tab), DIAGNOSTICS_DELAY_MS);
}

async function refreshDiagnostics(tab) {
  if (!tab.isCode || tab.isMetadata || tab.disposed) return;
  flushSync(tab);
  const version = tab.model.getVersionId();
  let list;
  try {
    list = await rpc.request('lang/diagnostics', { path: tab.path });
  } catch {
    return;
  }

  if (tab.disposed || tab.model.getVersionId() !== version) return;
  applyMarkers(tab, list || []);
  panels.setFileDiagnostics(tab.path, (list || []).filter((d) => !d.file || samePath(d.file, tab.path)));
}

const SEVERITY = { error: 8, warning: 4, info: 2, hint: 1 };

function applyMarkers(tab, list) {
  const markers = list
    .filter((d) => d.file && samePath(d.file, tab.path))
    .map((d) => {
      let endLine = d.endLine || d.startLine;
      let endColumn = d.endColumn || d.startColumn;
      if (endLine === d.startLine && endColumn <= d.startColumn) endColumn = d.startColumn + 1;
      if (endLine < d.startLine) { endLine = d.startLine; endColumn = d.startColumn + 1; }
      return {
        severity: SEVERITY[d.severity] || SEVERITY.info,
        message: d.message,
        code: d.id,
        source: d.id && d.id.startsWith('MB') ? 'ModBridge' : 'C#',
        startLineNumber: Math.max(1, d.startLine),
        startColumn: Math.max(1, d.startColumn),
        endLineNumber: Math.max(1, endLine),
        endColumn: Math.max(1, endColumn),
        tags: d.severity === 'hint' ? [1] : undefined,
      };
    });
  monaco.editor.setModelMarkers(tab.model, MARKER_OWNER, markers);
}

/** Diagnósticos do projeto inteiro (ao salvar/abrir): painel Problemas + marcadores das abas abertas. */
export async function refreshProjectDiagnostics() {
  clearTimeout(projectDiagnosticsTimer);
  if (!state.project) return;
  flushAll();
  let list;
  try {
    list = await rpc.request('lang/projectDiagnostics');
  } catch (error) {
    console.warn('diagnósticos do projeto', error);
    return;
  }

  list = list || [];
  panels.setProjectDiagnostics(list);
  for (const tab of tabs) {
    if (tab.isCode && !tab.isMetadata && !tab.disposed && tab.syncedVersion === tab.model.getVersionId()) {
      applyMarkers(tab, list);
    }
  }
}

export function scheduleProjectDiagnostics() {
  clearTimeout(projectDiagnosticsTimer);
  projectDiagnosticsTimer = setTimeout(refreshProjectDiagnostics, PROJECT_DIAGNOSTICS_DELAY_MS);
}

/** Pede ao Monaco cores novas para todos os documentos (ex.: outro arquivo mudou tipos usados aqui). */
export function refreshSemanticTokens() {
  if (semanticChanged) semanticChanged.fire();
}

// ---------------------------------------------------------------- abas

export function findTab(path) {
  const key = normKey(path);
  return tabs.find((t) => normKey(t.path) === key) || null;
}

export function getTabs() {
  return tabs.slice();
}

export function getActiveTab() {
  return active;
}

export function isDirty(tab) {
  return !!tab && !tab.disposed && !tab.isMetadata && tab.model.getAlternativeVersionId() !== tab.savedAlt;
}

export function dirtyTabs() {
  return tabs.filter(isDirty);
}

function notifyDirty() {
  const count = dirtyTabs().length;
  if (count !== lastDirtyCount) {
    lastDirtyCount = count;
    rpc.notify('app/dirty', { dirtyCount: count });
    emit('dirty', count);
  }
}

/**
 * Cria a aba. opts: dirty (já começa alterada); model (modelo que já existe, ex.: sombra editada na "peek") com
 * savedAlt (a versão "salva" dele); metadata ({title, text}: aba só leitura de metadados, sem doc/open); native (arquivo
 * do nativo usado pelo projeto: só leitura, selo "nativo"; a primeira tecla pergunta "Tornar este projeto seu?").
 */
function createTab(path, text, { dirty = false, model: existing = null, savedAlt = null, metadata = null, native = false } = {}) {
  const lang = metadata ? LANG_ID : languageFor(path);
  let model = existing;
  if (!model) {
    // Sombra deste caminho (a janela "peek" pode estar usando): adota o modelo em vez de descartá-lo.
    const shadow = takeShadow(path);
    if (shadow) {
      model = shadow.model;
      if (typeof text === 'string' && model.getValue() !== text) model.setValue(text);
    }
  }

  if (!model) {
    const uri = monaco.Uri.file(path);
    const stale = monaco.editor.getModel(uri);
    if (stale) disposeModel(stale);
    model = monaco.editor.createModel(text, lang, uri);
  }

  modelPaths.set(model.uri.toString(), path);
  const label = metadata ? metadataLabel(metadata.title, path) : null;
  const tab = {
    path,
    name: label || basename(path),
    title: label,
    model,
    lang,
    isCs: lang === LANG_ID,
    isCode: [LANG_ID, 'lua', 'typescript', 'javascript'].includes(lang),
    isMetadata: !!metadata,
    isNative: !metadata && !!native,
    readOnly: !!metadata || !!native,
    viewState: null,
    savedAlt: savedAlt !== null ? savedAlt : dirty ? -1 : model.getAlternativeVersionId(),
    syncedVersion: model.getVersionId(),
    syncTimer: 0,
    diagTimer: 0,
    disposed: false,
    listener: null,
  };

  if (tab.isMetadata) {
    tab.listener = protectMetadata(model, metadata.text);
  } else {
    tab.listener = model.onDidChangeContent(() => {
      if (tab.isCode) {
        scheduleSync(tab);
        scheduleDiagnostics(tab);
      }

      notifyDirty();
      renderTabs();
    });
  }

  tabs.push(tab);
  if (tab.isCode && !tab.isMetadata) {
    rpc.notify('doc/open', { path, text: model.getValue() });
    scheduleDiagnostics(tab);
  }

  notifyDirty();
  renderTabs();
  return tab;
}

function activate(tab) {
  if (active === tab) {
    renderTabs();
    return;
  }

  if (active && !active.disposed) {
    active.viewState = editor.saveViewState();
  }

  active = tab;
  editor.updateOptions({
    readOnly: !!(tab && tab.readOnly),
    readOnlyMessage: tab && tab.isNative ? NATIVE_READ_ONLY_MESSAGE : READ_ONLY_MESSAGE,
  });
  editor.setModel(tab ? tab.model : null);
  if (tab && tab.viewState) {
    editor.restoreViewState(tab.viewState);
  }

  showWelcome(!tab);
  renderTabs();
  emit('activeTab', tab);
  emit('cursor', tab ? editor.getPosition() : null);
}

export function activateTab(tab) {
  if (tab && tabs.includes(tab)) {
    if (tab !== active) recordJump();
    activate(tab);
    editor.focus();
  }
}

/**
 * Abre (ou mostra) um arquivo. opts: {line, column, preserveFocus}; internos: selection (IRange/IPosition do
 * Monaco), record (false = não entra no histórico Voltar/Avançar), quiet (sem aviso se falhar).
 */
export async function openFile(path, opts = {}) {
  if (isMetadataPath(path)) {
    const where = opts.selection || (opts.line ? { lineNumber: opts.line, column: opts.column || 1 } : null);
    return openMetadataTab(path, where, { record: opts.record !== false, quiet: !!opts.quiet });
  }

  let tab = findTab(path);
  if (!tab) {
    let text;
    try {
      text = (await rpc.request('fs/read', { path })).text;
    } catch (error) {
      if (!opts.quiet) dialogs.toast(`Não foi possível abrir ${basename(path)}: ${errorMessage(error)}`, 'error');
      return null;
    }

    tab = findTab(path) || createTab(path, text, { native: isNativeFile(path) });
  }

  // Salto = outro arquivo ou outra linha (explorador, Problemas, Console, F12...).
  if (opts.record !== false) recordJumpTo(tab.path, opts.line || targetLine(opts.selection));
  activate(tab);
  if (opts.selection) {
    revealTarget(opts.selection);
  } else if (opts.line) {
    reveal(opts.line, opts.column || 1);
  }

  if (!opts.preserveFocus) {
    editor.focus();
  }

  return tab;
}

// ---------------------------------------------------------------- metadados (símbolos fora do projeto)

function rememberMetadata(path) {
  const key = normKey(path);
  if (!metadataDocs.has(key)) metadataDocs.set(key, { path, title: null, text: null });
}

function isMetadataPath(path) {
  if (!path) return false;
  if (metadataDocs.has(normKey(path))) return true;
  const tab = findTab(path);
  return !!(tab && tab.isMetadata);
}

function isMetadataModel(model) {
  return isMetadataPath(pathOfModel(model));
}

/** {path, title, text} de um documento de metadados: do cache, senão lang/metadataDocument (regenera pelo caminho). */
function loadMetadata(path) {
  const key = normKey(path);
  const known = metadataDocs.get(key);
  if (known && typeof known.text === 'string') return Promise.resolve(known);
  let pending = metadataLoads.get(key);
  if (!pending) {
    const generation = metadataGeneration;
    pending = rpc.request('lang/metadataDocument', { path })
      .then((doc) => {
        if (!doc || typeof doc.text !== 'string') return null;
        const entry = { path: known ? known.path : path, title: doc.title || '', text: doc.text };
        if (generation === metadataGeneration) metadataDocs.set(key, entry);
        return entry;
      })
      .finally(() => {
        if (metadataLoads.get(key) === pending) metadataLoads.delete(key);
      });
    metadataLoads.set(key, pending);
  }

  return pending;
}

/** Nome da aba de metadados: o título do .NET (ou o nome do tipo, do caminho) + " [metadados]". */
function metadataLabel(title, path) {
  let name = (title || '').trim();
  if (!name) {
    name = basename(path).replace(/\.cs$/i, '');
    const dot = name.lastIndexOf('.');
    if (dot >= 0) name = name.slice(dot + 1);
  }

  return /\[metadados\]/i.test(name) ? name : `${name} [metadados]`;
}

/**
 * Abre (ou mostra) a aba só leitura com os metadados de um símbolo fora do projeto (API do ModBridge / .NET).
 * selectionOrPosition: IRange ou IPosition do Monaco. opts internos: record (histórico), quiet (sem aviso).
 */
export async function openMetadataTab(path, selectionOrPosition = null, { record = true, quiet = false } = {}) {
  rememberMetadata(path);
  let tab = findTab(path);
  if (!tab) {
    let doc;
    try {
      doc = await loadMetadata(path);
    } catch (error) {
      if (!quiet) dialogs.toast(`Não foi possível mostrar os metadados: ${errorMessage(error)}`, 'error');
      return null;
    }

    if (!doc) {
      if (!quiet) dialogs.toast('Não foi possível gerar os metadados deste símbolo.', 'error');
      return null;
    }

    tab = findTab(path) || createTab(path, doc.text, { metadata: doc });
  }

  if (record) recordJumpTo(tab.path, targetLine(selectionOrPosition));
  activate(tab);
  revealTarget(selectionOrPosition);
  editor.focus();
  return tab;
}

// ---------------------------------------------------------------- histórico Voltar/Avançar

function currentLocation() {
  if (!editor || !active || active.disposed) return null;
  const position = editor.getPosition();
  if (!position) return null;
  return { path: active.path, line: position.lineNumber, column: position.column };
}

/** Mesmo lugar para o histórico: mesmo caminho e mesma linha. */
function sameSpot(a, b) {
  return !!a && !!b && samePath(a.path, b.path) && a.line === b.line;
}

function pushLocation(stack, entry) {
  if (!entry || sameSpot(stack[stack.length - 1], entry)) return;
  stack.push(entry);
  if (stack.length > HISTORY_LIMIT) stack.splice(0, stack.length - HISTORY_LIMIT);
}

/** Um salto vai acontecer: guarda a posição atual em "voltar" e esquece o "avançar". */
function recordJump() {
  const here = currentLocation();
  if (replaying || !here) return;
  pushLocation(backStack, here);
  forwardStack.length = 0;
}

/** Registra o salto só se o destino for outro arquivo ou outra linha (line 0 = sem linha definida). */
function recordJumpTo(path, line) {
  const here = currentLocation();
  if (!here) return;
  if (samePath(here.path, path) && (!line || line === here.line)) return;
  recordJump();
}

/** Voltar (Ctrl+- / Alt+← / botão "voltar" do mouse). Devolve true se navegou. */
export function navigateBack() {
  return replay(backStack, forwardStack);
}

/** Avançar (Ctrl+Shift+- / Alt+→ / botão "avançar" do mouse). Devolve true se navegou. */
export function navigateForward() {
  return replay(forwardStack, backStack);
}

async function replay(from, to) {
  if (replaying || !editor) return false;
  replaying = true;
  try {
    const here = currentLocation();
    while (from.length) {
      const entry = from.pop();
      if (sameSpot(entry, here)) continue;
      // eslint-disable-next-line no-await-in-loop
      if (await goToLocation(entry)) {
        pushLocation(to, here);
        return true;
      }

      // Arquivo que não existe mais (ou metadados que não regeneram): descarta a entrada e tenta a próxima.
    }

    return false;
  } finally {
    replaying = false;
  }
}

async function goToLocation(entry) {
  const where = { lineNumber: entry.line, column: entry.column };
  if (isMetadataPath(entry.path)) {
    return !!(await openMetadataTab(entry.path, where, { record: false, quiet: true }));
  }

  return !!(await openFile(entry.path, { line: entry.line, column: entry.column, record: false, quiet: true }));
}

function renameInHistory(oldPath, newPath) {
  for (const entry of [...backStack, ...forwardStack]) {
    if (samePath(entry.path, oldPath)) entry.path = newPath;
  }
}

function forgetInHistory(path) {
  for (const stack of [backStack, forwardStack]) {
    for (let i = stack.length - 1; i >= 0; i -= 1) {
      if (samePath(stack[i].path, path)) stack.splice(i, 1);
    }
  }
}

function clearHistory() {
  backStack.length = 0;
  forwardStack.length = 0;
}

export function reveal(line, column = 1) {
  if (!editor || !editor.getModel()) return;
  const position = { lineNumber: Math.max(1, line), column: Math.max(1, column) };
  editor.setPosition(position);
  editor.revealPositionInCenterIfOutsideViewport(position);
}

function disposeTab(tab, { skipDocClose = false } = {}) {
  const index = tabs.indexOf(tab);
  if (index < 0) return;
  tabs.splice(index, 1);
  clearTimeout(tab.syncTimer);
  clearTimeout(tab.diagTimer);
  tab.disposed = true;
  if (tab.listener) tab.listener.dispose();
  if (tab.isCode && !tab.isMetadata && !skipDocClose) {
    rpc.notify('doc/close', { path: tab.path });
  }

  if (active === tab) {
    active = null;
    const next = tabs[Math.min(index, tabs.length - 1)] || null;
    activate(next);
  }

  monaco.editor.setModelMarkers(tab.model, MARKER_OWNER, []);
  disposeModel(tab.model);
  notifyDirty();
  renderTabs();
}

/** Fecha uma aba (pergunta se houver alterações). Devolve false se o usuário cancelou. */
export async function closeTab(tab, { force = false } = {}) {
  if (!tab || tab.disposed) return true;
  if (!force && isDirty(tab)) {
    const choice = await dialogs.choiceDialog({
      title: 'Alterações não salvas',
      message: `Salvar as alterações em ${tab.name}?`,
      detail: 'Se não salvar, as alterações serão perdidas.',
      buttons: [
        { label: 'Salvar', value: 'save', primary: true },
        { label: 'Não salvar', value: 'discard', danger: true },
        { label: 'Cancelar', value: 'cancel' },
      ],
    });
    if (!choice || choice === 'cancel') return false;
    if (choice === 'save' && !(await saveTab(tab))) return false;
  }

  disposeTab(tab);
  return true;
}

export async function closeActiveTab() {
  if (active) await closeTab(active);
}

/**
 * Pergunta sobre os arquivos não salvos (Salvar tudo / Descartar / Cancelar). Devolve true se pode seguir
 * (fechar projeto, abrir outro, sair).
 */
export async function confirmDiscardAll(reason) {
  const dirty = dirtyTabs();
  if (!dirty.length) return true;
  const names = dirty.map((t) => t.name).join(', ');
  const choice = await dialogs.choiceDialog({
    title: 'Alterações não salvas',
    message: `${dirty.length === 1 ? 'Há 1 arquivo' : `Há ${dirty.length} arquivos`} com alterações não salvas: ${names}.`,
    detail: reason || 'Salvar antes de continuar?',
    buttons: [
      { label: 'Salvar tudo', value: 'save', primary: true },
      { label: 'Descartar', value: 'discard', danger: true },
      { label: 'Cancelar', value: 'cancel' },
    ],
  });
  if (!choice || choice === 'cancel') return false;
  if (choice === 'save') return saveAll();
  return true;
}

/**
 * Fecha todas as abas sem perguntar (use confirmDiscardAll antes). Também descarta os modelos-sombra, o cache de
 * metadados (o .NET descarta os dele ao abrir/fechar projeto) e o histórico Voltar/Avançar.
 */
export function closeAllTabs({ skipDocClose = false } = {}) {
  for (const tab of tabs.slice()) {
    disposeTab(tab, { skipDocClose });
  }

  discardAllShadows();
  metadataDocs.clear();
  metadataLoads.clear();
  metadataGeneration += 1;
  clearHistory();
  panels.clearLanguageDiagnostics();
}

// ---------------------------------------------------------------- salvar e formatar

/** Formata uma aba C# com o Roslyn (edições num passo só do desfazer). */
export async function formatTab(tab) {
  if (!tab || !tab.isCs || tab.isMetadata || tab.disposed) return;
  flushSync(tab);
  const version = tab.model.getVersionId();
  const edits = await rpc.request('lang/format', { path: tab.path });
  if (!edits || !edits.length || tab.disposed || tab.model.getVersionId() !== version) return;
  const selections = editor.getModel() === tab.model ? editor.getSelections() : null;
  tab.model.pushStackElement();
  tab.model.pushEditOperations(selections, toEdits(edits), () => null);
  tab.model.pushStackElement();
}

/** Formatar documento (Shift+Alt+F). */
export async function formatActive() {
  if (!active || active.isMetadata) return;
  try {
    if (active.isCs) {
      await formatTab(active);
    } else {
      const action = editor.getAction('editor.action.formatDocument');
      if (action) await action.run();
    }
  } catch (error) {
    dialogs.toast(`Formatar: ${errorMessage(error)}`, 'error');
  }
}

export async function saveTab(tab) {
  if (!tab || tab.disposed) return false;
  if (tab.isMetadata || tab.isNative) return true; // só leitura: nada a salvar
  try {
    if (tab.isCs && state.settings.formatOnSave) {
      try {
        await formatTab(tab);
      } catch (error) {
        panels.log('warning', 'studio', `Formatar ao salvar falhou em ${tab.name}: ${errorMessage(error)}`);
      }
    }

    flushSync(tab);
    const alt = tab.model.getAlternativeVersionId();
    const result = await rpc.request('fs/write', { path: tab.path, text: tab.model.getValue() });
    tab.savedAlt = alt;
    notifyDirty();
    renderTabs();
    if (result && result.warning) {
      panels.log('warning', 'studio', result.warning);
      dialogs.toast(result.warning, 'warning');
    }

    if (result && result.project) {
      state.project = result.project;
      emit('project', result.project);
    }

    scheduleProjectDiagnostics();
    refreshSemanticTokens();
    return true;
  } catch (error) {
    await dialogs.errorDialog('Não foi possível salvar', errorMessage(error));
    return false;
  }
}

export async function saveActive() {
  if (active) await saveTab(active);
}

export async function saveAll() {
  let ok = true;
  for (const tab of dirtyTabs()) {
    // eslint-disable-next-line no-await-in-loop
    if (!(await saveTab(tab))) ok = false;
  }

  return ok;
}

// ---------------------------------------------------------------- mudanças de arquivos

/** Arquivo renomeado pelo Studio: a aba passa a apontar para o caminho novo (mantém texto e "sujo"). */
export function onFileRenamed(oldPath, newPath) {
  discardShadow(oldPath);
  discardShadow(newPath);
  renameInHistory(oldPath, newPath);
  const tab = findTab(oldPath);
  if (!tab || tab.isMetadata) return;
  const text = tab.model.getValue();
  const dirty = isDirty(tab);
  const wasActive = active === tab;
  const view = wasActive ? editor.saveViewState() : tab.viewState;
  const index = tabs.indexOf(tab);
  disposeTab(tab, { skipDocClose: true });
  const renamed = createTab(newPath, text, { dirty });
  tabs.splice(tabs.indexOf(renamed), 1);
  tabs.splice(Math.min(index, tabs.length), 0, renamed);
  renamed.viewState = view;
  if (wasActive) activate(renamed);
  renderTabs();
}

/** Arquivo excluído pelo Studio: fecha a aba sem perguntar. */
export function onFileDeleted(path) {
  discardShadow(path);
  forgetInHistory(path);
  const tab = findTab(path);
  if (tab && !tab.isMetadata) disposeTab(tab, { skipDocClose: true });
  panels.setFileDiagnostics(path, []);
}

/** Arquivos mudaram fora do Studio: recarrega abas sem alterações; avisa nas sujas. Sombras: descartadas. */
export async function onExternalChanges(paths) {
  for (const path of paths || []) {
    discardShadow(path);
    const tab = findTab(path);
    if (!tab || tab.isMetadata) continue;
    let text;
    try {
      // eslint-disable-next-line no-await-in-loop
      text = (await rpc.request('fs/read', { path: tab.path })).text;
    } catch {
      if (!isDirty(tab)) {
        tab.savedAlt = -1;
        notifyDirty();
        renderTabs();
        panels.log('warning', 'studio', `${tab.name} foi excluído ou movido fora do Studio. Salve para recriá-lo ou feche a aba.`);
      }

      continue;
    }

    if (tab.disposed || text === tab.model.getValue()) continue;
    if (isDirty(tab)) {
      panels.log('warning', 'studio', `${tab.name} mudou no disco, mas tem alterações não salvas aqui. Salve para sobrescrever ou feche sem salvar para recarregar.`);
      continue;
    }

    const fullRange = tab.model.getFullModelRange();
    tab.model.pushEditOperations([], [{ range: fullRange, text }], () => null);
    tab.savedAlt = tab.model.getAlternativeVersionId();
    notifyDirty();
    renderTabs();
  }

  refreshSemanticTokens();
}

// ---------------------------------------------------------------- UI das abas

function showWelcome(show) {
  if (welcomeEl) welcomeEl.hidden = !show;
}

let tabsRenderScheduled = false;

function renderTabs() {
  if (tabsRenderScheduled) return;
  tabsRenderScheduled = true;
  requestAnimationFrame(() => {
    tabsRenderScheduled = false;
    renderTabsNow();
    emit('tabs');
  });
}

function renderTabsNow() {
  if (!tabsEl) return;
  clear(tabsEl);
  const root = state.project ? state.project.directory : null;
  for (const tab of tabs) {
    const dirty = isDirty(tab);
    const el = h('div', {
      class: `tab${tab === active ? ' active' : ''}${dirty ? ' dirty' : ''}${tab.isMetadata ? ' metadata' : ''}${tab.isNative ? ' native' : ''}`,
      title: tabTooltip(tab, root),
      attrs: { role: 'tab', 'aria-selected': tab === active ? 'true' : 'false' },
      onmousedown: (event) => {
        if (event.button === 1) {
          event.preventDefault();
          closeTab(tab);
        }
      },
      onclick: () => activateTab(tab),
      oncontextmenu: (event) => {
        event.preventDefault();
        dialogs.showContextMenu(event.clientX, event.clientY, tabMenu(tab));
      },
    },
    h('span', { class: 'tab-icon', html: iconForFile(basename(tab.path)) }),
    h('span', { class: 'tab-name', text: tab.name }),
    tab.isNative ? h('span', { class: 'badge native tab-badge', text: 'nativo' }) : null,
    h('button', {
      class: 'tab-close',
      type: 'button',
      title: dirty ? 'Alterações não salvas — fechar' : 'Fechar (Ctrl+W)',
      html: icons.close,
      onclick: (event) => {
        event.stopPropagation();
        closeTab(tab);
      },
    }));
    tabsEl.appendChild(el);
    if (tab === active) {
      requestAnimationFrame(() => el.scrollIntoView({ block: 'nearest', inline: 'nearest' }));
    }
  }
}

function tabTooltip(tab, root) {
  if (tab.isMetadata) {
    return `${tab.name}\nGerado a partir dos metadados da DLL: assinaturas e documentação XML, sem o corpo dos `
      + 'métodos. Só leitura.';
  }

  const native = tab.isNative && state.project ? state.project.native : null;
  if (native && native.directory) {
    return `${relativeTo(native.directory, tab.path)}\nDo nativo "${native.title}": só leitura (atualiza com o ModBridge). `
      + 'Para editar, torne o projeto seu.';
  }

  return root ? relativeTo(root, tab.path) : tab.path;
}

function tabMenu(tab) {
  // Metadados: caminho virtual (não existe no disco), nada a salvar nem revelar.
  if (tab.isMetadata) {
    return [
      { label: 'Fechar', icon: icons.close, shortcut: 'Ctrl+W', onClick: () => closeTab(tab) },
      { label: 'Fechar as outras', onClick: () => closeOthers(tab) },
    ];
  }

  // Arquivo do nativo: só leitura (nada a salvar); "Tornar este projeto seu…" é tratado em natives.js.
  if (tab.isNative) {
    return [
      { label: 'Fechar', icon: icons.close, shortcut: 'Ctrl+W', onClick: () => closeTab(tab) },
      { label: 'Fechar as outras', onClick: () => closeOthers(tab) },
      '-',
      { label: 'Tornar este projeto seu…', icon: icons.rename, onClick: () => emit('nativeOwnRequest') },
      { label: 'Revelar no Explorer do Windows', icon: icons.reveal, onClick: () => rpc.request('app/revealInExplorer', { path: tab.path }) },
    ];
  }

  return [
    { label: 'Salvar', icon: icons.save, shortcut: 'Ctrl+S', onClick: () => saveTab(tab) },
    { label: 'Fechar', icon: icons.close, shortcut: 'Ctrl+W', onClick: () => closeTab(tab) },
    { label: 'Fechar as outras', onClick: () => closeOthers(tab) },
    '-',
    { label: 'Revelar no Explorer do Windows', icon: icons.reveal, onClick: () => rpc.request('app/revealInExplorer', { path: tab.path }) },
  ];
}

async function closeOthers(keep) {
  for (const tab of tabs.slice()) {
    if (tab !== keep) {
      // eslint-disable-next-line no-await-in-loop
      if (!(await closeTab(tab))) return;
    }
  }
}

export function focusEditor() {
  if (editor) editor.focus();
}

// ---------------------------------------------------------------- nativos ("Tornar este projeto seu")

/**
 * A tecla que tentou editar uma aba só leitura, como ação a repetir depois: {text} (caractere, Enter) ou {command}
 * (Tab, Backspace, Delete); null para atalhos (Ctrl+..., Alt+...) e teclas sem texto. AltGr (Ctrl+Alt) vale como texto.
 */
function keyAction(k) {
  if (!k || !k.key || Date.now() - k.at > 1500) return null;
  const altGr = k.ctrl && k.alt;
  if (k.meta || (!altGr && (k.ctrl || k.alt))) return null;
  if (k.key.length === 1) return { text: k.key };
  if (altGr) return null;
  switch (k.key) {
    case 'Enter': return { text: '\n' };
    case 'Tab': return { command: 'tab' };
    case 'Backspace': return { command: 'deleteLeft' };
    case 'Delete': return { command: 'deleteRight' };
    default: return null;
  }
}

/** As abas de arquivo abertas (caminho, posição/rolagem, qual está ativa), para reabrir depois de trocar os caminhos. */
export function snapshotTabs() {
  if (active && !active.disposed && editor) active.viewState = editor.saveViewState();
  return tabs
    .filter((t) => !t.isMetadata && !t.disposed)
    .map((t) => ({ path: t.path, viewState: t.viewState, active: t === active }));
}

/**
 * Reabre as abas de snapshotTabs() com os caminhos trocados por mapPath (ex.: pasta do nativo → pasta do projeto),
 * na mesma posição; a que estava ativa volta ativa. Arquivos que não abrem são pulados.
 */
export async function restoreTabs(snapshot, mapPath = (path) => path) {
  const reopened = [];
  for (const entry of snapshot || []) {
    // eslint-disable-next-line no-await-in-loop
    const tab = await openFile(mapPath(entry.path), { preserveFocus: true, record: false, quiet: true });
    if (tab) reopened.push({ tab, entry });
  }

  let target = null;
  for (const { tab, entry } of reopened) {
    tab.viewState = entry.viewState || null;
    if (entry.active) target = tab;
  }

  target = target || (reopened.length ? reopened[reopened.length - 1].tab : null);
  if (target) {
    active = null; // força o activate a restaurar a posição guardada
    activate(target);
    editor.focus();
  }
}

/** Aplica no editor ativo (editável) a tecla de keyAction(): digita o texto ou executa o comando. */
export function typeInActive(key) {
  if (!editor || !active || active.readOnly || !key) return;
  editor.focus();
  if (typeof key.text === 'string') {
    editor.trigger('keyboard', 'type', { text: key.text });
  } else if (key.command) {
    editor.trigger('keyboard', key.command, null);
  }
}
