// Lua e TypeScript no editor. Os tipos vêm do .NET (lang/types), gerados a partir do SDK: o TypeScript do Monaco faz o resto; para
// Lua, este arquivo lê as anotações do modbridge.lua e oferece nomes e ajuda.

import * as rpc from './rpc.js';

const API_URI = 'file:///modbridge.d.ts';
let api = '';
let lua = null;

/** Prepara as duas linguagens. enabled() = autocompletar ligado. */
export async function initScriptLanguages(monaco, enabled) {
  const ts = monaco.typescript || monaco.languages.typescript;
  const options = {
    target: ts.ScriptTarget.ESNext,
    module: ts.ModuleKind.ESNext,
    moduleResolution: ts.ModuleResolutionKind.NodeJs,
    lib: ['es2023'], // sem DOM nem Node: o que não existe no motor aparece como erro
    types: [],
    strict: true,
    noEmit: true,
    allowJs: true,
    allowNonTsExtensions: true,
  };
  for (const defaults of [ts.typescriptDefaults, ts.javascriptDefaults]) {
    defaults.setCompilerOptions(options);
    defaults.setEagerModelSync(true);
  }

  registerLua(monaco, enabled);
  try {
    const types = await rpc.request('lang/types');
    api = types.typeScript;
    lua = parseLua(types.lua);
    setLibs(monaco, []);
  } catch (error) {
    console.warn('tipos do ModBridge', error);
  }
}

function setLibs(monaco, files) {
  const ts = monaco.typescript || monaco.languages.typescript;
  const libs = [{ content: api, filePath: API_URI }, ...files];
  ts.typescriptDefaults.setExtraLibs(libs);
  ts.javascriptDefaults.setExtraLibs(libs);
}

let loading = 0;

/** Os arquivos do projeto que não estão abertos também contam nos imports. */
export async function loadProjectSources(monaco, info) {
  const turn = ++loading;
  const files = info && info.language === 'typescript'
    ? (info.files || []).filter((f) => /\.(ts|js)$/i.test(f.name) && !/\.d\.ts$/i.test(f.name))
    : [];
  const libs = [];
  for (const file of files) {
    try {
      const r = await rpc.request('fs/read', { path: file.path });
      libs.push({ content: r.text, filePath: monaco.Uri.file(file.path).toString() });
    } catch {
      // arquivo que sumiu: fica sem os tipos dele
    }

    if (turn !== loading) return;
  }

  if (api) setLibs(monaco, libs);
}

// ---------------------------------------------------------------- Lua

/** modbridge.lua → Map(classe → Map(membro → {name, type, detail, doc, call})). */
export function parseLua(text) {
  const classes = new Map();
  let doc = [];
  let returns = '';
  let current = null;
  const get = (name) => {
    if (!classes.has(name)) classes.set(name, new Map());
    return classes.get(name);
  };

  for (const line of text.split(/\r?\n/)) {
    let m;
    if ((m = /^---@class (\w+)/.exec(line))) {
      current = get(m[1]);
      doc = [];
    } else if ((m = /^---@field (\w+)\??\s+(.*)$/.exec(line)) && current) {
      const { type, rest } = splitType(m[2]);
      current.set(m[1], { name: m[1], type: plainType(type), detail: type, doc: rest, call: type.startsWith('fun(') });
    } else if ((m = /^---@return (.+)$/.exec(line))) {
      returns = m[1];
    } else if (line.startsWith('---@')) {
      // parâmetros e sobrecargas: a assinatura basta
    } else if (line.startsWith('---')) {
      doc.push(line.slice(3).trim());
    } else if ((m = /^function (\w+)\.(\w+)\((.*)\) end$/.exec(line))) {
      get(m[1]).set(m[2], { name: m[2], type: plainType(returns), detail: `(${m[3]})${returns ? ': ' + returns : ''}`, doc: doc.join(' '), call: true });
      doc = [];
      returns = '';
    } else {
      doc = [];
      returns = '';
    }
  }

  return classes;
}

/** Separa o tipo (que pode ter espaços dentro de parênteses e chaves) do comentário. */
function splitType(text) {
  let depth = 0;
  for (let i = 0; i < text.length; i++) {
    const c = text[i];
    if ('({<'.includes(c)) depth++;
    else if (')}>'.includes(c)) depth--;
    else if (c === ' ' && depth === 0 && !/[:,|]$/.test(text.slice(0, i))) return { type: text.slice(0, i), rest: text.slice(i + 1) };
  }

  return { type: text, rest: '' };
}

