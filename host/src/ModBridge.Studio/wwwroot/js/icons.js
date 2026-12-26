// Ícones SVG (16x16, traço em currentColor). Strings fixas e confiáveis (usadas com innerHTML).

const svg = (body, extra = '') =>
  `<svg class="icon" viewBox="0 0 16 16" width="16" height="16" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" ${extra}>${body}</svg>`;

export const icons = {
  friends: svg('<circle cx="5.5" cy="5" r="2.5"/><path d="M1 13.5a4.5 4.5 0 0 1 9 0"/><path d="M10.5 2.8a2.5 2.5 0 0 1 0 4.4M12 9.6a4.5 4.5 0 0 1 3 3.9"/>'),
  newProject: svg('<path d="M1.5 4.5v8a1 1 0 0 0 1 1h11a1 1 0 0 0 1-1v-6a1 1 0 0 0-1-1H8L6.5 3.5h-4a1 1 0 0 0-1 1z"/><path d="M10.5 8v4M8.5 10h4"/>'),
  openFolder: svg('<path d="M1.5 12.5v-8a1 1 0 0 1 1-1h4L8 5h5a1 1 0 0 1 1 1v1"/><path d="M1.5 12.5 3.2 7.8a1 1 0 0 1 .95-.65H14.6a.6.6 0 0 1 .56.8l-1.6 4.4a1 1 0 0 1-.95.65H2.5a1 1 0 0 1-1-1z"/>'),
  recent: svg('<circle cx="8" cy="8" r="6"/><path d="M8 4.5V8l2.5 1.5"/>'),
  examples: svg('<path d="M2 3h4.5A1.5 1.5 0 0 1 8 4.5V14a1.5 1.5 0 0 0-1.5-1.5H2z"/><path d="M14 3H9.5A1.5 1.5 0 0 0 8 4.5V14a1.5 1.5 0 0 1 1.5-1.5H14z"/>'),
  newFile: svg('<path d="M9 1.5H4a1 1 0 0 0-1 1v11a1 1 0 0 0 1 1h8a1 1 0 0 0 1-1V5.5z"/><path d="M9 1.5v4h4M8 8v4M6 10h4"/>'),
  file: svg('<path d="M9 1.5H4a1 1 0 0 0-1 1v11a1 1 0 0 0 1 1h8a1 1 0 0 0 1-1V5.5z"/><path d="M9 1.5v4h4"/>'),
  save: svg('<path d="M2.5 2.5h9l2 2v9h-11z"/><path d="M5 2.5v3.5h5V2.5M4.5 13.5V9.5h7v4"/>'),
  saveAll: svg('<path d="M4.5 1.5h8l2 2v8"/><path d="M1.5 4.5h8l2 2v8h-10z"/><path d="M3.5 4.5v2.5h4V4.5M3.5 14.5v-3h6v3"/>'),
  format: svg('<path d="M2 3.5h12M2 6.5h8M2 9.5h12M2 12.5h8"/>'),
  run: svg('<path d="M4.5 2.5v11l9-5.5z" fill="currentColor" stroke="none"/>'),
  stop: svg('<rect x="3.5" y="3.5" width="9" height="9" rx="1" fill="currentColor" stroke="none"/>'),
  reload: svg('<path d="M13.5 8a5.5 5.5 0 1 1-1.6-3.9"/><path d="M13.5 2.5v3h-3"/>'),
  settings: svg('<circle cx="8" cy="8" r="2.2"/><path d="M8 1.5v1.8M8 12.7v1.8M14.5 8h-1.8M3.3 8H1.5M12.6 3.4l-1.3 1.3M4.7 11.3l-1.3 1.3M12.6 12.6l-1.3-1.3M4.7 4.7 3.4 3.4"/>'),
  theme: svg('<path d="M13.5 9.5A5.5 5.5 0 0 1 6.5 2.5a5.5 5.5 0 1 0 7 7z"/>'),
  close: svg('<path d="M4 4l8 8M12 4l-8 8"/>'),
  chevronRight: svg('<path d="M6 3.5 10.5 8 6 12.5"/>'),
  chevronDown: svg('<path d="M3.5 6 8 10.5 12.5 6"/>'),
  folder: svg('<path d="M1.5 4.5v8a1 1 0 0 0 1 1h11a1 1 0 0 0 1-1v-6a1 1 0 0 0-1-1H8L6.5 3.5h-4a1 1 0 0 0-1 1z"/>'),
  main: svg('<path d="M8 1.8l1.9 3.9 4.3.6-3.1 3 .7 4.2L8 11.5l-3.8 2 .7-4.2-3.1-3 4.3-.6z"/>'),
  events: svg('<path d="M9 1.5 3.5 9H8l-1 5.5L12.5 7H8z"/>'),
  sync: svg('<path d="M2 8h10M9 4.5 12.5 8 9 11.5"/><path d="M14 3.5v9"/>'),
  async: svg('<circle cx="8" cy="8" r="6"/><path d="M8 4.5V8h3"/><path d="M12.5 2.5l1 1"/>'),
  connections: svg('<path d="M5.5 10.5 3 13M10.5 5.5 13 3"/><path d="M4.5 7.5l4 4 1.3-1.3a2.8 2.8 0 0 0-4-4z"/><path d="M11.5 8.5l-4-4-1.3 1.3"/><path d="M6.8 9.2 5.5 10.5M9.2 6.8l1.3-1.3"/>'),
  shared: svg('<rect x="1.5" y="8.5" width="6" height="5" rx="1"/><rect x="8.5" y="8.5" width="6" height="5" rx="1"/><rect x="5" y="2.5" width="6" height="5" rx="1"/>'),
  other: svg('<path d="M1.5 4.5v8a1 1 0 0 0 1 1h11a1 1 0 0 0 1-1v-6a1 1 0 0 0-1-1H8L6.5 3.5h-4a1 1 0 0 0-1 1z"/><circle cx="5.5" cy="9.5" r=".5" fill="currentColor"/><circle cx="8" cy="9.5" r=".5" fill="currentColor"/><circle cx="10.5" cy="9.5" r=".5" fill="currentColor"/>'),
  csharp: svg('<path d="M10 4.5a4 4 0 1 0 0 7"/><path d="M11 6.5v3M13 6.5v3M10 7.3h4M10 8.7h4"/>'),
  json: svg('<path d="M5.5 2.5c-1.5 0-2 .7-2 2v1.5c0 1-.5 1.5-1.5 2 1 .5 1.5 1 1.5 2v1.5c0 1.3.5 2 2 2M10.5 2.5c1.5 0 2 .7 2 2v1.5c0 1 .5 1.5 1.5 2-1 .5-1.5 1-1.5 2v1.5c0 1.3-.5 2-2 2"/>'),
  markdown: svg('<rect x="1.5" y="3.5" width="13" height="9" rx="1"/><path d="M4 10.5v-5l2 2.5 2-2.5v5M10.5 5.5v5M9 9l1.5 1.5L12 9"/>'),
  project: svg('<rect x="2" y="2" width="12" height="12" rx="2"/><path d="M5 6h6M5 8.5h6M5 11h3.5"/>'),
  error: svg('<circle cx="8" cy="8" r="6"/><path d="M6 6l4 4M10 6l-4 4"/>'),
  warning: svg('<path d="M8 2 14.5 13.5h-13z"/><path d="M8 6.5v3.2M8 11.6v.1"/>'),
  info: svg('<circle cx="8" cy="8" r="6"/><path d="M8 7.3v4M8 5v.1"/>'),
  plug: svg('<path d="M6 1.5v3M10 1.5v3M4 4.5h8v3a4 4 0 0 1-8 0zM8 11.5v3"/>'),
  pause: svg('<path d="M5.5 3.5v9M10.5 3.5v9" stroke-width="2"/>'),
  play: svg('<path d="M4.5 2.5v11l9-5.5z"/>'),
  trash: svg('<path d="M2.5 4h11M6 4V2.5h4V4M4 4l.7 9.5h6.6L12 4"/>'),
  search: svg('<circle cx="7" cy="7" r="4.5"/><path d="M10.5 10.5 14 14"/>'),
  refresh: svg('<path d="M13.5 8a5.5 5.5 0 1 1-1.6-3.9"/><path d="M13.5 2.5v3h-3"/>'),
  collapse: svg('<path d="M3 3.5h10M5 7l3 3 3-3"/>'),
  action: svg('<path d="M3.5 2.5v11l9-5.5z"/><path d="M1.5 8h2"/>'),
  reveal: svg('<path d="M1.5 4.5v8a1 1 0 0 0 1 1h5"/><path d="M1.5 4.5a1 1 0 0 1 1-1h4L8 5h5a1 1 0 0 1 1 1v2"/><circle cx="11.5" cy="11.5" r="2.5"/><path d="M13.3 13.3l1.4 1.4"/>'),
  rename: svg('<path d="M2.5 13.5h3l7.5-7.5-3-3-7.5 7.5z"/><path d="M8.5 4.5l3 3"/>'),
  check: svg('<path d="M3 8.5l3 3 7-7"/>'),
  gamepad: svg('<path d="M4.5 4.5h7a3 3 0 0 1 2.9 2.3l.6 3.2a1.8 1.8 0 0 1-3.2 1.4L10.5 10h-5l-1.3 1.4A1.8 1.8 0 0 1 1 10l.6-3.2a3 3 0 0 1 2.9-2.3z"/><path d="M5 6.5v2M4 7.5h2"/><circle cx="10.5" cy="7" r=".5" fill="currentColor"/><circle cx="11.8" cy="8.2" r=".5" fill="currentColor"/>'),
  background: svg('<rect x="1.5" y="2.5" width="13" height="9" rx="1"/><path d="M5.5 14h5M8 11.5V14"/><path d="M6.5 5.5v3l2.5-1.5z" fill="currentColor"/>'),
  brain: svg('<path d="M8 3.2A2.2 2.2 0 0 0 4.3 3.6 2 2 0 0 0 2.6 6.4a2.3 2.3 0 0 0 .2 3.7 2.2 2.2 0 0 0 2.6 2.7A2 2 0 0 0 8 13.5z"/><path d="M8 3.2a2.2 2.2 0 0 1 3.7.4 2 2 0 0 1 1.7 2.8 2.3 2.3 0 0 1-.2 3.7 2.2 2.2 0 0 1-2.6 2.7A2 2 0 0 1 8 13.5"/><path d="M5.2 6.5c.8 0 1.3.5 1.3 1.3M10.8 6.5c-.8 0-1.3.5-1.3 1.3M5.5 10c.7-.2 1.2-.7 1.3-1.4M10.5 10c-.7-.2-1.2-.7-1.3-1.4"/>'),
  ai: svg('<path d="M7 1.5l1.4 3.6L12 6.5 8.4 7.9 7 11.5 5.6 7.9 2 6.5l3.6-1.4z"/><path d="M12.2 9.8l.6 1.5 1.5.6-1.5.6-.6 1.5-.6-1.5-1.5-.6 1.5-.6z"/>'),
  reflex: svg('<path d="M9.2 1.5 3.5 9h4l-1 5.5L12.5 7h-4z"/>'),
  chip: svg('<rect x="4" y="4" width="8" height="8" rx="1"/><path d="M6 1.5V4M10 1.5V4M6 12v2.5M10 12v2.5M1.5 6H4M1.5 10H4M12 6h2.5M12 10h2.5"/>'),
  // Nativo: caixa lacrada (projeto pronto que vem com o app).
  native: svg('<path d="M8 1.5 14 4.5v7L8 14.5 2 11.5v-7z"/><path d="M2 4.5 8 7.5l6-3M8 7.5v7"/>'),
  // Memória dos personagens: um "banco" (cilindro).
  memory: svg('<ellipse cx="8" cy="3.8" rx="5" ry="2"/><path d="M3 3.8v8.4c0 1.1 2.2 2 5 2s5-.9 5-2V3.8"/><path d="M3 8c0 1.1 2.2 2 5 2s5-.9 5-2"/>'),
  // Aprendizado (reflexos): curva subindo.
  learning: svg('<path d="M1.5 14h13"/><path d="M2.5 11.5 6 8l2.5 2.5 5-5.5"/><path d="M10.5 5h3v3"/>'),
  // Dados do personagem (memória + aprendizado + estado).
  character: svg('<circle cx="8" cy="5" r="2.8"/><path d="M2.5 14.5c.6-3 2.8-4.6 5.5-4.6s4.9 1.6 5.5 4.6"/>'),
  // Painel de baixo: maximizar (ocupa a área do editor) / restaurar.
  maximize: svg('<rect x="2.5" y="2.5" width="11" height="11" rx="1"/><path d="M2.5 5.5h11"/>'),
  restore: svg('<rect x="2.5" y="5.5" width="8" height="8" rx="1"/><path d="M5.5 5.5v-2a1 1 0 0 1 1-1h6a1 1 0 0 1 1 1v6a1 1 0 0 1-1 1h-2"/>'),
  microphone: svg('<rect x="5.8" y="1.5" width="4.4" height="7.5" rx="2.2"/><path d="M3.5 7.5a4.5 4.5 0 0 0 9 0M8 12v2.5M5.5 14.5h5"/>'),
  // Opções sem código: controles deslizantes.
  options: svg('<path d="M2 4h7M12 4h2M2 8h2M7 8h7M2 12h8M13 12h1"/><circle cx="10.5" cy="4" r="1.5"/><circle cx="5.5" cy="8" r="1.5"/><circle cx="11.5" cy="12" r="1.5"/>'),
};

