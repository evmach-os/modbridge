// "Abrir com IA" (proposta ARQUIVOS-IA §6) e "Atualizar arquivos de IA":
// - ai-tools/list: ferramentas de IA achadas no PATH (claude, code, cursor, grok, gemini, codex) e o terminal usado;
// - ai-tools/open { id, prompt }: o .NET garante os arquivos de IA em dia e abre a ferramenta na pasta do projeto
//   (CLIs num terminal, editores com a pasta). O pedido inicial vai como argumento quando a ferramenta aceita; senão
//   ele é copiado para a área de transferência ANTES do pedido ao .NET (o navegador só copia durante o clique);
// - ai-files/update: regera AGENTS.md, CLAUDE.md, .modbridge/ai/... (ponteiros editados continuam protegidos);
// - abrir sozinho: depois de abrir um projeto (evento projectOpened), ai-tools/autoOpen abre a ferramenta configurada
//   ("aiTools.autoOpen" do manifesto ou a preferência global autoOpenAiTool) uma vez por projeto na sessão do Studio; na
//   reabertura, um aviso não modal pergunta "Abrir o … de novo?". A caixa "Abrir automaticamente com este projeto" do
//   diálogo grava no manifesto (ai-tools/setAutoOpen).

import * as rpc from './rpc.js';
import { state, on } from './state.js';
import { h, clear, errorMessage, storageGet, storageSet, samePath } from './util.js';
import * as dialogs from './dialogs.js';
import * as panels from './panels.js';
import * as project from './project.js';
import * as commands from './commands.js';

const LAST_TOOL_KEY = 'modbridge.openWithAi.lastTool';
const LAST_PROMPT_KEY = 'modbridge.openWithAi.lastPrompt';

/** Ícone do botão (16x16, traço em currentColor, como os de icons.js): balão de conversa com faísca. */
export const icon = '<svg class="icon" viewBox="0 0 16 16" width="16" height="16" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M2.5 3.5h8a1 1 0 0 1 1 1v5a1 1 0 0 1-1 1H6l-3 2.5v-2.5h-.5a1 1 0 0 1-1-1v-5a1 1 0 0 1 1-1z"/><path d="M12.8 1.2l.4 1 1 .4-1 .4-.4 1-.4-1-1-.4 1-.4z"/><path d="M4.5 7h4"/></svg>';

let opening = false;
let autoOpenWired = false;

/**
 * Botão da barra de ferramentas (criado com o toolButton do main.js), habilitado só com um projeto aberto. Também liga o
 * "abrir sozinho" ao abrir um projeto (evento projectOpened, emitido pelo project.js/natives.js).
 * @param {(icon: string, label: string|null, title: string, onClick: Function, extraClass?: string) => HTMLElement} toolButton
 */
export function toolbarButton(toolButton) {
  const button = toolButton(icon, 'Abrir com IA',
    'Abrir com IA: abre o projeto no Claude Code, Copilot (VS Code), Cursor, Grok, Gemini ou Codex, com os arquivos de IA do ModBridge em dia',
    () => openWithAiDialog());
  const update = () => { button.disabled = !state.project; };
  on('project', update);
  update();
  if (!autoOpenWired) {
    autoOpenWired = true;
    on('projectOpened', (info) => { autoOpenForProject(info); });
  }

  return button;
}

// ---------------------------------------------------------------- abrir sozinho

/** Projeto recém-aberto: o .NET decide (none | opened | ask | notFound) e aqui só se mostra o resultado. */
async function autoOpenForProject(info) {
  if (!info) return;
  let result;
  try {
    result = await rpc.request('ai-tools/autoOpen');
  } catch (error) {
    panels.log('error', 'studio', `Abrir com IA (ao abrir o projeto): ${errorMessage(error)}`);
    dialogs.toast(errorMessage(error), 'error', 6000);
    return;
  }

  if (!result || result.action === 'none') return;
  const sameProject = () => state.project && samePath(state.project.directory, info.directory);
  if (result.action === 'opened') {
    if (result.opened) showFilesResult(result.opened.files, { explicit: false });
    panels.log('info', 'studio', result.message);
    dialogs.toast(result.message, 'success', 5000);
  } else if (result.action === 'ask') {
    // Já abriu nesta sessão do Studio: pergunta sem modal (some sozinho = não abre).
    if (!sameProject()) return;
    dialogs.toast(result.message, 'info', 15000, [
      {
        label: 'Abrir',
        onClick: () => {
          if (!sameProject()) {
            dialogs.toast('O projeto mudou: use "Abrir com IA" no projeto aberto.', 'warning');
            return;
          }
          openTool(result.tool);
        },
      },
      { label: 'Agora não', onClick: () => {} },
    ]);
  } else if (result.action === 'notFound') {
    panels.log('warning', 'studio', result.message);
    dialogs.toast(result.message, 'warning', 8000);
  }
}

