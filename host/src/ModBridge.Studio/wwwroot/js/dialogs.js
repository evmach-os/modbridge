// Diálogos modais, menu de contexto e avisos (toasts).

import * as rpc from './rpc.js';
import { state, on } from './state.js';
import { icons, iconForKind } from './icons.js';
import { h, clear, errorMessage, isIdentifier, toClassName, storageGet, storageSet, dirname, basename } from './util.js';

let openCount = 0;

export function isModalOpen() {
  return openCount > 0;
}

/**
 * Modal genérico. buttons: [{label, value, primary, danger, validate}] — validate (pode ser async) devolve
 * false (fica aberto), uma string (mensagem de erro, fica aberto) ou qualquer outra coisa (fecha).
 * `value` pode ser função (avaliada ao fechar). Esc/fechar = cancelValue.
 */
export function modal({ title, body, buttons, width, cancelValue = null, onOpen, className }) {
  return new Promise((resolve) => {
    const root = document.getElementById('modal-root') || document.body;
    const previousFocus = document.activeElement;
    let closed = false;
    let busy = false;

    const errorEl = h('div', { class: 'modal-error', attrs: { role: 'alert' } });
    const list = buttons && buttons.length ? buttons : [{ label: 'OK', value: true, primary: true }];

    const close = (value) => {
      if (closed) {
        return;
      }

      closed = true;
      document.removeEventListener('keydown', onKey, true);
      backdrop.remove();
      openCount = Math.max(0, openCount - 1);
      if (previousFocus && typeof previousFocus.focus === 'function') {
        try { previousFocus.focus(); } catch { /* ignora */ }
      }

      resolve(value);
    };

    const activate = async (button) => {
      if (busy || closed) {
        return;
      }

      errorEl.textContent = '';
      if (button.validate) {
        busy = true;
        buttonEls.forEach((b) => { b.disabled = true; });
        try {
          const result = await button.validate();
          if (result === false) {
            return;
          }

          if (typeof result === 'string') {
            errorEl.textContent = result;
            return;
          }
        } catch (error) {
          errorEl.textContent = errorMessage(error);
          return;
        } finally {
          busy = false;
          buttonEls.forEach((b) => { b.disabled = false; });
        }
      }

      close(typeof button.value === 'function' ? button.value() : button.value);
    };

    const buttonEls = list.map((button) => h('button', {
      class: `btn${button.primary ? ' primary' : ''}${button.danger ? ' danger' : ''}`,
      text: button.label,
      type: 'button',
      onclick: () => activate(button),
    }));

    const onKey = (event) => {
      if (closed) {
        return;
      }

      // Só o modal mais recente trata as teclas.
      const all = root.querySelectorAll('.modal-backdrop');
      if (all.length && all[all.length - 1] !== backdrop) {
        return;
      }

      if (event.key === 'Escape') {
        event.preventDefault();
        event.stopPropagation();
        close(cancelValue);
      } else if (event.key === 'Enter' && !event.shiftKey) {
        const target = event.target;
        if (target && (target.tagName === 'TEXTAREA' || target.tagName === 'BUTTON' || target.tagName === 'SELECT')) {
          return;
        }

        const primary = list.find((b) => b.primary);
        if (primary) {
          event.preventDefault();
          event.stopPropagation();
          activate(primary);
        }
      }
    };

    const content = typeof body === 'function' ? body({ close, setError: (m) => { errorEl.textContent = m || ''; } }) : body;
    const dialog = h('div', {
      class: `modal${className ? ' ' + className : ''}`,
      attrs: { role: 'dialog', 'aria-modal': 'true' },
      style: width ? { width: typeof width === 'number' ? `${width}px` : width } : undefined,
    },
    h('div', { class: 'modal-header' },
      h('span', { class: 'modal-title', text: title || '' }),
      h('button', { class: 'icon-btn', type: 'button', title: 'Fechar (Esc)', html: icons.close, onclick: () => close(cancelValue) })),
    h('div', { class: 'modal-body' }, content),
    h('div', { class: 'modal-footer' }, errorEl, h('div', { class: 'modal-buttons' }, buttonEls)));

    const backdrop = h('div', { class: 'modal-backdrop' }, dialog);
    backdrop.addEventListener('mousedown', (event) => {
      if (event.target === backdrop) {
        event.preventDefault();
      }
    });

    root.appendChild(backdrop);
    openCount++;
    document.addEventListener('keydown', onKey, true);

    requestAnimationFrame(() => {
      const focusable = dialog.querySelector('[autofocus], input:not([readonly]), textarea, select');
      if (focusable) {
        focusable.focus();
        if (focusable.select && focusable.dataset.selectAll !== 'false') {
          try { focusable.select(); } catch { /* ignora */ }
        }
      } else {
        const primary = buttonEls[list.findIndex((b) => b.primary)];
        (primary || buttonEls[0]).focus();
      }

      if (onOpen) {
        onOpen(dialog);
      }
    });
  });
}