/** Ícone para um grupo (tipo de pasta-padrão) ou extensão de arquivo. */
export function iconForGroup(group) {
  switch (group) {
    case 'main': return icons.main;
    case 'events': return icons.events;
    case 'sync-actions': return icons.sync;
    case 'async-actions': return icons.async;
    case 'brains': return icons.brain;
    case 'reflexes': return icons.reflex;
    case 'connections': return icons.connections;
    case 'shared': return icons.shared;
    default: return icons.other;
  }
}

export function iconForFile(name) {
  const lower = (name || '').toLowerCase();
  if (/\.(cs|lua|ts|js)$/.test(lower)) return icons.csharp;
  if (lower.endsWith('.json')) return icons.json;
  if (lower.endsWith('.md')) return icons.markdown;
  return icons.file;
}

/** Ícone por tipo de modelo (ProjectTemplates): main, event, sync-action, async-action, brain, connection, shared. */
export function iconForKind(kind) {
  switch (kind) {
    case 'main': return icons.main;
    case 'event': return icons.events;
    case 'sync-action': return icons.sync;
    case 'async-action': return icons.async;
    case 'brain': return icons.brain;
    case 'reflex': return icons.reflex;
    case 'connection': return icons.connections;
    case 'shared': return icons.shared;
    default: return icons.file;
  }
}
