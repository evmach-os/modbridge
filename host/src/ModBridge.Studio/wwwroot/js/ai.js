// IA local (motor-llm): status (notificações ai/status e ai/loadProgress) e o diálogo "IA e modelos" — motor
// (abrir, ligar/desligar), placas com VRAM livre, modelos com Carregar (placa) / Descarregar e progresso, modelos
// online (aceite registrado NO MOTOR, com o texto dele: ai/online, ai/acceptOnline, ai/revokeOnline), editor dos
// perfis da seção "ai" do modbridge.project.json e "Testar perfil".

import * as rpc from './rpc.js';
import { state, emit, on } from './state.js';
import { icons } from './icons.js';
import { h, clear, errorMessage } from './util.js';
import * as dialogs from './dialogs.js';
import * as editor from './editor.js';
import * as commands from './commands.js';

const MODEL_STATE_LABEL = {
  Desconhecida: 'desconhecido',
  Ausente: 'não baixado',
  NoDisco: 'no disco',
  Carregando: 'carregando',
  NaRam: 'na RAM',
  NaVram: 'na VRAM',
  Erro: 'erro',
  Online: 'online',
};

/** Nomes dos provedores online enquanto o motor não respondeu ai/online (o motor manda os nomes dele). */
const PROVIDER_NAMES = {
  anthropic: 'Anthropic',
  openai: 'OpenAI',
  xai: 'xAI',
  nvidia: 'NVIDIA',
  google: 'Google',
  deepseek: 'DeepSeek',
  minimax: 'MiniMax',
  zai: 'Z.ai',
  openrouter: 'OpenRouter',
};

/** Aviso curto que acompanha todo modelo online. */
export const ONLINE_NOTICE = 'dados saem do computador';

const IMAGE_TOKENS = [70, 140, 280, 560, 1120];
const DEFAULT_PROFILE = 'padrao';

/** Rótulo da situação de um modelo (nome do enum do motor → texto). */
export function modelStateLabel(name) {
  return MODEL_STATE_LABEL[name] || name || '';
}

/** Progresso 0–1 (ou já em %) → inteiro 0–100. */
export function percent(progress) {
  const n = Number(progress) || 0;
  if (n <= 0) return 0;
  return Math.max(0, Math.min(100, Math.round(n <= 1 ? n * 100 : n)));
}

/** Bytes → "5,2 GB" / "830 MB". */
export function formatBytes(bytes) {
  const n = Number(bytes) || 0;
  if (n >= 1024 ** 3) return `${(n / 1024 ** 3).toLocaleString('pt-BR', { minimumFractionDigits: 1, maximumFractionDigits: 1 })} GB`;
  if (n >= 1024 ** 2) return `${Math.round(n / 1024 ** 2).toLocaleString('pt-BR')} MB`;
  if (n > 0) return `${Math.max(1, Math.round(n / 1024))} KB`;
  return '0';
}

function isReady(m) {
  return !!m && (m.isReady || m.state === 'NaVram' || m.state === 'NaRam' || m.state === 'Online');
}

function isLoading(m) {
  return !!m && (m.isLoading || m.state === 'Carregando');
}

/** Modelo "da vez": o padrão do ModBridge se estiver pronto; senão o padrão do motor pronto; senão o primeiro pronto. */
export function activeModel(status) {
  const models = (status && status.models) || [];
  const chosen = defaultModelSetting();
  return (chosen && models.find((m) => sameModel(m.name, chosen) && isReady(m)))
    || models.find((m) => m.isDefault && isReady(m)) || models.find((m) => isReady(m) && !isOnlineModel(m)) || null;
}

/** Mesmo modelo (nomes sem diferença de maiúsculas, como o .NET compara)? Vazio nunca é igual. */
export function sameModel(a, b) {
  return !!a && !!b && String(a).trim().toLowerCase() === String(b).trim().toLowerCase();
}

/** O modelo de IA padrão do ModBridge escolhido em "IA e modelos" (aiDefaultModel; '' = o padrão do motor-llm). */
export function defaultModelSetting() {
  return String((state.settings && state.settings.aiDefaultModel) || '').trim();
}

/** Texto do item "Padrão do ModBridge (…)" das listas de modelo (opções ai-model): o modelo que ele usa agora. */
export function defaultModelLabel(status = state.ai) {
  const chosen = defaultModelSetting();
  if (chosen) return `Padrão do ModBridge (${chosen})`;
  const motor = status && status.defaultModel;
  return motor ? `Padrão do ModBridge (padrão do motor: ${motor})` : 'Padrão do ModBridge (o padrão do motor-llm)';
}

/** Rótulo de um modelo do motor nas listas: nome + situação (carregado, carregando...) e se é o padrão. */
export function modelChoiceLabel(m) {
  const marks = [];
  if (isOnlineModel(m)) marks.push(`online · ${providerLabel(m.provider || providerOf(m.name))} · ${ONLINE_NOTICE}`);
  else if (isLoading(m)) marks.push('carregando');
  else if (isReady(m)) marks.push(m.device ? `carregado em ${m.device}` : 'carregado');
  else if (m.state === 'Ausente') marks.push('não baixado');
  else if (m.state === 'Erro') marks.push('com erro');
  if (m.isDefault) marks.push('padrão do motor');
  if (sameModel(m.name, defaultModelSetting())) marks.push('padrão do ModBridge');
  return marks.length ? `${m.name} (${marks.join(', ')})` : m.name;
}

// ---------------------------------------------------------------- modelos online (o aceite mora no motor)

/**
 * Nome de modelo ONLINE? (provedor:modelo, ex.: anthropic:claude-haiku-5-5). Um modelo local é o nome da pasta, que
 * nunca tem ":" no Windows — a mesma regra do .NET (AiMotors.IsOnlineModel).
 */
export function isOnlineName(name) {
  const text = String(name || '').trim();
  const colon = text.indexOf(':');
  return colon > 0 && colon < text.length - 1;
}

/** O provedor de um nome online ('' num local). */
export function providerOf(name) {
  if (!isOnlineName(name)) return '';
  const text = String(name).trim();
  return text.slice(0, text.indexOf(':')).trim().toLowerCase();
}

/** Modelo da lista do motor (ou nome) é online? */
export function isOnlineModel(m) {
  if (!m) return false;
  if (typeof m === 'string') return isOnlineName(m);
  return !!m.isOnline || m.state === 'Online' || isOnlineName(m.name);
}

/** Nome do provedor para o selo (o que o motor informou em ai/online; senão o conhecido; senão o id). */
export function providerLabel(id) {
  const key = String(id || '').toLowerCase();
  const known = state.aiOnline && (state.aiOnline.providers || []).find((p) => p.id === key);
  return (known && known.name) || PROVIDER_NAMES[key] || key || 'online';
}

/** Selo de um modelo online: "<provedor> · dados saem do computador" (nulo num local). */
export function onlineBadge(nameOrModel) {
  const online = typeof nameOrModel === 'string' ? isOnlineName(nameOrModel) : isOnlineModel(nameOrModel);
  if (!online) return null;
  const provider = typeof nameOrModel === 'string' ? providerOf(nameOrModel) : (nameOrModel.provider || providerOf(nameOrModel.name));
  return h('span', {
    class: 'badge online',
    text: `${providerLabel(provider)} · ${ONLINE_NOTICE}`,
    title: 'Modelo online: roda numa API externa; o pedido (mensagens, system, prints e contexto do jogo, ferramentas) sai do computador.',
  });
}

