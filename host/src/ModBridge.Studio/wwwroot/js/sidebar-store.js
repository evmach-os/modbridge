// Onde a escolha da barra lateral fica guardada, uma por modo (ver sidebarNarrow em pages.js).

import { state } from './state.js';
import { storageGet, storageSet } from './util.js';

const key = () => `mb.sidebar.${state.mode}`;
const read = () => storageGet(key(), null) || {};

export const sidebarStore = {
  choice: () => read().choice || 'auto',
  override: () => read().override || {},
  save: (choice, override) => storageSet(key(), { choice, override }),
};