/** Abre a ferramenta no projeto aberto, sem pedido inicial (o "Abrir" do aviso). */
async function openTool(id) {
  try {
    const result = await rpc.request('ai-tools/open', { id, prompt: null });
    showFilesResult(result.files, { explicit: false });
    panels.log('info', 'studio', result.message);
    dialogs.toast(result.message, 'success', 5000);
  } catch (error) {
    panels.log('error', 'studio', errorMessage(error));
    dialogs.toast(errorMessage(error), 'error', 6000);
  }
}

/** Texto do estado atual do "abrir sozinho" (abaixo da caixa do diálogo). */
function autoOpenText(cfg, tools) {
  const name = (id) => (tools.find((t) => t.id === id) || {}).name || id;
  if (cfg.effective && !tools.some((t) => t.id === cfg.effective)) {
    return `Ferramenta desconhecida em "aiTools.autoOpen" no manifesto: "${cfg.effective}". Marque a caixa para trocar.`;
  }

  if (cfg.source === 'project') {
    return cfg.effective
      ? `Hoje: o ${name(cfg.effective)} abre sozinho ao abrir este projeto ("aiTools": { "autoOpen": "${cfg.effective}" } no manifesto).`
      : 'Hoje: este projeto não abre nenhuma ferramenta sozinho ("aiTools": { "autoOpen": "none" } no manifesto), mesmo com a preferência global.';
  }

  if (cfg.source === 'global') {
    return `Hoje: o ${name(cfg.effective)} abre sozinho pela preferência global (vale para os projetos que não definem a sua).`;
  }

  return 'Hoje: nenhuma ferramenta abre sozinha (nem neste projeto, nem na preferência global).';
}

/** "Atualizar arquivos de IA" (comando do Studio): regera e mostra o resultado. Devolve o resultado (ou null). */
export async function updateAiFiles() {
  if (!state.project) {
    dialogs.toast('Abra um projeto primeiro.', 'warning');
    return null;
  }

  try {
    const result = await rpc.request('ai-files/update');
    showFilesResult(result, { explicit: true });
    await project.refreshProject();
    return result;
  } catch (error) {
    panels.log('error', 'studio', errorMessage(error));
    dialogs.toast(errorMessage(error), 'error', 6000);
    return null;
  }
}

function showFilesResult(result, { explicit }) {
  if (!result) return;
  const warnings = result.warnings || [];
  if (result.status === 'disabled') {
    if (explicit) dialogs.toast('Arquivos de IA desligados neste projeto ("aiFiles": false no manifesto).', 'info', 6000);
    return;
  }

  if (explicit) {
    const written = (result.written || []).length;
    const text = result.status === 'upToDate' || written === 0
      ? `Arquivos de IA em dia (jogo: ${result.gameName}).`
      : `Arquivos de IA atualizados: ${written} arquivo(s) (jogo: ${result.gameName}).`;
    dialogs.toast(text, 'success', 5000);
  }

  if (warnings.length) {
    dialogs.toast(`${warnings.length === 1 ? '1 aviso' : `${warnings.length} avisos`} nos arquivos de IA: veja o Console.`, 'warning', 6000);
  }
}

// ---------------------------------------------------------------- diálogo

/** Diálogo "Abrir com IA": escolhe a ferramenta, digita o pedido (opcional) e abre. */
export async function openWithAiDialog() {
  if (opening) return;
  if (!state.project) {
    dialogs.toast('Abra um projeto primeiro: a ferramenta de IA abre na pasta dele.', 'warning');
    return;
  }

  opening = true;
  try {
    let list;
    try {
      list = await rpc.request('ai-tools/list');
    } catch (error) {
      dialogs.toast(errorMessage(error), 'error', 6000);
      return;
    }

    await showDialog(list);
  } finally {
    opening = false;
  }
}