/** O aceite dos modelos online está dado (segundo a última consulta ao motor)? */
export function onlineAccepted() {
  return !!(state.aiOnline && state.aiOnline.accepted);
}

/** Consulta o motor (ai/online): consentimento com o texto + provedores. Nunca lança (erro vem em .error). */
export async function refreshOnline() {
  try {
    state.aiOnline = await rpc.request('ai/online');
  } catch (error) {
    state.aiOnline = { supported: false, accepted: false, providers: [], error: errorMessage(error) };
  }

  emit('aiOnline', state.aiOnline);
  return state.aiOnline;
}

/**
 * Diálogo do aceite dos modelos online com o TEXTO DO MOTOR (o mesmo da tela dele; nada é escrito aqui). "Aceitar"
 * registra no motor (ai/acceptOnline com a versão do texto mostrado, origem modbridge-studio). Devolve true se aceitou.
 * model: o modelo que motivou o pedido; purpose: outro motivo ("Para gerar 3D com Tripo"). Só para a frase de cima.
 * Quando o texto muda de versão, o motor deixa de contar o aceite antigo: aqui ele aparece como não aceito, com um aviso.
 */
export async function openConsentDialog({ model = '', purpose = '' } = {}) {
  const st = await refreshOnline();
  if (!st.supported) {
    await dialogs.errorDialog('Modelos online', st.error || 'Este motor-llm não tem modelos online.');
    return false;
  }

  if (st.accepted) return true;
  if (!st.text) {
    await dialogs.errorDialog('Modelos online', 'O motor-llm não mandou o texto do aceite: abra a tela do motor (Configurações › Modelos online).');
    return false;
  }

  const paragraphs = String(st.text).split(/\n\s*\n/).map((t) => t.trim()).filter(Boolean);
  let changed = false;
  const accepted = await dialogs.modal({
    title: st.title || 'Modelos online',
    width: 620,
    className: 'ai-consent-modal',
    body: h('div', { class: 'ai-consent' },
      model
        ? h('p', { class: 'modal-detail', text: `Para usar ${model} (${providerLabel(providerOf(model))}), o ModBridge precisa do seu aceite.` })
        : purpose ? h('p', { class: 'modal-detail', text: `${purpose}, o ModBridge precisa do seu aceite.` }) : null,
      st.textVersion > 1 && !st.revokedAt
        ? h('p', { class: 'modal-detail', text: `Já tinha aceitado antes? O texto mudou (agora é a versão ${st.textVersion}) e o motor-llm pede o aceite de novo.` })
        : null,
      h('div', { class: 'ai-consent-text' }, paragraphs.map((t) => h('p', { text: t }))),
      h('p', {
        class: 'field-hint',
        text: `Texto do motor-llm (versão ${st.textVersion}). O aceite fica registrado no motor, vale para todos os programas `
          + 'conectados a ele e pode ser revogado a qualquer momento ("IA e modelos" › Modelos online, ou na tela do motor).',
      })),
    buttons: [
      {
        label: 'Aceitar e permitir modelos online',
        primary: true,
        value: true,
        validate: async () => {
          try {
            state.aiOnline = await rpc.request('ai/acceptOnline', { textVersion: st.textVersion });
            emit('aiOnline', state.aiOnline);
            return true;
          } catch (error) {
            // O motor foi atualizado com o diálogo aberto: o que foi lido não é mais o texto atual. Mostra o novo.
            changed = (await refreshOnline()).textVersion !== st.textVersion && state.aiOnline.supported;
            return changed || errorMessage(error);
          }
        },
      },
      { label: 'Agora não', value: false },
    ],
    cancelValue: false,
  });

  if (accepted && changed) return openConsentDialog({ model, purpose });
  if (accepted) {
    dialogs.toast('Modelos online permitidos: os pedidos a eles saem do computador. Revogue em "IA e modelos" › Modelos online.', 'success', 7000);
    await refreshStatus();
  }

  return !!accepted;
}

/**
 * Antes de usar um modelo: se for online e o aceite não estiver dado no motor, abre o diálogo do aceite. true = pode
 * usar (local, ou online com o aceite).
 */
export async function ensureOnlineConsent(model) {
  if (!isOnlineName(model)) return true;
  // Pergunta sempre ao motor: um aceite de uma versão anterior do texto, ou revogado na tela dele, não vale mais.
  const st = await refreshOnline();
  if (st.accepted) return true;
  return openConsentDialog({ model: String(model).trim() });
}

/** Revoga o aceite no motor. O padrão do ModBridge online volta para o padrão do motor (como o motor faz com o dele). */
export async function revokeOnlineConsent() {
  const ok = await dialogs.confirmDialog({
    title: 'Revogar os modelos online',
    message: 'Os pedidos a modelos online param na hora (no motor-llm, para todos os programas conectados) e nada mais sai do '
      + 'computador. Perfis com modelo online passam para a reserva deles. As chaves dos provedores continuam guardadas no motor.',
    okLabel: 'Revogar',
    danger: true,
  });
  if (!ok) return false;

  try {
    state.aiOnline = await rpc.request('ai/revokeOnline');
    emit('aiOnline', state.aiOnline);
  } catch (error) {
    dialogs.toast(errorMessage(error), 'error', 8000);
    return false;
  }

  if (isOnlineName(defaultModelSetting())) {
    await commands.updateSettings({ aiDefaultModel: '' });
    dialogs.toast('Aceite revogado. O modelo padrão do ModBridge era online: voltou para o padrão do motor-llm.', 'info', 7000);
  } else {
    dialogs.toast('Aceite dos modelos online revogado: nada mais sai do computador.', 'info', 6000);
  }

  await refreshStatus();
  return true;
}

/** Situação curta (barra de status): {kind: off | closed | loading | ready | idle, text}. */
export function shortStatus(status) {
  if (!status || !status.enabled) return { kind: 'off', text: 'desligada' };
  if (!status.available) return { kind: 'closed', text: 'fechado' };
  const loading = (status.models || []).find(isLoading);
  if (loading) return { kind: 'loading', text: `carregando ${loading.name} ${percent(loading.progress)}%` };
  const ready = activeModel(status);
  if (ready) return { kind: 'ready', text: ready.name };
  return { kind: 'idle', text: 'sem modelo carregado' };
}

/** Notificação ai/status (e respostas de ai/*): guarda e avisa; espelha nas configurações o que o .NET mudou. */
export function applyStatus(status) {
  if (!status) return;
  state.ai = status;
  emit('ai', status);

  const s = state.settings;
  const next = {
    ...s,
    aiEnabled: !!status.enabled,
    startMotorWithStudio: !!status.startMotorWithStudio,
    motorLlmPath: status.motorPath || s.motorLlmPath || '',
  };
  if (Object.keys(next).some((key) => next[key] !== s[key])) {
    state.settings = next;
    emit('settings', next);
  }
}

// ---------------------------------------------------------------- carregamento (ai/loadProgress)

/** Carregamentos pedidos pelo Studio em andamento: modelo → {stage, progress}. */
const loads = new Map();

/** Notificação ai/loadProgress. */
export function onLoadProgress(p) {
  if (!p || !p.model) return;
  if (p.done) {
    loads.delete(p.model);
  } else {
    loads.set(p.model, { stage: p.stage || '', progress: p.progress || 0 });
  }

  emit('aiLoad', p);
}

/** Abrir o motor-llm (caminho conhecido). */
export async function startMotor() {
  try {
    const result = await rpc.request('ai/startMotor');
    dialogs.toast(result.message, result.started ? 'info' : 'warning', 6000);
    return result;
  } catch (error) {
    dialogs.toast(errorMessage(error), 'error', 6000);
    return null;
  }
}

