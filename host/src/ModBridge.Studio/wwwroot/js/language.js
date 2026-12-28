// A linguagem preferida (C#, Lua ou TypeScript): a mesma em Exemplos, Novo projeto e Ajustes.

import { storageGet, storageSet } from './util.js';
import { emit } from './state.js';

export const LANGUAGES = [['csharp', 'C#'], ['lua', 'Lua'], ['typescript', 'TypeScript']];
const KEY = 'mb.language';

export function languageName(id) {
  return (LANGUAGES.find(([key]) => key === id) || [id, id])[1];
}

export function preferredLanguage() {
  const saved = storageGet(KEY, 'csharp');
  return LANGUAGES.some(([id]) => id === saved) ? saved : 'csharp';
}

export function setPreferredLanguage(id) {
  if (id === preferredLanguage()) return;
  storageSet(KEY, id);
  emit('language', id);
}