async function showDialog(initialList) {
  let list = initialList;
  let selected = null;
  const promptInput = h('textarea', {
    class: 'input',
    rows: 3,
    spellcheck: true,
    placeholder: 'Opcional. Ex.: crie um comando !pular no chat que faz o parceiro pular três vezes',
    value: storageGet(LAST_PROMPT_KEY, '') || '',
  });
  const toolsHost = h('div', { class: 'owa-tools', attrs: { role: 'radiogroup', 'aria-label': 'Ferramentas de IA' } });
  const missingHost = h('div', { class: 'owa-missing' });
  const notesHost = h('div', { class: 'owa-notes' });
  let openButton = null;

  // "Abrir automaticamente com este projeto" (grava "aiTools.autoOpen" no manifesto) + link para a preferência global.
  let autoBusy = false;
  const autoCheck = h('input', { type: 'checkbox' });
  const autoHint = h('span', { class: 'field-hint' });
  const autoConfig = () => list.autoOpen || { project: null, global: '', effective: null, source: 'none' };
  const renderAuto = () => {
    const tool = list.tools.find((t) => t.id === selected);
    autoCheck.disabled = autoBusy || !tool;
    autoCheck.checked = !!tool && autoConfig().effective === tool.id;
    autoHint.textContent = autoOpenText(autoConfig(), list.tools);
  };
  autoCheck.addEventListener('change', async () => {
    const tool = list.tools.find((t) => t.id === selected);
    if (!tool) return;
    // Desmarcada: este projeto não abre nada sozinho ("none" se a preferência global abriria algo; senão tira a chave).
    const wanted = autoCheck.checked ? tool.id : (autoConfig().global ? 'none' : null);
    autoBusy = true;
    renderAuto();
    try {
      const config = await rpc.request('ai-tools/setAutoOpen', { tool: wanted });
      list = { ...list, autoOpen: config };
      dialogs.toast(wanted && wanted !== 'none'
        ? `${tool.name} vai abrir sozinho ao abrir este projeto (gravado no manifesto).`
        : 'Este projeto não abre mais uma ferramenta de IA sozinho.', 'success');
    } catch (error) {
      dialogs.toast(errorMessage(error), 'error', 6000);
    } finally {
      autoBusy = false;
      renderAuto();
    }
  });
  const openGlobalPreference = async () => {
    const saved = await commands.openSettings({ focus: 'autoOpenAi' });
    if (!saved) return;
    try {
      list = await rpc.request('ai-tools/list');
      render();
    } catch (error) {
      dialogs.toast(errorMessage(error), 'error');
    }
  };
  const autoRow = h('div', { class: 'owa-auto' },
    h('label', { class: 'check' }, autoCheck,
      h('span', null, h('span', { text: 'Abrir automaticamente com este projeto' }), autoHint)),
    h('button', {
      type: 'button',
      class: 'link-btn small',
      text: 'Preferência global…',
      title: 'Configurações: "Abrir uma ferramenta de IA ao abrir um projeto" (vale para os projetos que não definem a sua)',
      onclick: openGlobalPreference,
    }));

  const render = () => {
    clear(toolsHost);
    clear(missingHost);
    clear(notesHost);
    const found = list.tools.filter((t) => t.found);
    const missing = list.tools.filter((t) => !t.found);
    if (!selected || !found.some((t) => t.id === selected)) {
      const last = storageGet(LAST_TOOL_KEY, null);
      selected = (found.find((t) => t.id === last) || found[0] || {}).id || null;
    }

    if (!list.aiFilesEnabled) {
      notesHost.appendChild(h('p', { class: 'owa-note warn', text: 'Arquivos de IA desligados neste projeto ("aiFiles": false no manifesto): a ferramenta abre, mas sem as instruções do ModBridge.' }));
    }

    if (!found.length) {
      toolsHost.appendChild(h('div', { class: 'empty owa-empty', text: 'Nenhuma ferramenta de IA encontrada no PATH. Instale uma das ferramentas abaixo e clique em "Procurar de novo".' }));
    }

    for (const tool of found) {
      toolsHost.appendChild(toolCard(tool, tool.id === selected, () => {
        // Sem recriar os cartões (o duplo clique precisa do mesmo elemento nos dois cliques).
        selected = tool.id;
        for (const el of toolsHost.querySelectorAll('.owa-tool')) {
          const on = el.dataset.id === selected;
          el.classList.toggle('selected', on);
          el.setAttribute('aria-checked', on ? 'true' : 'false');
        }
        if (openButton) openButton.disabled = false;
        renderAuto();
      }, () => {
        selected = tool.id;
        if (openButton) openButton.click();
      }));
    }

    if (missing.length) {
      missingHost.appendChild(h('div', { class: 'field-label', text: found.length ? 'Outras ferramentas (não encontradas)' : 'Ferramentas que o ModBridge sabe abrir' }));
      for (const tool of missing) {
        missingHost.appendChild(h('div', { class: 'owa-missing-row' },
          h('span', { class: 'owa-missing-name', text: tool.name }),
          h('span', { class: 'muted small owa-missing-desc', text: tool.description }),
          h('button', {
            type: 'button',
            class: 'link-btn small',
            text: 'Instalar…',
            title: tool.installUrl,
            onclick: () => rpc.request('app/openExternal', { url: tool.installUrl }).catch((error) => dialogs.toast(errorMessage(error), 'error')),
          })));
      }
    }

    if (openButton) openButton.disabled = !selected;
    renderAuto();
  };

  const p = state.project;
  const terminal = list.terminal === 'wt' ? 'Windows Terminal' : 'Prompt de Comando';
  const body = h('div', { class: 'owa' },
    h('p', { class: 'modal-detail', text: `Abre uma ferramenta de IA na pasta do projeto "${p.name}". Ela lê o AGENTS.md e a documentação gerada em .modbridge/ai/ (guia, referência da API desta versão, jogo e receitas) e verifica/roda o projeto pelo servidor MCP do ModBridge. Antes de abrir, o Studio confere se esses arquivos estão em dia.` }),
    notesHost,
    h('label', { class: 'field' },
      h('span', { class: 'field-label', text: 'O que você quer fazer?' }),
      promptInput,
      h('span', { class: 'field-hint', text: `Opcional. Claude Code, Codex e Gemini já começam com o pedido; nas outras ferramentas ele é copiado para você colar. As CLIs abrem no ${terminal}.` })),
    h('div', { class: 'field' }, h('span', { class: 'field-label', text: 'Ferramenta' }), toolsHost),
    autoRow,
    missingHost);

  const refresh = async () => {
    list = await rpc.request('ai-tools/list');
    render();
    const count = list.tools.filter((t) => t.found).length;
    dialogs.toast(count ? `${count} ferramenta(s) encontrada(s).` : 'Nenhuma ferramenta encontrada no PATH.', count ? 'info' : 'warning');
    return false;
  };

  const open = async () => {
    const tool = list.tools.find((t) => t.id === selected && t.found);
    if (!tool) return 'Escolha uma ferramenta instalada.';
    const prompt = promptInput.value.trim();
    // Copia ANTES do pedido ao .NET: o navegador só deixa copiar durante o clique.
    let copied = false;
    if (prompt && !tool.acceptsPrompt) {
      copied = await copyText(prompt);
    }

    storageSet(LAST_TOOL_KEY, tool.id);
    storageSet(LAST_PROMPT_KEY, prompt);
    const result = await rpc.request('ai-tools/open', { id: tool.id, prompt: prompt || null });
    if (result.promptCopied && !copied) {
      // O pedido não coube na linha de comando: tenta copiar agora (pode falhar fora do clique).
      copied = await copyText(prompt);
    }

    showFilesResult(result.files, { explicit: false });
    panels.log('info', 'studio', result.message);
    let message = result.message;
    if (result.promptCopied && !copied) {
      message += ' (Não foi possível copiar o pedido: copie-o do campo "O que você quer fazer?".)';
    }

    dialogs.toast(message, result.promptCopied ? 'info' : 'success', result.promptCopied ? 8000 : 5000);
    return true;
  };

  render(); // antes de montar; o onOpen acerta o botão "Abrir"
  await dialogs.modal({
    title: 'Abrir com IA',
    width: 680,
    className: 'modal-large owa-modal',
    body,
    buttons: [
      { label: 'Atualizar arquivos de IA', value: null, validate: async () => { await updateAiFiles(); return false; } },
      { label: 'Procurar de novo', value: null, validate: refresh },
      { label: 'Cancelar', value: null },
      { label: 'Abrir', value: true, primary: true, validate: open },
    ],
    onOpen: (dialog) => {
      const buttons = dialog.querySelectorAll('.modal-buttons .btn');
      openButton = buttons[buttons.length - 1] || null;
      if (openButton) openButton.disabled = !selected;
      promptInput.focus();
    },
  });
}