/** Atualiza o status agora (consulta o motor). */
export async function refreshStatus() {
  try {
    applyStatus(await rpc.request('ai/refresh'));
  } catch (error) {
    dialogs.toast(errorMessage(error), 'error');
  }
}

// ---------------------------------------------------------------- perfis (ai/profiles)

function emptyProfile(name) {
  return {
    name,
    model: '',
    device: null,
    preload: false,
    system: '',
    maxTokens: null,
    temperature: null,
    think: null,
    priority: 0,
    imageTokens: 140,
    contextTokens: 600,
    conversationTokens: 8192,
    fallback: [],
    timeoutMs: 20000,
    maxCallsPerMinute: 0,
  };
}

function normalizeProfiles(dto) {
  const list = ((dto && dto.profiles) || []).map((p) => ({ ...emptyProfile(p.name), ...p, fallback: [...(p.fallback || [])] }));
  if (!list.some((p) => p.name === DEFAULT_PROFILE)) list.unshift(emptyProfile(DEFAULT_PROFILE));
  return {
    defaultProfile: (dto && dto.defaultProfile) || DEFAULT_PROFILE,
    address: (dto && dto.address) || '',
    trace: !dto || dto.trace !== false,
    fromProject: !!(dto && dto.fromProject),
    warning: (dto && dto.warning) || '',
    profiles: list,
  };
}

/** Perfil → formato do ai/saveProfiles (inteiros sempre números: o .NET não aceita nulo neles). */
function serializeProfile(p) {
  const int = (value, fallback) => {
    const n = Number.parseInt(value, 10);
    return Number.isFinite(n) ? n : fallback;
  };
  const optionalInt = (value) => {
    if (value === null || value === undefined || String(value).trim() === '') return null;
    const n = Number.parseInt(value, 10);
    return Number.isFinite(n) ? n : null;
  };
  const optionalFloat = (value) => {
    if (value === null || value === undefined || String(value).trim() === '') return null;
    const n = Number.parseFloat(String(value).replace(',', '.'));
    return Number.isFinite(n) ? n : null;
  };

  return {
    name: (p.name || '').trim(),
    model: (p.model || '').trim(),
    device: p.device || null,
    preload: !!p.preload,
    system: p.system || '',
    maxTokens: optionalInt(p.maxTokens),
    temperature: optionalFloat(p.temperature),
    think: p.think === true || p.think === false ? p.think : null,
    priority: int(p.priority, 0),
    imageTokens: int(p.imageTokens, 140),
    contextTokens: int(p.contextTokens, 600),
    conversationTokens: int(p.conversationTokens, 8192),
    fallback: (p.fallback || []).map((f) => String(f).trim()).filter(Boolean),
    timeoutMs: int(p.timeoutMs, 20000),
    maxCallsPerMinute: int(p.maxCallsPerMinute, 0),
  };
}

// ---------------------------------------------------------------- diálogo "IA e modelos"

let dialogOpen = false;