export function confirmDialog({ title, message, okLabel = 'OK', cancelLabel = 'Cancelar', danger = false }) {
  return modal({
    title,
    body: h('p', { class: 'modal-message', text: message }),
    buttons: [
      { label: okLabel, value: true, primary: true, danger },
      { label: cancelLabel, value: false },
    ],
    cancelValue: false,
    width: 460,
  });
}

/** Escolha entre vários botões: [{label, value, primary, danger}]. Esc = null. */
export function choiceDialog({ title, message, detail, buttons }) {
  return modal({
    title,
    body: h('div', null,
      h('p', { class: 'modal-message', text: message }),
      detail ? h('p', { class: 'modal-detail', text: detail }) : null),
    buttons,
    cancelValue: null,
    width: 500,
  });
}

export function errorDialog(title, message) {
  return modal({
    title,
    body: h('div', { class: 'modal-message error-text', text: message }),
    buttons: [{ label: 'OK', value: true, primary: true }],
    width: 520,
  });
}

/** Pede um texto. validate(value) devolve mensagem de erro ou nada. selectUntil: seleciona só até este índice (ex.: antes da extensão). */
export function promptDialog({ title, label, value = '', placeholder = '', okLabel = 'OK', validate, selectUntil }) {
  const input = h('input', { type: 'text', class: 'input', value, placeholder, spellcheck: false, dataset: { selectAll: selectUntil ? 'false' : 'true' } });
  return modal({
    title,
    body: h('label', { class: 'field' }, h('span', { class: 'field-label', text: label }), input),
    buttons: [
      {
        label: okLabel,
        primary: true,
        value: () => input.value.trim(),
        validate: () => (validate ? validate(input.value.trim()) || true : true),
      },
      { label: 'Cancelar', value: null },
    ],
    width: 460,
    onOpen: () => {
      if (selectUntil) {
        input.focus();
        input.setSelectionRange(0, Math.min(selectUntil, input.value.length));
      }
    },
  });
}

// ---------------------------------------------------------------- novo projeto

/** Escolha da linguagem de um projeto novo (depois de criado, não muda). */
export function languageSelect(value) {
  const select = h('select', { class: 'input' },
    h('option', { value: 'csharp', text: 'C#: acesso completo ao .NET' }),
    h('option', { value: 'typescript', text: 'TypeScript ou JavaScript: só a API do jogo' }),
    h('option', { value: 'lua', text: 'Lua: só a API do jogo' }));
  select.value = value;
  return select;
}