function toolCard(tool, isSelected, onSelect, onOpen) {
  const kind = tool.kind === 'editor' ? 'editor' : 'terminal';
  return h('button', {
    type: 'button',
    class: `owa-tool${isSelected ? ' selected' : ''}`,
    dataset: { id: tool.id },
    attrs: { role: 'radio', 'aria-checked': isSelected ? 'true' : 'false' },
    title: tool.path || tool.name,
    onclick: onSelect,
    ondblclick: onOpen,
  },
  h('span', { class: 'owa-tool-head' },
    h('span', { class: 'owa-tool-name', text: tool.name }),
    h('span', { class: `badge ${kind === 'editor' ? 'simple' : 'ok'}`, text: kind }),
    tool.acceptsPrompt ? h('span', { class: 'badge complex', text: 'recebe o pedido' }) : null),
  h('span', { class: 'owa-tool-desc', text: tool.description }));
}

/** Copia para a área de transferência (API do navegador; reserva com execCommand). */
async function copyText(text) {
  try {
    if (navigator.clipboard && navigator.clipboard.writeText) {
      await navigator.clipboard.writeText(text);
      return true;
    }
  } catch {
    // cai na reserva
  }

  try {
    const area = h('textarea', { value: text, style: { position: 'fixed', top: '-1000px', opacity: '0' } });
    document.body.appendChild(area);
    area.select();
    const ok = document.execCommand('copy');
    area.remove();
    return ok;
  } catch {
    return false;
  }
}
