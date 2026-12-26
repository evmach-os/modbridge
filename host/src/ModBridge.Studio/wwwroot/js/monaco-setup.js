// Monaco 0.58.0, build AMD (monaco/vs/loader.js + vs/editor/editor.main), servido localmente.
// Linguagem própria "csharp-mb": SEM tokenizador léxico (Monarch) — as cores vêm só dos semantic tokens do Roslyn
// (STUDIO-CONTRACTS §3) —, mas COM configuração de linguagem (comentários, colchetes, pares, indentação, Enter).

export const LANG_ID = 'csharp-mb';
export const THEME_DARK = 'mb-dark';
export const THEME_LIGHT = 'mb-light';

/** Carrega o Monaco pelo loader AMD (window.require, definido por monaco/vs/loader.js). */
export function loadMonaco() {
  return new Promise((resolve, reject) => {
    const amdRequire = window.require;
    if (!amdRequire || typeof amdRequire.config !== 'function') {
      reject(new Error('O carregador do Monaco (monaco/vs/loader.js) não foi encontrado. Recompile o ModBridge.Studio: o build baixa o Monaco na primeira vez.'));
      return;
    }

    amdRequire.config({ paths: { vs: 'monaco/vs' } });
    amdRequire(
      ['vs/editor/editor.main'],
      () => {
        if (window.monaco && window.monaco.editor) {
          resolve(window.monaco);
        } else {
          reject(new Error('O Monaco carregou, mas a API global (window.monaco) não apareceu.'));
        }
      },
      (error) => reject(error instanceof Error ? error : new Error(String((error && error.message) || error))),
    );
  });
}

/** Registra a linguagem C# do Studio (sem tokenizador; cores = semantic tokens). */
export function registerCSharp(monaco) {
  monaco.languages.register({ id: LANG_ID, aliases: ['C# (ModBridge)', 'csharp-mb'] });

  const { IndentAction } = monaco.languages;
  monaco.languages.setLanguageConfiguration(LANG_ID, {
    wordPattern: /(-?\d*\.\d\w*)|([^`~!@#$%^&*()\-=+[{\]}\\|;:'",.<>\/?\s]+)/g,
    comments: {
      lineComment: '//',
      blockComment: ['/*', '*/'],
    },
    brackets: [
      ['{', '}'],
      ['[', ']'],
      ['(', ')'],
    ],
    autoClosingPairs: [
      { open: '{', close: '}' },
      { open: '[', close: ']' },
      { open: '(', close: ')' },
      { open: '"', close: '"' },
      { open: "'", close: "'" },
      { open: '/*', close: ' */' },
    ],
    surroundingPairs: [
      { open: '{', close: '}' },
      { open: '[', close: ']' },
      { open: '(', close: ')' },
      { open: '<', close: '>' },
      { open: '"', close: '"' },
      { open: "'", close: "'" },
    ],
    autoCloseBefore: ';:.,=}])> \n\t',
    indentationRules: {
      // Aumenta depois de uma linha que termina abrindo { ( [ (fora de comentário de linha).
      increaseIndentPattern: /^((?!\/\/).)*(\{[^}"'`]*|\([^)"'`]*|\[[^\]"'`]*)$/,
      // Diminui numa linha que começa fechando } ) ].
      decreaseIndentPattern: /^((?!.*?\/\*).*\*\/)?\s*[}\])].*$/,
      // Próxima linha recuada depois de if/else/for/foreach/while sem chaves.
      indentNextLinePattern: /^\s*(((else\s+)?if|for|foreach|while|using|lock)\s*\(.*\)\s*|else\s*)$/,
    },
    onEnterRules: [
      // /// comentário de documentação: continua com ///
      { beforeText: /^\s*\/\/\/.*$/, action: { indentAction: IndentAction.None, appendText: '/// ' } },
      // /** | */
      {
        beforeText: /^\s*\/\*\*(?!\/)([^*]|\*(?!\/))*$/,
        afterText: /^\s*\*\/$/,
        action: { indentAction: IndentAction.IndentOutdent, appendText: ' * ' },
      },
      // /** ...
      { beforeText: /^\s*\/\*\*(?!\/)([^*]|\*(?!\/))*$/, action: { indentAction: IndentAction.None, appendText: ' * ' } },
      // linha do meio de um bloco /* * ...
      { beforeText: /^(\t|( {2})+) \*( ([^*]|\*(?!\/))*)?$/, action: { indentAction: IndentAction.None, appendText: '* ' } },
      // fim de bloco */
      { beforeText: /^(\t|( {2})+) \*\/\s*$/, action: { indentAction: IndentAction.None, removeText: 1 } },
      // case X: / default:
      { beforeText: /^\s*(case\s+.+|default)\s*:\s*$/, action: { indentAction: IndentAction.Indent } },
    ],
    folding: {
      markers: {
        start: /^\s*#region\b/,
        end: /^\s*#endregion\b/,
      },
    },
  });
}