function plainType(type) {
  if (type.startsWith('fun(')) return '';
  return type.replace(/\|nil$/, '');
}

const PARAMETERS = { ctx: 'Ctx', e: 'GameEvent', p: 'Perception', r: 'ReflexBuilder', cycle: 'BrainCycle' };

/** O tipo de uma cadeia "ctx.session.player" no texto até o cursor. */
export function resolveLua(classes, before, chain, depth = 0) {
  const parts = chain.replace(/\((?:[^()]|\([^()]*\))*\)/g, '').split(/[.:]/).map((s) => s.trim());
  const first = parts.shift();
  let type = PARAMETERS[first] || '';
  if (/\bfor\b/.test(before)) {
    const loop = [...before.matchAll(new RegExp(`for\\s+\\w+\\s*,\\s*${first}\\s+in\\s+i?pairs\\((${CHAIN})\\)`, 'g'))].pop();
    if (loop && depth < 5) type = resolveLua(classes, before.slice(0, loop.index), loop[1], depth + 1).replace(/^\((.*)\)\[\]$/, '$1').replace(/\[\]$/, '');
  }

  const local = [...before.matchAll(new RegExp(`(?:local\\s+|^\\s*)${first}\\s*=\\s*(${CHAIN})`, 'gm'))].pop();
  if (local && depth < 5) type = resolveLua(classes, before.slice(0, local.index), local[1], depth + 1) || type;
  for (const part of parts) {
    const index = /^(\w+)\s*(\[.*\])?$/.exec(part);
    const member = index && classes.get(type) && classes.get(type).get(index[1]);
    if (!member) return '';
    type = index[2] ? member.type.replace(/\[\]$/, '') : member.type;
  }

  return type;
}

const CHAIN = '[A-Za-z_]\\w*(?:\\s*[.:]\\s*\\w+|\\((?:[^()\\n]|\\([^()\\n]*\\))*\\)|\\[[^\\]\\n]*\\])*';
const CHAIN_BEFORE_DOT = new RegExp(`(${CHAIN})\\s*[.:]\\s*\\w*$`);

function registerLua(monaco, enabled) {
  const upTo = (model, position) => model.getValueInRange({ startLineNumber: 1, startColumn: 1, endLineNumber: position.lineNumber, endColumn: position.column });

  monaco.languages.registerCompletionItemProvider('lua', {
    triggerCharacters: ['.', ':'],
    provideCompletionItems: (model, position) => {
      if (!lua || !enabled()) return { suggestions: [] };
      const before = upTo(model, position);
      const word = model.getWordUntilPosition(position);
      const range = new monaco.Range(position.lineNumber, word.startColumn, position.lineNumber, position.column);
      const chain = CHAIN_BEFORE_DOT.exec(before.slice(before.lastIndexOf('\n') + 1));
      const kinds = monaco.languages.CompletionItemKind;
      const members = chain ? lua.get(resolveLua(lua, before, chain[1])) : componentFields(before);
      return {
        suggestions: [...(members || new Map()).values()].map((m) => ({
          label: m.name,
          kind: m.call ? kinds.Method : kinds.Field,
          insertText: m.name,
          detail: m.detail,
          documentation: m.doc || undefined,
          range,
        })),
      };
    },
  });

  monaco.languages.registerHoverProvider('lua', {
    provideHover: (model, position) => {
      const word = model.getWordAtPosition(position);
      if (!lua || !word) return null;
      const before = upTo(model, { lineNumber: position.lineNumber, column: word.endColumn });
      const chain = CHAIN_BEFORE_DOT.exec(before.slice(before.lastIndexOf('\n') + 1));
      const members = chain && lua.get(resolveLua(lua, before, chain[1]));
      const member = members && members.get(word.word);
      if (!member) return null;
      return {
        range: new monaco.Range(position.lineNumber, word.startColumn, position.lineNumber, word.endColumn),
        contents: [{ value: '```lua\n' + member.name + (member.call ? '' : ': ') + member.detail + '\n```' }, ...(member.doc ? [{ value: member.doc }] : [])],
      };
    },
  });
}

/** No começo de uma linha dentro de component({ ... }): os campos do componente. */
function componentFields(before) {
  const line = before.slice(before.lastIndexOf('\n') + 1);
  return /^\s*\w*$/.test(line) && /component\s*\(\s*\{/.test(before) ? lua.get('Component') : null;
}