export async function newProjectDialog() {
  const recent = (state.settings.recentProjects || [])[0];
  let parent = storageGet('mb.newProjectParent', recent ? dirname(recent) : '');

  const nameInput = h('input', { type: 'text', class: 'input', placeholder: 'Ex.: Meu companheiro', spellcheck: false });
  const descInput = h('textarea', { class: 'input', rows: 2, placeholder: 'Opcional: o que o projeto faz', spellcheck: false });
  const parentInput = h('input', { type: 'text', class: 'input', readOnly: true, value: parent, placeholder: 'Escolha uma pasta…' });
  const languageInput = languageSelect(storageGet('mb.language', 'csharp'));
  const preview = h('div', { class: 'field-hint' });

  const updatePreview = () => {
    const name = nameInput.value.trim().replace(/[<>:"/\\|?*]/g, '-');
    preview.textContent = parent && name ? `Será criado em: ${parent}\\${name}` : 'O projeto é criado numa pasta nova com o nome dele, dentro da pasta escolhida.';
  };

  nameInput.addEventListener('input', updatePreview);
  updatePreview();

  const pick = async () => {
    const chosen = await rpc.request('dialog/pickFolder', { title: 'Onde criar o projeto?', initialDirectory: parent || null });
    if (chosen) {
      parent = chosen;
      parentInput.value = chosen;
      updatePreview();
    }
  };

  const body = h('div', { class: 'form' },
    h('label', { class: 'field' }, h('span', { class: 'field-label', text: 'Nome do projeto' }), nameInput),
    h('label', { class: 'field' }, h('span', { class: 'field-label', text: 'Descrição' }), descInput),
    h('label', { class: 'field' }, h('span', { class: 'field-label', text: 'Linguagem' }), languageInput),
    h('div', { class: 'field' },
      h('span', { class: 'field-label', text: 'Pasta' }),
      h('div', { class: 'row' }, parentInput, h('button', { class: 'btn', type: 'button', text: 'Escolher…', onclick: pick }))),
    preview);

  const result = await modal({
    title: 'Novo projeto',
    body,
    width: 560,
    buttons: [
      {
        label: 'Criar projeto',
        primary: true,
        validate: () => {
          if (!nameInput.value.trim()) return 'Informe o nome do projeto.';
          if (!parent) return 'Escolha a pasta onde o projeto será criado.';
          return true;
        },
        value: () => ({ parentDirectory: parent, name: nameInput.value.trim(), description: descInput.value.trim(), language: languageInput.value }),
      },
      { label: 'Cancelar', value: null },
    ],
  });

  if (result) {
    storageSet('mb.newProjectParent', result.parentDirectory);
    storageSet('mb.language', result.language);
  }

  return result;
}

// ---------------------------------------------------------------- novo arquivo por tipo

const FALLBACK_KINDS = [
  { kind: 'main', label: 'Ação principal', folder: 'Principal', description: 'Script com OnStart/OnTick/OnEvent/OnStop.' },
  { kind: 'event', label: 'Ação de evento', folder: 'Eventos/<tipo>', description: 'Reage a um tipo de evento do jogo.' },
  { kind: 'sync-action', label: 'Ação síncrona', folder: 'Acoes/Sincronas', description: 'Ação nomeada que roda dentro do tick.' },
  { kind: 'async-action', label: 'Ação assíncrona', folder: 'Acoes/Assincronas', description: 'Ação nomeada que pode esperar o jogo.' },
  { kind: 'brain', label: 'Cérebro', folder: 'Cerebros', description: 'IA local: a cada ciclo percebe o jogo, pede uma decisão e age.' },
  { kind: 'connection', label: 'Conexão', folder: 'Conexoes', description: 'Quando a sessão conecta ou cai.' },
  { kind: 'shared', label: 'Compartilhado', folder: 'Compartilhado', description: 'Código comum usado pelas outras pastas.' },
];

/** Mesmo mapeamento do ScriptProject.EventFolderName: '*' → "todos" ("entity.*" → "entity.todos", "*" → "todos"). */
export function eventFolderName(eventType) {
  const trimmed = (eventType || '').trim();
  return trimmed ? trimmed.replace(/\*/g, 'todos') : 'todos';
}

/** Rótulo de uma subpasta de evento: "entity.todos" → "entity.* (todos)". */
export function eventFolderLabel(folder, eventType) {
  if (!eventType || folder === eventType) return folder;
  return `${eventType} (todos)`;
}

function suggestClassName(kind, eventType) {
  switch (kind) {
    case 'main': return 'Principal';
    case 'event': {
      const base = toClassName((eventType || '').replace(/\*/g, ' todos'));
      return base ? `Ao${base}` : 'AoEvento';
    }
    case 'sync-action': return 'MinhaAcao';
    case 'async-action': return 'MinhaAcaoAssincrona';
    case 'brain': return 'MeuCerebro';
    case 'reflex': return 'MeuReflexo';
    case 'connection': return 'AoConectar';
    case 'shared': return 'Util';
    default: return 'NovaClasse';
  }
}

/** preset: {kind, eventType}. Devolve {kind, className, eventType} ou null. */
export async function newFileDialog(preset = {}) {
  let kinds = FALLBACK_KINDS;
  let catalog = { sessionConnected: false, sessionId: null, events: [] };
  try {
    const [k, c] = await Promise.all([rpc.request('catalog/templates'), rpc.request('catalog/events')]);
    if (Array.isArray(k) && k.length) kinds = k;
    if (c) catalog = c;
  } catch (error) {
    console.warn('catálogo', error);
  }

  let kind = kinds.some((k) => k.kind === preset.kind) ? preset.kind : 'event';
  let eventType = preset.eventType || '';
  let classNameEdited = false;
  const language = (state.project && state.project.language) || 'csharp';

  const classInput = h('input', { type: 'text', class: 'input', spellcheck: false });
  const preview = h('div', { class: 'field-hint mono' });
  const eventSection = h('div', { class: 'event-picker' });
  const kindList = h('div', { class: 'kind-grid', attrs: { role: 'radiogroup' } });

  const folderFor = () => {
    const info = kinds.find((k) => k.kind === kind);
    if (kind === 'event') {
      // Curinga: '*' vira "todos" no nome da pasta (Eventos/entity.todos ↔ [OnEvent("entity.*")]).
      if (!eventType) return 'Eventos/<tipo>';
      return `Eventos/${eventFolderName(eventType)}`;
    }

    return info ? info.folder : '';
  };

  const updatePreview = () => {
    const name = classInput.value.trim() || '<Classe>';
    preview.textContent = `Arquivo: ${folderFor()}/${name}${{ lua: '.lua', typescript: '.ts' }[language] || '.cs'}`;
  };

  const suggest = () => {
    if (!classNameEdited) {
      classInput.value = suggestClassName(kind, eventType);
    }

    updatePreview();
  };

  classInput.addEventListener('input', () => {
    classNameEdited = classInput.value.trim().length > 0;
    updatePreview();
  });

  // --- tipos
  const renderKinds = () => {
    clear(kindList);
    for (const info of kinds) {
      const selected = info.kind === kind;
      kindList.appendChild(h('button', {
        type: 'button',
        class: `kind-card${selected ? ' selected' : ''}`,
        attrs: { role: 'radio', 'aria-checked': selected ? 'true' : 'false' },
        onclick: () => {
          kind = info.kind;
          renderKinds();
          eventSection.hidden = kind !== 'event';
          suggest();
        },
      },
      h('span', { class: `kind-icon kind-${info.kind}`, html: iconForKind(info.kind) }),
      h('span', { class: 'kind-text' },
        h('span', { class: 'kind-label', text: info.label }),
        h('span', { class: 'kind-folder', text: info.folder }),
        h('span', { class: 'kind-desc', text: info.description }))));
    }
  };

  // --- eventos
  const search = h('input', { type: 'search', class: 'input', placeholder: 'Filtrar tipos de evento…', spellcheck: false, dataset: { selectAll: 'false' } });
  const custom = h('input', { type: 'text', class: 'input', placeholder: 'Ou digite um tipo/curinga (ex.: entity.*)', spellcheck: false, dataset: { selectAll: 'false' } });
  const eventList = h('div', { class: 'event-list', attrs: { role: 'listbox' } });
  const sessionNote = h('div', { class: 'field-hint' });
  sessionNote.textContent = catalog.sessionConnected
    ? `Marcados como disponíveis: tipos que a sessão ${catalog.sessionId} suporta (pelas capacidades).`
    : 'Sem sessão conectada: a disponibilidade de cada evento aparece quando o jogo estiver conectado.';

  const renderEvents = () => {
    clear(eventList);
    const filter = search.value.trim().toLowerCase();
    const items = (catalog.events || []).filter((e) => !filter
      || e.type.toLowerCase().includes(filter)
      || (e.description || '').toLowerCase().includes(filter));
    if (!items.length) {
      eventList.appendChild(h('div', { class: 'empty', text: 'Nenhum tipo encontrado.' }));
      return;
    }

    for (const e of items) {
      const selected = e.type === eventType;
      let badge = null;
      if (e.available === true) badge = h('span', { class: 'badge ok', text: 'disponível na sessão' });
      else if (e.available === false) badge = h('span', { class: 'badge warn', text: `indisponível (${e.capability || 'opt-in'})` });
      eventList.appendChild(h('div', {
        class: `event-item${selected ? ' selected' : ''}`,
        attrs: { role: 'option', 'aria-selected': selected ? 'true' : 'false', tabindex: '0' },
        onclick: () => {
          eventType = e.type;
          custom.value = '';
          renderEvents();
          suggest();
        },
        ondblclick: () => {
          const ok = dialogEl && dialogEl.querySelector('.modal-buttons .btn.primary');
          if (ok) ok.click();
        },
      },
      h('div', { class: 'event-item-head' },
        h('span', { class: 'event-type mono', text: e.type }),
        badge,
        e.capability ? h('span', { class: 'event-cap', text: e.capability }) : null),
      h('div', { class: 'event-desc', text: e.description || '' }),
      (e.dataKeys && e.dataKeys.length) || e.payload
        ? h('div', { class: 'event-keys mono', text: [
          e.source ? `source: ${e.source}` : null,
          e.target ? `target: ${e.target}` : null,
          e.dataKeys && e.dataKeys.length ? `data: ${e.dataKeys.join(', ')}` : null,
          e.payload ? `payload: ${e.payload}` : null,
        ].filter(Boolean).join(' · ') })
        : null));
    }
  };

  search.addEventListener('input', renderEvents);
  custom.addEventListener('input', () => {
    const value = custom.value.trim();
    if (value) {
      eventType = value;
      renderEvents();
      suggest();
    }
  });

  eventSection.append(
    h('div', { class: 'field-label', text: 'Tipo de evento' }),
    h('div', { class: 'row' }, search, custom),
    eventList,
    sessionNote);
  eventSection.hidden = kind !== 'event';

  renderKinds();
  renderEvents();
  suggest();

  let dialogEl = null;
  const body = h('div', { class: 'form new-file' },
    h('div', { class: 'field-label', text: 'O que você quer criar?' }),
    kindList,
    eventSection,
    h('label', { class: 'field' }, h('span', { class: 'field-label', text: language === 'csharp' ? 'Nome da classe' : 'Nome do arquivo' }), classInput),
    preview);

  return modal({
    title: 'Novo arquivo',
    body,
    width: 760,
    className: 'modal-large',
    onOpen: (el) => {
      dialogEl = el;
      classInput.focus();
      classInput.select();
    },
    buttons: [
      {
        label: 'Criar',
        primary: true,
        validate: () => {
          const name = classInput.value.trim();
          if (!isIdentifier(name)) return 'Nome inválido: use letras, números e _ (sem começar com número).';
          if (kind === 'event' && !eventType) return 'Escolha o tipo de evento.';
          return true;
        },
        value: () => ({ kind, className: classInput.value.trim(), eventType: kind === 'event' ? eventType : null }),
      },
      { label: 'Cancelar', value: null },
    ],
  });
}

// ---------------------------------------------------------------- exemplos

/** IA local ativa: ligada e o motor-llm respondendo (a mesma regra que o .NET confere em examples/copy). */
function isAiActive() {
  const s = state.ai;
  return !!(s && s.enabled && s.available);
}

const AI_REQUIRED_HINT = 'Precisa da IA local ativa (IA e modelos…)';

/**
 * Galeria. Devolve o id do exemplo (da versão) escolhido ou null. Versões do mesmo exemplo (mesmo número na mesma
 * categoria) ficam num cartão só, com a escolha "sem IA" / "com IA". Exemplo que usa a IA local (categoria "ia" ou
 * "requiresAi" no manifesto) só abre com a IA ativa; o cartão muda na hora quando o status da IA muda.
 * openAi: abre o diálogo "IA e modelos" (atalho dos cartões bloqueados).
 */
export async function examplesDialog({ openAi } = {}) {
  let examples = [];
  try {
    examples = await rpc.request('examples/list');
  } catch (error) {
    await errorDialog('Exemplos', errorMessage(error));
    return null;
  }

  const grid = h('div', { class: 'examples-grid' });
  const updaters = [];
  let resolveChoice = null;
  if (!examples.length) {
    grid.appendChild(h('div', { class: 'empty', text: 'Nenhum exemplo encontrado na pasta "examples" do Studio. Recompile o ModBridge.Studio para copiá-los de host/examples.' }));
  }

  const body = ({ close }) => {
    resolveChoice = close;
    let currentGroup = null;
    for (const ex of examples) {
      if (ex.group !== currentGroup) {
        currentGroup = ex.group;
        grid.appendChild(h('div', { class: 'examples-group', text: ex.groupName || ex.group }));
      }

      const card = exampleCard(ex, (id, mode) => resolveChoice({ id, mode }), openAi);
      updaters.push(card.update);
      grid.appendChild(card.el);
    }

    return h('div', null,
      h('p', { class: 'modal-detail', text: 'Cada exemplo é aberto como uma CÓPIA numa pasta que você escolhe, ou no lugar do projeto aberto ("Substituir o atual…", que guarda o seu numa pasta ao lado); o original nunca é alterado. Os de "Geral" usam só a API genérica e rodam em qualquer jogo; os de cada jogo usam recursos daquele jogo (veja "Compatível com outros jogos" no LEIAME). Os que usam a IA local (grupo "IA local" e as versões "com IA") só abrem com a IA ativa.' }),
      grid);
  };

  // Status da IA mudou (motor abriu/fechou, IA ligada/desligada): libera ou bloqueia os cartões na hora.
  const off = on('ai', () => updaters.forEach((update) => update()));
  try {
    return await modal({
      title: 'Exemplos',
      body,
      width: 900,
      className: 'modal-large',
      buttons: [{ label: 'Fechar', value: null }],
    });
  } finally {
    off();
  }
}

/** Um cartão da galeria (com a escolha de versão, se houver mais de uma). Devolve {el, update}. */
function exampleCard(ex, choose, openAi) {
  const versions = ex.versions && ex.versions.length
    ? ex.versions
    : [{ id: ex.id, label: '', name: ex.name, description: ex.description, summary: ex.summary, fileCount: ex.fileCount, requiresAi: !!ex.requiresAi }];
  let selected = versions[0];

  const blocked = () => !!selected.requiresAi && !isAiActive();
  const complex = ex.level === 'complexo';
  const nameEl = h('span', { class: 'example-name' });
  const aiBadge = h('span', { class: 'badge ai', text: 'IA', title: 'Usa a IA local (motor-llm)' });
  const idEl = h('div', { class: 'example-id mono' });
  const summaryEl = h('p', { class: 'example-summary' });
  const filesEl = h('span', { class: 'muted' });
  const openBtn = h('button', {
    class: 'btn primary',
    type: 'button',
    text: 'Abrir cópia…',
    onclick: () => {
      if (!blocked()) choose(selected.id, 'copy');
    },
  });
  const replaceBtn = state.project ? h('button', {
    class: 'btn',
    type: 'button',
    text: 'Substituir o atual…',
    title: `Troca o conteúdo de "${state.project.name}" por este exemplo; o projeto como está fica guardado numa pasta ao lado`,
    onclick: () => {
      if (!blocked()) choose(selected.id, 'replace');
    },
  }) : null;
  const openWrap = h('span', { class: 'example-open' }, replaceBtn, openBtn);
  const hint = h('div', { class: 'example-ai-hint', attrs: { role: 'note' } },
    h('span', { text: 'Precisa da IA local ativa' }),
    openAi ? h('button', { type: 'button', class: 'link-btn', text: 'IA e modelos…', onclick: () => openAi() }) : null);

  const segButtons = versions.length > 1
    ? versions.map((v) => h('button', {
      type: 'button',
      class: 'btn small seg',
      text: v.label || v.name,
      title: v.id,
      onclick: () => {
        selected = v;
        update();
      },
    }))
    : [];

  const el = h('div', { class: 'example-card' },
    h('div', { class: 'example-head' },
      nameEl,
      h('span', { class: 'example-badges' },
        aiBadge,
        h('span', { class: `badge ${complex ? 'complex' : 'simple'}`, text: complex ? 'complexo' : 'simples' }))),
    segButtons.length ? h('div', { class: 'seg-group example-versions', attrs: { role: 'group', 'aria-label': 'Versão do exemplo' } }, segButtons) : null,
    idEl,
    summaryEl,
    hint,
    h('div', { class: 'example-foot' }, filesEl, openWrap));

  function update() {
    nameEl.textContent = selected.name || ex.name;
    idEl.textContent = selected.id;
    summaryEl.textContent = selected.summary || selected.description || '';
    filesEl.textContent = `${selected.fileCount ?? 0} arquivo(s) de código`;
    aiBadge.hidden = !selected.requiresAi;
    segButtons.forEach((button, i) => {
      const active = versions[i] === selected;
      button.classList.toggle('active', active);
      button.setAttribute('aria-pressed', active ? 'true' : 'false');
    });

    const needsAi = blocked();
    openBtn.disabled = needsAi;
    if (replaceBtn) replaceBtn.disabled = needsAi;
    // O botão desligado não mostra dica em todo navegador: a dica fica também no invólucro.
    openWrap.title = needsAi ? AI_REQUIRED_HINT : '';
    hint.hidden = !needsAi;
    el.classList.toggle('needs-ai', needsAi);
  }

  update();
  return { el, update };
}

// ---------------------------------------------------------------- configurações

/** Devolve um patch de configurações ou null. `focus: 'autoOpenAi'` abre já no campo "Abrir uma ferramenta de IA...". */
export async function settingsDialog({ focus = null } = {}) {
  const s = state.settings;
  const theme = h('select', { class: 'input' },
    h('option', { value: 'dark', text: 'Escuro', selected: s.theme !== 'light' }),
    h('option', { value: 'light', text: 'Claro', selected: s.theme === 'light' }));
  const fontSize = h('input', { type: 'number', class: 'input', min: 10, max: 32, value: s.fontSize });
  const completion = h('input', { type: 'checkbox', checked: !!s.completionEnabled });
  const formatOnSave = h('input', { type: 'checkbox', checked: !!s.formatOnSave });
  const autoConnect = h('input', { type: 'checkbox', checked: !!s.autoConnect });
  const reopen = h('input', { type: 'checkbox', checked: !!s.reopenLastProject });
  const address = h('input', { type: 'text', class: 'input', value: s.controlAddress || '', placeholder: 'automático (bridge do ModBridge; senão pipe://modbridge-control → tcp://127.0.0.1:47900)', spellcheck: false });
  const autoRun = h('input', { type: 'checkbox', checked: s.autoRunActiveProject !== false });
  const closeToTray = h('input', { type: 'checkbox', checked: s.closeToTray !== false });
  const gameNotifications = h('input', { type: 'checkbox', checked: s.gameNotifications !== false });
  const startWithWindows = h('input', { type: 'checkbox', checked: !!s.startWithWindows });
  const aiEnabled = h('input', { type: 'checkbox', checked: s.aiEnabled !== false });
  const startMotor = h('input', { type: 'checkbox', checked: !!s.startMotorWithStudio });
  const motorPath = h('input', { type: 'text', class: 'input', value: s.motorLlmPath || '', placeholder: 'detectado sozinho quando o MotorLLM.exe estiver aberto', spellcheck: false });
  // "Abrir com IA" sozinho ao abrir um projeto: as ferramentas vêm do .NET (ai-tools/list); sem a lista, só a atual.
  let aiTools = [];
  try {
    aiTools = (await rpc.request('ai-tools/list')).tools || [];
  } catch {
    aiTools = s.autoOpenAiTool ? [{ id: s.autoOpenAiTool, name: s.autoOpenAiTool, found: true }] : [];
  }
  const autoOpenAi = h('select', { class: 'input' },
    h('option', { value: '', text: 'Nenhuma', selected: !s.autoOpenAiTool }),
    aiTools.map((t) => h('option', {
      value: t.id,
      text: t.found ? t.name : `${t.name} (não encontrada no PATH)`,
      selected: s.autoOpenAiTool === t.id,
    })));
  const modCreation = h('input', { type: 'checkbox', checked: s.modCreationEnabled !== false });
  const rt = state.runtime;
  const activeName = rt && rt.activeProject ? (rt.activeProjectName || basename(rt.activeProject)) : null;

  const check = (input, label, hint) => h('label', { class: 'check' }, input, h('span', null, h('span', { text: label }), hint ? h('span', { class: 'field-hint', text: hint }) : null));

  const body = h('div', { class: 'form' },
    h('div', { class: 'row' },
      h('label', { class: 'field grow' }, h('span', { class: 'field-label', text: 'Tema' }), theme),
      h('label', { class: 'field grow' }, h('span', { class: 'field-label', text: 'Tamanho da fonte' }), fontSize)),
    check(completion, 'Autocomplete e ajuda de assinatura', 'Desligado, nada disso roda (nem em segundo plano).'),
    check(formatOnSave, 'Formatar ao salvar (C#)'),
    h('label', { class: 'field' },
      h('span', { class: 'field-label', text: 'Endereço do Control API' }),
      address,
      h('span', { class: 'field-hint', text: 'pipe://nome ou tcp://host:porta. Vazio = automático (pipe → TCP).' })),
    check(autoConnect, 'Conectar ao bridge ao abrir (e tentar de novo enquanto estiver fora)'),
    check(reopen, 'Reabrir o último projeto ao iniciar'),
    h('div', { class: 'field-label settings-group', text: 'Segundo plano e bandeja' }),
    check(autoRun, 'Rodar o projeto ativo automaticamente',
      `Quando um jogo conecta, o projeto ativo${activeName ? ` (${activeName})` : ''} roda sozinho, mesmo com a janela fechada.`),
    check(closeToTray, 'Fechar para a bandeja', 'Fechar a janela só esconde o Studio; o bridge e o projeto ativo continuam. Para encerrar: Sair, no ícone da bandeja.'),
    check(gameNotifications, 'Notificações de jogo', 'Aviso da bandeja quando um jogo conecta ou desconecta.'),
    check(startWithWindows, 'Iniciar com o Windows', 'Abre o ModBridge na bandeja ao entrar no Windows (só para o seu usuário).'),
    h('div', { class: 'field-label settings-group', text: 'IA local (motor-llm)' }),
    check(aiEnabled, 'IA local ligada', 'Status do motor-llm na barra de status e na bandeja. Desligada, o ModBridge não consulta o motor (os scripts ainda podem usá-lo).'),
    check(startMotor, 'Abrir o motor-llm junto com o ModBridge', 'Só se o caminho do motor for conhecido e ele ainda não estiver aberto.'),
    h('label', { class: 'field' },
      h('span', { class: 'field-label', text: 'Caminho do MotorLLM.exe' }),
      motorPath,
      h('span', { class: 'field-hint', text: 'Usado por "Abrir motor-llm". Vazio = o ModBridge guarda sozinho quando vê o motor rodando.' })),
    check(modCreation, 'Criar mod conversando', 'O painel "Criar mod": a IA pergunta, monta, ensaia no jogo simulado e corrige. Desligado, o painel some.'),
    h('div', { class: 'field-label settings-group', text: 'Abrir com IA' }),
    h('label', { class: 'field' },
      h('span', { class: 'field-label', text: 'Abrir uma ferramenta de IA ao abrir um projeto' }),
      autoOpenAi,
      h('span', { class: 'field-hint', text: 'Abre sozinha na pasta do projeto, como o botão "Abrir com IA" (uma vez por projeto em cada sessão do Studio; ao reabrir, pergunta antes). Vale quando o projeto não define a sua ("aiTools": { "autoOpen": ... } no manifesto, pela caixa do diálogo "Abrir com IA").' })),
    h('div', { class: 'field-hint mono', text: `Arquivo: ${state.settingsPath || 'studio.json'}` }));

  return modal({
    title: 'Configurações',
    body,
    width: 600,
    onOpen: focus === 'autoOpenAi'
      ? () => {
        autoOpenAi.scrollIntoView({ block: 'center' });
        autoOpenAi.focus();
      }
      : undefined,
    buttons: [
      {
        label: 'Salvar',
        primary: true,
        validate: () => {
          const size = Number(fontSize.value);
          if (!Number.isFinite(size) || size < 10 || size > 32) return 'Tamanho da fonte: de 10 a 32.';
          const addr = address.value.trim();
          if (addr && !/^(pipe:\/\/[^\s]+|tcp:\/\/[^\s:]+:\d+)$/i.test(addr)) return 'Endereço inválido: use pipe://nome ou tcp://host:porta.';
          const exe = motorPath.value.trim().replace(/^"|"$/g, '');
          if (exe && !/\.exe$/i.test(exe)) return 'Caminho do motor-llm: informe o MotorLLM.exe (ou deixe vazio).';
          return true;
        },
        value: () => ({
          theme: theme.value,
          fontSize: Number(fontSize.value),
          completionEnabled: completion.checked,
          formatOnSave: formatOnSave.checked,
          controlAddress: address.value.trim(),
          autoConnect: autoConnect.checked,
          reopenLastProject: reopen.checked,
          autoRunActiveProject: autoRun.checked,
          closeToTray: closeToTray.checked,
          gameNotifications: gameNotifications.checked,
          startWithWindows: startWithWindows.checked,
          aiEnabled: aiEnabled.checked,
          startMotorWithStudio: startMotor.checked,
          modCreationEnabled: modCreation.checked,
          autoOpenAiTool: autoOpenAi.value,
          // Só manda o caminho se mudou (um caminho antigo que sumiu não impede salvar o resto).
          motorLlmPath: motorPath.value.trim().replace(/^"|"$/g, '') !== (s.motorLlmPath || '')
            ? motorPath.value.trim().replace(/^"|"$/g, '')
            : undefined,
        }),
      },
      { label: 'Cancelar', value: null },
    ],
  });
}

// ---------------------------------------------------------------- menu de contexto

let menuEl = null;

export function closeContextMenu() {
  if (menuEl) {
    menuEl.remove();
    menuEl = null;
    document.removeEventListener('mousedown', onMenuOutside, true);
    document.removeEventListener('keydown', onMenuKey, true);
    window.removeEventListener('blur', closeContextMenu);
  }
}

function onMenuOutside(event) {
  if (menuEl && !menuEl.contains(event.target)) {
    closeContextMenu();
  }
}

function onMenuKey(event) {
  if (event.key === 'Escape') {
    event.preventDefault();
    event.stopPropagation();
    closeContextMenu();
  }
}

/** items: [{label, icon, onClick, disabled, danger, shortcut} | '-'] */
export function showContextMenu(x, y, items) {
  closeContextMenu();
  menuEl = h('div', { class: 'context-menu', attrs: { role: 'menu' } });
  for (const item of items) {
    if (item === '-') {
      menuEl.appendChild(h('div', { class: 'menu-sep' }));
      continue;
    }

    menuEl.appendChild(h('button', {
      type: 'button',
      class: `menu-item${item.danger ? ' danger' : ''}`,
      disabled: !!item.disabled,
      attrs: { role: 'menuitem' },
      onclick: () => {
        closeContextMenu();
        if (item.onClick) item.onClick();
      },
    },
    h('span', { class: 'menu-icon', html: item.icon || '' }),
    h('span', { class: 'menu-label', text: item.label }),
    item.shortcut ? h('span', { class: 'menu-shortcut', text: item.shortcut }) : null));
  }

  document.body.appendChild(menuEl);
  const rect = menuEl.getBoundingClientRect();
  const left = Math.min(x, window.innerWidth - rect.width - 4);
  const top = Math.min(y, window.innerHeight - rect.height - 4);
  menuEl.style.left = `${Math.max(4, left)}px`;
  menuEl.style.top = `${Math.max(4, top)}px`;
  setTimeout(() => {
    document.addEventListener('mousedown', onMenuOutside, true);
    document.addEventListener('keydown', onMenuKey, true);
    window.addEventListener('blur', closeContextMenu);
  }, 0);
}

// ---------------------------------------------------------------- avisos

/**
 * Aviso temporário no canto (kind: info | success | warning | error). `actions` (opcional): [{label, onClick}] — botões no
 * aviso (não modal: clicar fora do botão só dispensa).
 */
export function toast(message, kind = 'info', ms = 3800, actions = null) {
  let host = document.getElementById('toasts');
  if (!host) {
    host = h('div', { id: 'toasts', class: 'toasts' });
    document.body.appendChild(host);
  }

  const icon = kind === 'error' ? icons.error : kind === 'warning' ? icons.warning : kind === 'success' ? icons.check : icons.info;
  let remove = () => {};
  const buttons = (actions || []).map((action) => h('button', {
    type: 'button',
    class: 'link-btn',
    text: action.label,
    onclick: (event) => {
      event.stopPropagation();
      remove();
      if (action.onClick) action.onClick();
    },
  }));
  const el = h('div', { class: `toast ${kind}`, attrs: { role: 'status' } },
    h('span', { class: 'toast-icon', html: icon }),
    h('span', { class: 'toast-text', text: message }),
    buttons.length ? h('span', { class: 'toast-actions' }, buttons) : null);
  host.appendChild(el);
  remove = () => {
    el.classList.add('leaving');
    setTimeout(() => el.remove(), 200);
  };
  el.addEventListener('click', remove);
  setTimeout(remove, ms);
}

/** Nome de arquivo para mostrar ao usuário. */
export function displayName(path) {
  return basename(path);
}