// Paleta "estilo Visual Studio" por tipo de token da legenda (STUDIO-CONTRACTS §3).
const PALETTE = {
  dark: {
    keyword: '569CD6',
    controlKeyword: 'C586C0',
    namespace: 'C8C8C8',
    class: '4EC9B0',
    record: '4EC9B0',
    struct: '86C691',
    interface: 'B8D7A3',
    enum: 'B8D7A3',
    enumMember: '4FC1FF',
    delegate: '4EC9B0',
    typeParameter: 'B8D7A3',
    method: 'DCDCAA',
    extensionMethod: 'DCDCAA',
    property: '9CDCFE',
    field: '9CDCFE',
    event: 'DCDCAA',
    parameter: '9CDCFE',
    variable: '9CDCFE',
    constant: '4FC1FF',
    label: 'C8C8C8',
    string: 'CE9178',
    stringEscape: 'D7BA7D',
    number: 'B5CEA8',
    comment: '6A9955',
    xmlDoc: '608B4E',
    operator: 'D4D4D4',
    preprocessor: '9B9B9B',
    excluded: '7A7A7A',
    // nomes extras que a legenda pode trazer
    type: '4EC9B0',
    function: 'DCDCAA',
    regexp: 'D16969',
    punctuation: 'D4D4D4',
    text: 'D4D4D4',
  },
  light: {
    keyword: '0000FF',
    controlKeyword: '8F08C4',
    namespace: '000000',
    class: '2B91AF',
    record: '2B91AF',
    struct: '2B91AF',
    interface: '2B91AF',
    enum: '2B91AF',
    enumMember: '0070C1',
    delegate: '2B91AF',
    typeParameter: '2B91AF',
    method: '74531F',
    extensionMethod: '74531F',
    property: '001080',
    field: '001080',
    event: '74531F',
    parameter: '1F377F',
    variable: '1F377F',
    constant: '0070C1',
    label: '000000',
    string: 'A31515',
    stringEscape: 'B776FB',
    number: '098658',
    comment: '008000',
    xmlDoc: '808080',
    operator: '000000',
    preprocessor: '808080',
    excluded: 'A0A0A0',
    type: '2B91AF',
    function: '74531F',
    regexp: '811F3F',
    punctuation: '000000',
    text: '000000',
  },
};

const ITALIC = new Set(['xmlDoc']);

/** Define os temas mb-dark / mb-light com uma regra para cada tipo da legenda. */
export function defineThemes(monaco, legend) {
  const types = new Set([...Object.keys(PALETTE.dark).filter((t) => !['type', 'function', 'regexp', 'punctuation', 'text'].includes(t))]);
  for (const t of (legend && legend.tokenTypes) || []) {
    types.add(t);
  }

  const rules = (palette, fallback) => {
    const list = [{ token: '', foreground: fallback }];
    for (const type of types) {
      const color = palette[type];
      if (color) {
        list.push({ token: type, foreground: color, fontStyle: ITALIC.has(type) ? 'italic' : '' });
      }
    }

    return list;
  };

  monaco.editor.defineTheme(THEME_DARK, {
    base: 'vs-dark',
    inherit: true,
    semanticHighlighting: true,
    rules: rules(PALETTE.dark, 'D4D4D4'),
    colors: {
      'editor.background': '#1E1E1E',
      'editor.foreground': '#D4D4D4',
      'editorLineNumber.foreground': '#858585',
      'editorLineNumber.activeForeground': '#C6C6C6',
      'editor.lineHighlightBackground': '#2A2D2E',
      'editor.selectionBackground': '#264F78',
      'editor.inactiveSelectionBackground': '#3A3D41',
      'editorCursor.foreground': '#AEAFAD',
      'editorWhitespace.foreground': '#404040',
      'editorIndentGuide.background1': '#404040',
      'editorIndentGuide.activeBackground1': '#707070',
      'editorBracketMatch.background': '#0064001A',
      'editorBracketMatch.border': '#888888',
      'editorGutter.background': '#1E1E1E',
      'editorWidget.background': '#252526',
      'editorSuggestWidget.background': '#252526',
      'editorHoverWidget.background': '#252526',
    },
  });

  monaco.editor.defineTheme(THEME_LIGHT, {
    base: 'vs',
    inherit: true,
    semanticHighlighting: true,
    rules: rules(PALETTE.light, '000000'),
    colors: {
      'editor.background': '#FFFFFF',
      'editor.foreground': '#000000',
      'editorLineNumber.foreground': '#2B91AF',
      'editorLineNumber.activeForeground': '#0B216F',
      'editor.lineHighlightBackground': '#F3F3F3',
      'editor.selectionBackground': '#ADD6FF',
      'editor.inactiveSelectionBackground': '#E5EBF1',
      'editorCursor.foreground': '#000000',
      'editorWhitespace.foreground': '#D3D3D3',
      'editorIndentGuide.background1': '#D3D3D3',
      'editorIndentGuide.activeBackground1': '#939393',
      'editorBracketMatch.background': '#0064001A',
      'editorBracketMatch.border': '#B9B9B9',
      'editorGutter.background': '#FFFFFF',
    },
  });
}

export function themeFor(theme) {
  return theme === 'light' ? THEME_LIGHT : THEME_DARK;
}

/** Linguagem do Monaco para um arquivo. */
export function languageFor(path) {
  const lower = (path || '').toLowerCase();
  if (lower.endsWith('.cs')) return LANG_ID;
  if (lower.endsWith('.ts')) return 'typescript';
  if (lower.endsWith('.js')) return 'javascript';
  if (lower.endsWith('.lua')) return 'lua';
  if (lower.endsWith('.json')) return 'json';
  if (lower.endsWith('.md')) return 'markdown';
  return 'plaintext';
}