/** Abre o diálogo "IA e modelos" (um só por vez). tab: motor | profiles | test. */
export async function openAiDialog(initialTab = 'motor') {
  if (dialogOpen) return;
  dialogOpen = true;

  let tab = initialTab;
  let closeDialog = null;
  const tabBar = h('div', { class: 'ai-tabs', attrs: { role: 'tablist' } });
  const body = h('div', { class: 'ai-tab-body' });
  const root = h('div', { class: 'ai-dialog' }, tabBar, body);

  // estado do diálogo
  const devices = new Map(); // modelo → placa escolhida
  const busy = new Set(); // modelos com pedido em andamento
  let profiles = null;
  let profilesError = '';
  let selectedName = null;
  let profilesDirty = false;
  let profilesBusy = false;
  const test = {
    profile: '',
    prompt: 'Descreva em uma frase o que um jogador deveria fazer agora.',
    withScreen: false,
    withContext: false,
    running: false,
    result: null,
    error: '',
  };

  const TABS = [
    ['motor', 'Motor e modelos'],
    ['profiles', 'Perfis do projeto'],
    ['test', 'Testar perfil'],
  ];

  const renderTabs = () => {
    clear(tabBar);
    for (const [id, label] of TABS) {
      tabBar.appendChild(h('button', {
        type: 'button',
        class: `ai-tab${tab === id ? ' active' : ''}`,
        attrs: { role: 'tab', 'aria-selected': tab === id ? 'true' : 'false' },
        text: label + (id === 'profiles' && profilesDirty ? ' ●' : ''),
        onclick: () => {
          tab = id;
          render();
        },
      }));
    }
  };

  const render = () => {
    renderTabs();
    clear(body);
    if (tab === 'profiles') body.appendChild(renderProfiles());
    else if (tab === 'test') body.appendChild(renderTest());
    else body.appendChild(renderMotor());
  };

  // ---------------------------------------------------------------- motor, placas, modelos

  const renderMotor = () => {
    const s = state.ai;
    const short = shortStatus(s);
    const enabled = state.settings.aiEnabled !== false;
    const wrap = h('div', { class: 'ai-sections' });

    const details = [];
    if (s && s.available) {
      if (s.motorVersion) details.push(`versão ${s.motorVersion}`);
      if (s.address) details.push(s.address);
      details.push(`${s.sessions} sessão(ões)`);
      details.push(`${s.queued} na fila`);
    } else if (s && s.address) {
      details.push(s.address);
    }

    const aiEnabled = h('input', {
      type: 'checkbox',
      checked: enabled,
      onchange: async () => {
        const updated = await commands.updateSettings({ aiEnabled: aiEnabled.checked });
        if (updated) await refreshStatus();
        render();
      },
    });
    const startWith = h('input', {
      type: 'checkbox',
      checked: !!state.settings.startMotorWithStudio,
      onchange: async () => {
        await commands.updateSettings({ startMotorWithStudio: startWith.checked });
        render();
      },
    });

    wrap.appendChild(h('div', { class: `ai-card ai-${short.kind}` },
      h('div', { class: 'game-head' },
        h('span', { class: `ai-dot ${short.kind}` }),
        h('span', { class: 'game-name', text: 'Motor de IA local (motor-llm)' }),
        h('span', { class: `badge ${short.kind === 'ready' ? 'ok' : short.kind === 'off' ? '' : 'warn'}`, text: short.text })),
      h('div', { class: 'game-message', text: s ? s.summary : 'Consultando o motor…' }),
      details.length ? h('div', { class: 'muted small', text: details.join(' · ') }) : null,
      h('div', {
        class: 'muted small mono ellipsis',
        text: s && s.motorPath ? `Executável: ${s.motorPath}` : 'Executável: desconhecido (abra o EvMachMotorLLM.exe uma vez; o ModBridge guarda o caminho).',
        title: (s && s.motorPath) || '',
      }),
      h('div', { class: 'row gap wrap' },
        s && !s.available
          ? h('button', {
            type: 'button',
            class: 'btn small primary',
            text: 'Abrir motor-llm',
            disabled: !s.canStartMotor,
            title: s.canStartMotor ? s.motorPath : 'Caminho do motor desconhecido (Configurações → IA local).',
            onclick: async () => {
              await startMotor();
              render();
            },
          })
          : null,
        h('button', {
          type: 'button',
          class: 'btn small',
          text: 'Atualizar',
          disabled: !enabled,
          onclick: async () => {
            await refreshStatus();
            render();
          },
        })),
      h('label', { class: 'check inline' }, aiEnabled, h('span', { text: 'IA local ligada (status na barra e na bandeja)' })),
      h('label', { class: 'check inline' }, startWith, h('span', { text: 'Abrir o motor-llm junto com o ModBridge' }))));

    wrap.appendChild(defaultModelSection(s));
    if (enabled && s && s.available) wrap.appendChild(onlineSection());

    if (!enabled) {
      wrap.appendChild(h('div', { class: 'empty', text: 'IA local desligada: o ModBridge não consulta o motor-llm. Ligue acima para ver as placas e os modelos.' }));
      return wrap;
    }

    if (!s || !s.available) {
      wrap.appendChild(h('div', { class: 'empty', text: 'Motor-llm fechado. Abra o EvMachMotorLLM.exe (botão acima) para ver as placas e os modelos. Sem ele, os scripts usam a reserva (Fallback / ...OrDefault).' }));
      return wrap;
    }

    // placas
    wrap.appendChild(h('div', { class: 'field-label', text: 'Placas de vídeo' }));
    const gpus = s.gpus || [];
    if (!gpus.length) {
      wrap.appendChild(h('div', { class: 'field-hint', text: 'O motor não informou placas (só CPU?).' }));
    } else {
      const grid = h('div', { class: 'ai-gpus' });
      for (const g of gpus) {
        const total = Number(g.vramTotal) || 0;
        const free = Number(g.vramFree) || 0;
        const usedPct = total > 0 ? Math.round(((total - free) / total) * 100) : 0;
        grid.appendChild(h('div', { class: 'ai-gpu' },
          h('div', { class: 'row' },
            h('span', { class: 'ai-gpu-icon', html: icons.chip }),
            h('span', { class: 'game-target-name ellipsis grow', text: `gpu:${g.index} — ${g.name}`, title: g.name })),
          h('div', { class: 'ai-bar', title: `${usedPct}% em uso` }, h('div', { class: 'ai-bar-fill', style: { width: `${usedPct}%` } })),
          h('div', { class: 'muted small', text: `${formatBytes(free)} livres de ${formatBytes(total)}` })));
      }

      wrap.appendChild(grid);
    }

    // modelos
    wrap.appendChild(h('div', { class: 'field-label', text: 'Modelos' }));
    const models = s.models || [];
    if (!models.length) {
      wrap.appendChild(h('div', { class: 'field-hint', text: 'O motor não conhece nenhum modelo (veja a configuração do motor-llm).' }));
      return wrap;
    }

    const table = h('div', { class: 'ai-models' },
      h('div', { class: 'ai-model ai-model-head' },
        h('span', { text: 'Modelo' }), h('span', { text: 'Situação' }), h('span', { text: 'Aceita' }),
        h('span', { text: 'Memória' }), h('span', { text: '' })));
    for (const m of models) table.appendChild(isOnlineModel(m) ? onlineModelRow(m) : modelRow(m, gpus));
    wrap.appendChild(table);
    wrap.appendChild(h('div', { class: 'field-hint', text: 'Carregar deixa o modelo pronto na placa escolhida (VRAM) ou na CPU (RAM); Descarregar libera a memória. Perfis com "preload" carregam sozinhos quando o projeto começa. Modelos online (só com o aceite) rodam no provedor: não ocupam placa nem memória daqui.' }));
    return wrap;
  };

  // Modelo de IA padrão do ModBridge (aiDefaultModel do studio.json): vale para todo perfil sem modelo e para as
  // opções "ai-model" deixadas no padrão, em todos os projetos (o .NET aplica ao processo: AiMotors.DefaultModel).
  const OTHER_MODEL = '__outro__';
  let savingDefault = false;

  const saveDefaultModel = async (value) => {
    savingDefault = true;
    render();
    try {
      const updated = await commands.updateSettings({ aiDefaultModel: value });
      if (updated) {
        dialogs.toast(updated.aiDefaultModel
          ? `Modelo de IA padrão do ModBridge: ${updated.aiDefaultModel}.`
          : 'Modelo de IA padrão do ModBridge: o padrão do motor-llm.', 'success');
      }
    } finally {
      savingDefault = false;
      if (dialogOpen) render();
    }
  };

  const defaultModelSection = (s) => {
    const chosen = defaultModelSetting();
    const available = !!(s && s.available);
    const models = (available && s.models) || [];
    const known = models.some((m) => sameModel(m.name, chosen));
    const motorDefault = s && s.defaultModel;
    const select = h('select', {
      class: 'input',
      disabled: savingDefault,
      onchange: async () => {
        let value = select.value;
        if (value === OTHER_MODEL) {
          const typed = await dialogs.promptDialog({
            title: 'Modelo de IA padrão do ModBridge',
            label: 'Nome do modelo no motor-llm (como aparece na lista de modelos; online: provedor:modelo)',
            value: chosen,
            placeholder: 'ex.: gemma-4-E4B-it ou anthropic:claude-haiku-5-5',
            validate: (v) => (v.length > 200 ? 'Nome longo demais (máximo 200 caracteres).' : null),
          });
          if (typed === null || typed === undefined) {
            render();
            return;
          }

          value = typed;
        }

        value = value.trim();
        if (value === chosen) return;
        if (isOnlineName(value) && !(await ensureOnlineConsent(value))) {
          render();
          return;
        }

        await saveDefaultModel(value);
      },
    },
    h('option', { value: '', text: motorDefault ? `Padrão do motor-llm (${motorDefault})` : 'Padrão do motor-llm', selected: !chosen }),
    models.map((m) => h('option', { value: m.name, text: modelChoiceLabel(m), selected: sameModel(m.name, chosen) })),
    chosen && !known
      ? h('option', { value: chosen, text: `${chosen} (${available ? 'o motor não tem este modelo' : 'motor fechado'})`, selected: true })
      : null,
    h('option', { value: OTHER_MODEL, text: 'Outro (digitar o nome)…' }));

    return h('div', { class: 'ai-card' },
      h('label', { class: 'field' },
        h('span', { class: 'field-label', text: 'Modelo de IA padrão do ModBridge' }),
        select,
        h('span', {
          class: 'field-hint',
          text: 'Vale para todo perfil sem modelo (o "padrao") e para as opções "Modelo de IA" deixadas em "Padrão do ModBridge", '
            + 'em todos os projetos — também nos que estão rodando, a partir do próximo pedido. "Padrão do motor-llm" = o escolhido no motor, em Configurações › Modelos padrão. Um modelo escolhido aqui vale só para o ModBridge e vem antes daquele. '
            + 'Um modelo online só pode ser o padrão depois do aceite (os dados saem do computador); revogar volta para o padrão do motor.',
        })),
      isOnlineName(chosen) ? h('div', { class: 'row gap' }, onlineBadge(chosen)) : null,
      chosen && available && !known
        ? h('div', { class: 'error-text small', text: `O motor-llm não tem o modelo "${chosen}": os pedidos sem modelo vão falhar até ele existir no motor (ou escolha outro).` })
        : null);
  };

  // Modelos online (opcional): o aceite mora no motor (ai/online); o Studio mostra o texto dele e registra a decisão.
  let onlineBusy = false;

  const useAsDefault = async (name) => {
    if (!(await ensureOnlineConsent(name))) return;
    await saveDefaultModel(name);
  };

  const onlineSection = () => {
    const st = state.aiOnline;
    const card = h('div', { class: 'ai-card ai-online' },
      h('div', { class: 'game-head' },
        h('span', { class: 'game-name', text: 'Modelos online (opcional)' }),
        st && st.supported
          ? h('span', { class: `badge ${st.accepted ? 'warn' : ''}`, text: st.accepted ? 'permitidos — dados saem do computador' : 'não permitidos' })
          : null));
    if (!st) {
      card.appendChild(h('div', { class: 'muted small', text: 'Consultando o motor…' }));
      return card;
    }

    if (!st.supported) {
      card.appendChild(h('div', { class: 'muted small', text: st.error || 'Este motor-llm não tem modelos online.' }));
      return card;
    }

    card.appendChild(h('div', {
      class: 'game-message',
      text: 'Por padrão nada sai do computador: a IA roda no motor-llm, nesta máquina. Com o seu aceite (registrado no motor), '
        + 'perfis e o modelo padrão podem usar APIs externas — Claude, GPT, Grok, Gemini, DeepSeek e outros — com o nome provedor:modelo. '
        + 'Os pedidos (mensagens, prints e contexto do jogo) vão para o provedor, que tem a política dele, e o custo é seu.',
    }));
    if (st.accepted) {
      const when = st.acceptedAt ? new Date(st.acceptedAt).toLocaleString('pt-BR') : '';
      const by = st.acceptedBy === 'painel' ? 'na tela do motor' : st.acceptedBy ? `por ${st.acceptedBy}` : '';
      card.appendChild(h('div', { class: 'muted small', text: `Aceito${when ? ' em ' + when : ''}${by ? ' ' + by : ''} (texto versão ${st.textVersion}).` }));
    }

    card.appendChild(h('div', { class: 'row gap wrap' },
      st.accepted
        ? h('button', {
          type: 'button',
          class: 'btn small danger',
          text: onlineBusy ? 'Aguarde…' : 'Revogar',
          disabled: onlineBusy,
          title: 'Para os pedidos online na hora (no motor, para todos os programas) e nada mais sai do computador.',
          onclick: async () => {
            onlineBusy = true;
            render();
            try { await revokeOnlineConsent(); } finally { onlineBusy = false; if (dialogOpen) render(); }
          },
        })
        : h('button', {
          type: 'button',
          class: 'btn small primary',
          text: onlineBusy ? 'Aguarde…' : 'Ler e aceitar…',
          disabled: onlineBusy,
          onclick: async () => {
            onlineBusy = true;
            render();
            try { await openConsentDialog(); } finally { onlineBusy = false; if (dialogOpen) render(); }
          },
        })));

    // provedores: se há chave (configurada só na tela do motor) e os recomendados
    const providers = st.providers || [];
    if (providers.length) {
      const list = h('div', { class: 'ai-online-providers' });
      for (const p of providers) {
        list.appendChild(h('div', { class: 'ai-online-provider' },
          h('span', { class: 'ai-online-name', text: p.name || p.id }),
          h('span', {
            class: `badge ${p.hasKey ? 'ok' : ''}`,
            text: p.hasKey ? 'chave configurada' : 'sem chave',
            title: p.hasKey ? 'A chave fica no motor (nunca passa pelo ModBridge).' : 'Configure a chave na tela do motor-llm (Modelos › Online › Provedores).',
          }),
          h('span', { class: 'row gap wrap' }, (p.recommended || []).map((name) => h('button', {
            type: 'button',
            class: `btn small chip${sameModel(name, defaultModelSetting()) ? ' active' : ''}`,
            text: name,
            disabled: !st.accepted || !p.hasKey || savingDefault,
            title: !st.accepted
              ? 'Aceite os modelos online para usar.'
              : !p.hasKey ? 'Sem chave deste provedor no motor.' : `Usar ${name} como modelo padrão do ModBridge (${ONLINE_NOTICE}).`,
            onclick: () => useAsDefault(name),
          })))));
      }

      card.appendChild(list);
      card.appendChild(h('div', {
        class: 'field-hint',
        text: 'As chaves e a lista dos modelos de cada provedor ficam na tela do motor-llm. Num perfil, escreva o modelo como provedor:modelo e '
          + 'ponha um perfil local na reserva: sem o aceite, sem chave ou com o provedor fora, a reserva responde.',
      }));
    }

    return card;
  };

  const onlineModelRow = (m) => {
    const isModBridgeDefault = sameModel(m.name, defaultModelSetting());
    return h('div', { class: `ai-model online${m.state === 'Erro' ? ' error' : ''}` },
      h('span', { class: 'ai-model-name' },
        h('span', { class: 'ellipsis', text: m.name, title: m.name }),
        m.isDefault ? h('span', { class: 'badge simple', text: 'padrão do motor' }) : null,
        isModBridgeDefault ? h('span', { class: 'badge simple', text: 'padrão do ModBridge' }) : null),
      h('span', null, onlineBadge(m), m.error ? h('div', { class: 'error-text small', text: m.error }) : null),
      h('span', { class: 'muted small', text: [m.image ? 'imagem' : null, m.json ? 'JSON' : null, m.tools ? 'ferramentas' : null, m.thinking ? 'pensamento' : null].filter(Boolean).join(', ') || '—' }),
      h('span', { class: 'muted small', text: 'no provedor' }),
      isModBridgeDefault
        ? h('span', { class: 'muted small', text: '' })
        : h('button', {
          type: 'button',
          class: 'btn small',
          text: 'Usar como padrão',
          disabled: savingDefault,
          title: `Modelo de IA padrão do ModBridge = ${m.name} (${ONLINE_NOTICE}).`,
          onclick: () => useAsDefault(m.name),
        }));
  };

  const modelRow = (m, gpus) => {
    const load = loads.get(m.name);
    const working = busy.has(m.name);
    const loadingNow = isLoading(m) || !!load;
    const caps = [
      m.image ? 'imagem' : null,
      m.json ? 'JSON' : null,
      m.tools ? 'ferramentas' : null,
      m.thinking ? 'pensamento' : null,
      m.audio ? 'áudio' : null,
      m.video ? 'vídeo' : null,
    ].filter(Boolean);
    const memory = [];
    if (Number(m.bytesVram) > 0) memory.push(`VRAM ${formatBytes(m.bytesVram)}`);
    if (Number(m.bytesRam) > 0) memory.push(`RAM ${formatBytes(m.bytesRam)}`);

    let situation = h('span', null,
      h('span', { class: `badge model-${m.state}`, text: modelStateLabel(m.state) }),
      m.device && isReady(m) ? h('span', { class: 'muted small', text: ` ${m.device}` }) : null);
    if (loadingNow) {
      const pct = percent(load ? load.progress : m.progress);
      situation = h('span', { class: 'ai-model-loading' },
        h('div', { class: 'ai-bar' }, h('div', { class: 'ai-bar-fill', style: { width: `${pct}%` } })),
        h('span', { class: 'muted small', text: `${load && load.stage ? load.stage + ' · ' : ''}${pct}%` }));
    }

    let actions;
    if (isReady(m)) {
      actions = h('button', {
        type: 'button',
        class: 'btn small',
        text: working ? 'Aguarde…' : 'Descarregar',
        disabled: working,
        onclick: () => unload(m),
      });
    } else {
      const options = [['', 'placa padrão'], ['gpu:0', 'gpu:0'], ['gpu:1', 'gpu:1']];
      for (const g of gpus) {
        const id = `gpu:${g.index}`;
        if (!options.some(([value]) => value === id)) options.push([id, id]);
      }

      options.push(['cpu', 'cpu']);
      const chosen = devices.has(m.name) ? devices.get(m.name) : '';
      const select = h('select', {
        class: 'input small',
        title: 'Onde carregar',
        disabled: working || loadingNow,
        onchange: () => devices.set(m.name, select.value),
      }, options.map(([value, label]) => h('option', { value, text: label, selected: value === chosen })));
      actions = h('span', { class: 'row' },
        select,
        h('button', {
          type: 'button',
          class: 'btn small primary',
          text: working || loadingNow ? 'Carregando…' : 'Carregar',
          disabled: working || loadingNow,
          onclick: () => loadModel(m),
        }));
    }

    return h('div', { class: `ai-model${m.state === 'Erro' ? ' error' : ''}` },
      h('span', { class: 'ai-model-name' },
        h('span', { class: 'ellipsis', text: m.name, title: m.name }),
        m.isDefault ? h('span', { class: 'badge simple', text: 'padrão do motor' }) : null,
        sameModel(m.name, defaultModelSetting()) ? h('span', { class: 'badge simple', text: 'padrão do ModBridge' }) : null),
      h('span', null, situation, m.error ? h('div', { class: 'error-text small', text: m.error }) : null),
      h('span', { class: 'muted small', text: caps.join(', ') || '—' }),
      h('span', { class: 'muted small', text: memory.join(' · ') || '—' }),
      actions);
  };

  const loadModel = async (m) => {
    busy.add(m.name);
    render();
    try {
      const status = await rpc.request('ai/loadModel', { model: m.name, device: devices.get(m.name) || null, residency: null });
      applyStatus(status);
      dialogs.toast(`${m.name} carregado.`, 'success');
    } catch (error) {
      if (!rpc.isCancelled(error)) dialogs.toast(errorMessage(error), 'error', 8000);
    } finally {
      busy.delete(m.name);
      if (dialogOpen) render();
    }
  };

  const unload = async (m) => {
    busy.add(m.name);
    render();
    try {
      applyStatus(await rpc.request('ai/unloadModel', { model: m.name }));
      dialogs.toast(`${m.name} descarregado.`, 'info');
    } catch (error) {
      dialogs.toast(errorMessage(error), 'error', 8000);
    } finally {
      busy.delete(m.name);
      if (dialogOpen) render();
    }
  };

  // ---------------------------------------------------------------- perfis

  const loadProfiles = async () => {
    try {
      profiles = normalizeProfiles(await rpc.request('ai/profiles'));
      profilesError = '';
      profilesDirty = false;
      if (!profiles.profiles.some((p) => p.name === selectedName)) {
        selectedName = profiles.defaultProfile && profiles.profiles.some((p) => p.name === profiles.defaultProfile)
          ? profiles.defaultProfile
          : (profiles.profiles[0] || {}).name || null;
      }
    } catch (error) {
      profilesError = errorMessage(error);
    }

    if (dialogOpen && (tab === 'profiles' || tab === 'test')) render();
  };

  const markDirty = () => {
    if (!profilesDirty) {
      profilesDirty = true;
      renderTabs();
    }
  };

  /** Nomes para a lista do campo Modelo: os do motor e, com o aceite, os online recomendados (provedores com chave). */
  const modelChoices = () => {
    const list = ((state.ai && state.ai.models) || []).map((m) => ({ name: m.name, label: modelChoiceLabel(m) }));
    const st = state.aiOnline;
    if (st && st.accepted) {
      for (const p of st.providers || []) {
        if (!p.hasKey) continue;
        for (const name of p.recommended || []) {
          if (!list.some((x) => sameModel(x.name, name))) list.push({ name, label: `online · ${p.name || p.id} · ${ONLINE_NOTICE}` });
        }
      }
    }

    return list;
  };

  const renderProfiles = () => {
    const wrap = h('div', { class: 'ai-sections' });
    if (profilesError) wrap.appendChild(h('div', { class: 'error-text small', text: profilesError }));
    if (!profiles) {
      wrap.appendChild(h('div', { class: 'empty', text: 'Lendo os perfis…' }));
      return wrap;
    }

    if (!profiles.fromProject) {
      wrap.appendChild(h('div', { class: 'field-hint', text: 'Nenhum projeto aberto: estes são os perfis padrão. Abra um projeto para editar os perfis dele (seção "ai" do modbridge.project.json).' }));
    }

    if (profiles.warning) wrap.appendChild(h('div', { class: 'error-text small', text: profiles.warning }));

    // geral
    const names = profiles.profiles.map((p) => p.name);
    const defaultSelect = h('select', {
      class: 'input',
      onchange: () => {
        profiles.defaultProfile = defaultSelect.value;
        markDirty();
      },
    }, names.map((n) => h('option', { value: n, text: n, selected: n === profiles.defaultProfile })));
    const address = h('input', {
      type: 'text',
      class: 'input',
      value: profiles.address,
      placeholder: 'automático (MOTORLLM_ENDERECO → pipe://motor-llm → tcp://127.0.0.1:47950)',
      spellcheck: false,
      oninput: () => {
        profiles.address = address.value.trim();
        markDirty();
      },
    });
    const trace = h('input', {
      type: 'checkbox',
      checked: profiles.trace,
      onchange: () => {
        profiles.trace = trace.checked;
        markDirty();
      },
    });
    wrap.appendChild(h('div', { class: 'row' },
      h('label', { class: 'field grow' }, h('span', { class: 'field-label', text: 'Perfil padrão' }), defaultSelect),
      h('label', { class: 'field grow' }, h('span', { class: 'field-label', text: 'Endereço do motor' }), address)));
    wrap.appendChild(h('label', { class: 'check inline' }, trace, h('span', { text: 'Registrar as chamadas (painel IA → Chamadas)' })));

    // lista + editor
    const list = h('div', { class: 'ai-profile-list' });
    const editorEl = h('div', { class: 'ai-profile-editor' });
    const renderList = () => {
      clear(list);
      for (const p of profiles.profiles) {
        list.appendChild(h('button', {
          type: 'button',
          class: `ai-profile-item${p.name === selectedName ? ' selected' : ''}`,
          onclick: () => {
            selectedName = p.name;
            render();
          },
        },
        h('span', { class: 'ellipsis', text: p.name || '(sem nome)' }),
        p.name === profiles.defaultProfile ? h('span', { class: 'badge simple', text: 'padrão' }) : null,
        h('span', { class: 'muted small ellipsis', text: p.model || 'modelo padrão' }),
        isOnlineName(p.model) ? h('span', { class: 'badge online', text: providerLabel(providerOf(p.model)), title: `Modelo online: ${ONLINE_NOTICE}.` }) : null));
      }

      list.appendChild(h('div', { class: 'row gap' },
        h('button', {
          type: 'button',
          class: 'btn small',
          text: 'Adicionar',
          onclick: async () => {
            const name = await dialogs.promptDialog({
              title: 'Novo perfil',
              label: 'Nome do perfil (ex.: visao, rapido)',
              value: 'novo',
              validate: (value) => {
                if (!/^[A-Za-z0-9_.-]+$/.test(value)) return 'Use letras, números, _ . ou - (sem espaços).';
                if (profiles.profiles.some((p) => p.name.toLowerCase() === value.toLowerCase())) return 'Já existe um perfil com esse nome.';
                return null;
              },
            });
            if (!name) return;
            profiles.profiles.push(emptyProfile(name));
            selectedName = name;
            markDirty();
            render();
          },
        }),
        h('button', {
          type: 'button',
          class: 'btn small danger',
          text: 'Remover',
          disabled: !selectedName || selectedName === DEFAULT_PROFILE,
          title: selectedName === DEFAULT_PROFILE ? 'O perfil "padrao" sempre existe (o modelo padrão do ModBridge, escolhido na aba Motor e modelos).' : '',
          onclick: () => {
            const removed = selectedName;
            profiles.profiles = profiles.profiles.filter((p) => p.name !== removed);
            for (const p of profiles.profiles) p.fallback = (p.fallback || []).filter((f) => f !== removed);
            if (profiles.defaultProfile === removed) profiles.defaultProfile = DEFAULT_PROFILE;
            selectedName = DEFAULT_PROFILE;
            markDirty();
            render();
          },
        })));
    };

    renderList();
    const current = profiles.profiles.find((p) => p.name === selectedName);
    if (current) editorEl.appendChild(profileEditor(current, renderList));
    else editorEl.appendChild(h('div', { class: 'empty', text: 'Escolha um perfil.' }));
    wrap.appendChild(h('div', { class: 'ai-profiles' }, list, editorEl));

    wrap.appendChild(h('div', { class: 'row gap' },
      h('button', {
        type: 'button',
        class: 'btn primary',
        text: profilesBusy ? 'Salvando…' : 'Salvar no manifesto',
        disabled: !profiles.fromProject || profilesBusy,
        title: profiles.fromProject ? 'Grava a seção "ai" do modbridge.project.json (o resto do manifesto é mantido).' : 'Abra um projeto para salvar.',
        onclick: () => saveProfiles(),
      }),
      h('button', {
        type: 'button',
        class: 'btn',
        text: 'Descartar alterações',
        disabled: !profilesDirty || profilesBusy,
        onclick: () => loadProfiles(),
      }),
      h('span', { class: 'muted small', text: profilesDirty ? 'Alterações não salvas.' : '' })));
    return wrap;
  };

  const profileEditor = (p, renderList) => {
    const field = (label, input, hint) => h('label', { class: 'field grow' },
      h('span', { class: 'field-label', text: label }), input, hint ? h('span', { class: 'field-hint', text: hint }) : null);
    const text = (key, attrs = {}) => {
      const input = h('input', {
        type: 'text',
        class: 'input',
        value: p[key] === null || p[key] === undefined ? '' : String(p[key]),
        spellcheck: false,
        ...attrs,
        oninput: () => {
          p[key] = input.value;
          markDirty();
        },
      });
      return input;
    };

    const listId = `ai-models-${Math.random().toString(36).slice(2)}`;
    const model = text('model', {
      placeholder: `vazio = o modelo padrão do ModBridge (${defaultModelSetting() || (state.ai && state.ai.defaultModel ? `padrão do motor: ${state.ai.defaultModel}` : 'o padrão do motor-llm')}); online: provedor:modelo`,
      attrs: { list: listId },
    });
    const datalist = h('datalist', { id: listId }, modelChoices().map((c) => h('option', { value: c.name, label: c.label })));
    const modelBadge = h('span', { class: 'row gap' });
    const showModelBadge = () => {
      clear(modelBadge);
      const badge = onlineBadge(p.model);
      if (badge) modelBadge.appendChild(badge);
    };
    showModelBadge();
    // Escolheu um modelo online sem o aceite: o diálogo do aceite (texto do motor) abre; recusou = volta ao anterior.
    let lastModel = p.model || '';
    model.addEventListener('change', async () => {
      const value = model.value.trim();
      if (isOnlineName(value) && !sameModel(value, lastModel) && !(await ensureOnlineConsent(value))) {
        p.model = lastModel;
        model.value = lastModel;
        dialogs.toast('Sem o aceite dos modelos online, o perfil continua com o modelo anterior.', 'info', 5000);
      } else {
        lastModel = value;
      }

      showModelBadge();
      renderList();
    });

    const device = h('select', {
      class: 'input',
      onchange: () => {
        p.device = device.value || null;
        markDirty();
      },
    }, [['', 'a do motor'], ['gpu:0', 'gpu:0'], ['gpu:1', 'gpu:1'], ['cpu', 'cpu']]
      .map(([value, label]) => h('option', { value, text: label, selected: (p.device || '') === value })));

    const preload = h('input', {
      type: 'checkbox',
      checked: !!p.preload,
      onchange: () => {
        p.preload = preload.checked;
        markDirty();
      },
    });

    const system = h('textarea', {
      class: 'input mono',
      rows: 4,
      value: p.system || '',
      spellcheck: false,
      placeholder: 'Instruções fixas do perfil (o cérebro/pedido pode somar as dele).',
      oninput: () => {
        p.system = system.value;
        markDirty();
      },
    });

    const think = h('select', {
      class: 'input',
      onchange: () => {
        p.think = think.value === '' ? null : think.value === 'true';
        markDirty();
      },
    }, [['', 'padrão do modelo'], ['true', 'sim'], ['false', 'não']]
      .map(([value, label]) => h('option', { value, text: label, selected: String(p.think === null || p.think === undefined ? '' : p.think) === value })));

    const imageTokens = h('select', {
      class: 'input',
      onchange: () => {
        p.imageTokens = Number(imageTokens.value);
        markDirty();
      },
    }, IMAGE_TOKENS.map((n) => h('option', { value: String(n), text: String(n), selected: Number(p.imageTokens) === n })));

    const others = profiles.profiles.map((x) => x.name).filter((n) => n !== p.name);
    const fallback = h('input', {
      type: 'text',
      class: 'input',
      value: (p.fallback || []).join(', '),
      placeholder: others.length ? `ex.: ${others.join(', ')}` : 'outros perfis, em ordem',
      spellcheck: false,
      oninput: () => {
        p.fallback = fallback.value.split(/[\s,;]+/).map((f) => f.trim()).filter(Boolean);
        markDirty();
      },
    });

    const name = h('input', {
      type: 'text',
      class: 'input',
      value: p.name,
      spellcheck: false,
      disabled: p.name === DEFAULT_PROFILE,
      title: p.name === DEFAULT_PROFILE ? 'O perfil "padrao" não pode ser renomeado.' : '',
      onchange: () => {
        const value = name.value.trim();
        if (!/^[A-Za-z0-9_.-]+$/.test(value) || profiles.profiles.some((x) => x !== p && x.name.toLowerCase() === value.toLowerCase())) {
          dialogs.toast('Nome inválido ou repetido.', 'warning');
          name.value = p.name;
          return;
        }

        const old = p.name;
        p.name = value;
        for (const x of profiles.profiles) x.fallback = (x.fallback || []).map((f) => (f === old ? value : f));
        if (profiles.defaultProfile === old) profiles.defaultProfile = value;
        selectedName = value;
        markDirty();
        renderList();
      },
    });

    return h('div', { class: 'form' },
      datalist,
      h('div', { class: 'row' }, field('Nome', name), h('label', { class: 'field grow' },
        h('span', { class: 'field-label', text: 'Modelo' }), model, modelBadge)),
      h('div', { class: 'row' },
        field('Placa', device),
        h('label', { class: 'check inline ai-preload' }, preload, h('span', { text: 'Carregar ao iniciar o projeto (preload)' }))),
      field('System do perfil', system),
      h('div', { class: 'row' },
        field('Máx. tokens', text('maxTokens', { placeholder: 'padrão' })),
        field('Temperatura', text('temperature', { placeholder: 'padrão' })),
        field('Pensar (think)', think),
        field('Prioridade', text('priority'))),
      h('div', { class: 'row' },
        field('Tokens por imagem', imageTokens),
        field('Tokens de contexto', text('contextTokens')),
        field('Teto da conversa (0 = sem)', text('conversationTokens')),
        field('Tempo máx. (ms)', text('timeoutMs')),
        field('Chamadas/min (0 = sem limite)', text('maxCallsPerMinute'))),
      field('Reserva (fallback)', fallback, 'Perfis tentados em ordem quando este não serve (modelo ausente, sem imagem/ferramentas/JSON) ou falha. '
        + 'Vale entre local e online: num perfil online, ponha um perfil local aqui — sem o aceite, sem chave ou com o provedor fora, ele responde.'));
  };

  const saveProfiles = async () => {
    if (!profiles || !profiles.fromProject) return;
    const manifest = state.project && state.project.manifestPath;
    const open = manifest ? editor.findTab(manifest) : null;
    if (open && editor.isDirty(open)) {
      dialogs.toast('O modbridge.project.json tem alterações não salvas no editor: salve ou descarte antes de salvar os perfis.', 'warning', 7000);
      return;
    }

    profilesBusy = true;
    render();
    try {
      const saved = await rpc.request('ai/saveProfiles', {
        defaultProfile: profiles.defaultProfile,
        address: profiles.address || null,
        trace: profiles.trace,
        profiles: profiles.profiles.map(serializeProfile),
        fromProject: true,
      });
      profiles = normalizeProfiles(saved);
      profilesDirty = false;
      profilesError = '';
      dialogs.toast('Perfis salvos no modbridge.project.json.', 'success');
    } catch (error) {
      profilesError = errorMessage(error);
    } finally {
      profilesBusy = false;
      if (dialogOpen) render();
    }
  };

  // ---------------------------------------------------------------- testar perfil

  const renderTest = () => {
    const wrap = h('div', { class: 'ai-sections' });
    const names = profiles ? profiles.profiles.map((p) => p.name) : [DEFAULT_PROFILE];
    if (!test.profile || !names.includes(test.profile)) test.profile = (profiles && profiles.defaultProfile) || DEFAULT_PROFILE;

    const sessionText = state.session
      ? `Sessão de jogo: ${state.session.id} (${state.session.game}) — print e contexto disponíveis, com reserva e rastro como nos scripts.`
      : 'Sem sessão de jogo: o teste vai direto ao motor, sem print e sem contexto (e sem rastro).';
    wrap.appendChild(h('div', { class: 'field-hint', text: sessionText }));
    if (profilesDirty) {
      wrap.appendChild(h('div', { class: 'field-hint', text: 'Atenção: o teste usa os perfis SALVOS no manifesto (há alterações não salvas na aba Perfis).' }));
    }

    const profile = h('select', {
      class: 'input',
      onchange: () => { test.profile = profile.value; },
    }, names.map((n) => h('option', { value: n, text: n, selected: n === test.profile })));
    const prompt = h('textarea', {
      class: 'input',
      rows: 4,
      value: test.prompt,
      oninput: () => { test.prompt = prompt.value; },
    });
    const withScreen = h('input', {
      type: 'checkbox',
      checked: test.withScreen,
      disabled: !state.session,
      onchange: () => { test.withScreen = withScreen.checked; },
    });
    const withContext = h('input', {
      type: 'checkbox',
      checked: test.withContext,
      disabled: !state.session,
      onchange: () => { test.withContext = withContext.checked; },
    });

    wrap.appendChild(h('label', { class: 'field' }, h('span', { class: 'field-label', text: 'Perfil' }), profile));
    wrap.appendChild(h('label', { class: 'field' }, h('span', { class: 'field-label', text: 'Pedido' }), prompt));
    wrap.appendChild(h('div', { class: 'row wrap' },
      h('label', { class: 'check inline' }, withScreen, h('span', { text: 'Com print da tela do jogo' })),
      h('label', { class: 'check inline' }, withContext, h('span', { text: 'Com contexto do jogo (jogador, mundo, arredores, eventos)' }))));
    wrap.appendChild(h('div', { class: 'row gap' },
      h('button', {
        type: 'button',
        class: 'btn primary',
        text: test.running ? 'Testando…' : 'Testar',
        disabled: test.running,
        onclick: () => runTest(),
      })));

    if (test.error) wrap.appendChild(h('div', { class: 'error-text small', text: test.error }));
    const r = test.result;
    if (r) {
      const ok = r.outcome === 'ok' || r.outcome === 'fallback';
      wrap.appendChild(h('div', { class: `ai-card ${ok ? 'ai-ready' : 'ai-closed'}` },
        h('div', { class: 'row' },
          h('span', { class: `badge outcome-${r.outcome}`, text: r.outcome }),
          h('span', { class: 'muted small', text: `${r.profile}${r.model ? ' → ' + r.model : ''} · ${r.elapsedMs} ms` }),
          h('span', { class: 'grow' }),
          r.traceId
            ? h('button', {
              type: 'button',
              class: 'btn small',
              text: 'Ver no painel IA',
              onclick: () => {
                emit('aiShowCall', r.traceId);
                if (closeDialog) closeDialog(null);
              },
            })
            : null),
        r.text ? h('pre', { class: 'ai-pre', text: r.text }) : null,
        r.error ? h('div', { class: 'error-text small', text: r.error }) : null,
        r.consentRequired
          ? h('div', { class: 'row gap' }, h('button', {
            type: 'button',
            class: 'btn small primary',
            text: 'Ler e aceitar os modelos online…',
            onclick: async () => {
              if (await openConsentDialog()) {
                test.result = null;
                render();
              }
            },
          }))
          : null,
        r.note ? h('div', { class: 'field-hint', text: r.note }) : null));
    }

    return wrap;
  };

  const runTest = async () => {
    if (!test.prompt.trim()) {
      test.error = 'Escreva o pedido.';
      render();
      return;
    }

    test.running = true;
    test.error = '';
    render();
    try {
      test.result = await rpc.request('ai/test', {
        profile: test.profile || null,
        prompt: test.prompt,
        withScreen: !!(state.session && test.withScreen),
        withContext: !!(state.session && test.withContext),
      });
    } catch (error) {
      test.result = null;
      test.error = errorMessage(error);
    } finally {
      test.running = false;
      if (dialogOpen && tab === 'test') render();
    }
  };

  // ---------------------------------------------------------------- abrir

  // O motor muda sozinho (carregando, pronto, fechou): só a aba "Motor e modelos" se redesenha (as outras têm campos
  // em edição).
  const offAi = on('ai', () => { if (tab === 'motor') render(); });
  const offLoad = on('aiLoad', () => { if (tab === 'motor') render(); });
  const offProject = on('project', () => { if (!profilesDirty) loadProfiles(); });
  const offSession = on('session', () => { if (tab === 'test') render(); });
  const offOnline = on('aiOnline', () => { if (tab === 'motor') render(); });

  render();
  loadProfiles();
  if (!state.ai) refreshStatus();
  refreshOnline();

  try {
    await dialogs.modal({
      title: 'IA e modelos',
      body: ({ close }) => {
        closeDialog = close;
        return root;
      },
      width: 980,
      className: 'modal-large ai-modal',
      // Sem botão "primário": Enter nos campos dos perfis não fecha o diálogo.
      buttons: [{ label: 'Fechar', value: null }],
    });
  } finally {
    offAi();
    offLoad();
    offProject();
    offSession();
    offOnline();
    dialogOpen = false;
  }

  if (profilesDirty) {
    dialogs.toast('Os perfis editados não foram salvos (abra "IA e modelos" → Perfis do projeto → Salvar no manifesto).', 'warning', 7000);
  }
}
