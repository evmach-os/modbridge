// IA (motor-llm): status (notificações ai/status e ai/loadProgress), o aceite dos modelos online (registrado NO MOTOR, com o texto
// dele: ai/online, ai/acceptOnline, ai/revokeOnline) e o diálogo "IA e modelos", o único lugar em que a IA padrão se escolhe e se
// testa. A IA de um projeto fica nas Opções dele (natives.js); os perfis que o código cita, em ai-profiles.js.

import * as rpc from './rpc.js';
import { state, emit, on } from './state.js';
import { icons } from './icons.js';
import { h, clear, errorMessage } from './util.js';
import * as dialogs from './dialogs.js';
import * as commands from './commands.js';
import * as projectAi from './project-ai.js';
import { modelPicker } from './ai-picker.js';
import { testBox } from './ai-test.js';
import { AGENT_PANELS, commonAgentModel } from './ai-choice.js';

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

/** Texto da escolha vazia da IA de um projeto ("A padrão (…)"): o modelo que ele usa agora. */
export function defaultModelLabel(status = state.ai) {
  const chosen = defaultModelSetting();
  if (chosen) return `A padrão (${chosen})`;
  const motor = status && status.defaultModel;
  return motor ? `A padrão (${motor})` : 'A padrão do motor-llm';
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

// ---------------------------------------------------------------- diálogo "IA e modelos"

let dialogOpen = false;

/** Texto da escolha vazia do seletor da IA padrão. */
function motorDefaultText() {
  const name = state.ai && state.ai.defaultModel;
  return name ? `A padrão do motor-llm (${name})` : 'A padrão do motor-llm';
}

/** "IA e modelos": o único lugar para ligar, escolher a padrão, testar, permitir as online e carregar modelos. Um por vez. */
export async function openAiDialog() {
  if (dialogOpen) return;
  dialogOpen = true;

  let closeDialog = () => {};
  const devices = new Map(); // modelo → placa escolhida
  const busy = new Set(); // modelos com pedido em andamento
  const status = h('div');
  const project = h('div', { class: 'ai-in-project' });
  const online = h('div');
  const models = h('div', { class: 'ai-sections' });
  const technical = h('div', { class: 'ai-sections' });

  // ---------------------------------------------------------------- motor

  const renderStatus = () => {
    const s = state.ai;
    const short = shortStatus(s);
    const enabled = h('input', {
      type: 'checkbox',
      checked: state.settings.aiEnabled !== false,
      onchange: async () => {
        if (await commands.updateSettings({ aiEnabled: enabled.checked })) await refreshStatus();
      },
    });
    const startWith = h('input', {
      type: 'checkbox',
      checked: !!state.settings.startMotorWithStudio,
      onchange: () => commands.updateSettings({ startMotorWithStudio: startWith.checked }),
    });
    const closed = !!s && s.enabled && !s.available;
    clear(status);
    status.appendChild(h('div', { class: `ai-card ai-${short.kind}` },
      h('div', { class: 'game-head' },
        h('span', { class: `ai-dot ${short.kind}` }),
        h('span', { class: 'game-name', text: 'motor-llm' }),
        h('span', { class: `badge ${short.kind === 'ready' ? 'ok' : short.kind === 'off' ? '' : 'warn'}`, text: short.text })),
      h('div', {
        class: 'game-message',
        text: closed
          ? s.canStartMotor
            ? 'O programa que roda a IA está fechado. Abra-o para ver os modelos.'
            : 'O programa que roda a IA está fechado. Abra o MotorLLM.exe uma vez: o ModBridge guarda onde ele fica.'
          : 'O programa que roda a IA neste computador. Baixar modelos, chaves e vozes ficam na tela dele.',
      }),
      closed ? h('div', { class: 'row gap' },
        h('button', { type: 'button', class: 'btn small primary', text: 'Abrir motor-llm', disabled: !s.canStartMotor, title: s.motorPath || '', onclick: startMotor }),
        h('button', { type: 'button', class: 'btn small', text: 'Procurar de novo', onclick: refreshStatus })) : null,
      h('div', { class: 'row gap wrap' },
        h('label', { class: 'check inline' }, enabled, h('span', { text: 'IA ligada' })),
        h('label', { class: 'check inline' }, startWith, h('span', { text: 'Abrir o motor-llm junto com o ModBridge' })))));
  };

  // ---------------------------------------------------------------- a padrão, a do projeto e a dos painéis de criar

  const standard = modelPicker({
    value: defaultModelSetting(),
    first: motorDefaultText,
    label: 'IA padrão',
    onChange: async (value) => {
      const updated = await commands.updateSettings({ aiDefaultModel: value });
      standard.set(defaultModelSetting());
      if (updated) dialogs.toast(value ? `IA padrão: ${value}.` : 'IA padrão: a do motor-llm.', 'success');
    },
  });
  const test = testBox({ profile: () => 'modelo:padrao', close: () => closeDialog(null), label: 'Testar a padrão' });

  const EACH = 'Cada painel com a sua';
  const agentHost = h('div');
  const agentNote = h('span', { class: 'field-hint' });
  let agents = null;
  const renderAgents = () => {
    if (agents) agents.dispose();
    const saved = projectAi.agentModels();
    const common = commonAgentModel(saved);
    agents = modelPicker({
      value: common || '',
      first: () => (common === null ? EACH : 'A mesma do projeto'),
      label: 'IA para criar e programar',
      onChange: (value) => {
        projectAi.setAgentModel(value);
        renderAgents();
      },
    });
    clear(agentHost);
    agentHost.append(agents.el);
    if (common === null) {
      agentHost.append(h('button', { type: 'button', class: 'link-btn', text: 'Usar a do projeto nos três', onclick: () => { projectAi.setAgentModel(''); renderAgents(); } }));
    }

    agentNote.textContent = common === null
      ? Object.entries(AGENT_PANELS).map(([key, name]) => `${name}: ${saved[key] || 'a do projeto'}`).join(' · ')
      : 'Um modelo maior costuma errar menos ao escrever código. O jogo continua com a IA do projeto.';
    return common !== '';
  };
  const agentOpen = renderAgents();

  const renderProject = () => {
    clear(project);
    if (!state.project) return;
    const { model, from } = projectAi.modelInUse();
    project.append(
      h('span', { text: from === 'project' ? `O projeto "${state.project.name}" usa outra: ${model}.` : `O projeto "${state.project.name}" usa a padrão.` }),
      h('button', { type: 'button', class: 'link-btn', text: 'Trocar neste projeto…', onclick: () => { closeDialog(null); commands.openOptions(); } }));
  };

  // ---------------------------------------------------------------- modelos online

  let onlineBusy = false;
  const renderOnline = () => {
    clear(online);
    const st = state.aiOnline;
    if (!(state.ai && state.ai.available) || !st || !st.supported) return;
    const act = (work) => async () => {
      onlineBusy = true;
      renderOnline();
      try {
        await work();
      } finally {
        onlineBusy = false;
        renderOnline();
      }
    };
    const when = st.accepted && st.acceptedAt ? ` Permitido em ${new Date(st.acceptedAt).toLocaleDateString('pt-BR')}.` : '';
    online.append(h('div', { class: 'ai-card ai-online' },
      h('div', { class: 'game-head' },
        h('span', { class: 'game-name', text: 'Modelos online (opcional)' }),
        h('span', { class: `badge ${st.accepted ? 'warn' : ''}`, text: st.accepted ? ONLINE_NOTICE : 'não permitidos' })),
      h('div', {
        class: 'game-message',
        text: `Claude, GPT, Gemini e outros. Mensagens, prints e contexto do jogo vão para o provedor, e o custo é seu.${when}`,
      }),
      h('div', { class: 'ai-online-providers' }, (st.providers || []).map((p) => h('div', { class: 'ai-online-provider' },
        h('span', { class: 'ai-online-name', text: p.name || p.id }),
        h('span', { class: `badge ${p.hasKey ? 'ok' : ''}`, text: p.hasKey ? 'com chave' : 'sem chave' })))),
      h('div', { class: 'field-hint', text: 'As chaves ficam na tela do motor-llm e nunca passam pelo ModBridge.' }),
      h('div', { class: 'row' }, st.accepted
        ? h('button', { type: 'button', class: 'btn small danger', text: 'Revogar', disabled: onlineBusy, onclick: act(revokeOnlineConsent) })
        : h('button', { type: 'button', class: 'btn small', text: 'Ler e permitir…', disabled: onlineBusy, onclick: act(() => openConsentDialog()) }))));
  };

  // ---------------------------------------------------------------- modelos deste computador

  const renderModels = () => {
    clear(models);
    const s = state.ai;
    if (!s || !s.available) return;
    const list = (s.models || []).filter((m) => !isOnlineModel(m));
    models.append(h('div', { class: 'field-label', text: 'Modelos neste computador' }));
    if (!list.length) {
      models.append(h('div', { class: 'field-hint', text: 'Nenhum ainda. Baixe um na tela do motor-llm.' }));
      return;
    }

    models.append(
      h('div', { class: 'ai-models' },
        h('div', { class: 'ai-model ai-model-head' },
          h('span', { text: 'Modelo' }), h('span', { text: 'Situação' }), h('span', { text: 'Aceita' }), h('span', { text: 'Memória' }), h('span', { text: '' })),
        list.map((m) => modelRow(m, s.gpus || []))),
      h('div', { class: 'field-hint', text: 'O motor carrega sozinho no primeiro pedido. Carregar antes evita a espera; Descarregar libera a memória.' }));
  };

  const render = () => renderModels();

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
        (defaultModelSetting() ? sameModel(m.name, defaultModelSetting()) : m.isDefault) ? h('span', { class: 'badge simple', text: 'padrão' }) : null),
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

  // ---------------------------------------------------------------- avançado

  const path = h('input', {
    type: 'text',
    class: 'input grow',
    spellcheck: false,
    value: state.settings.motorLlmPath || '',
    placeholder: 'detectado sozinho quando o motor-llm abre',
    attrs: { 'aria-label': 'Caminho do MotorLLM.exe' },
    onchange: async () => {
      const exe = path.value.trim().replace(/^"|"$/g, '');
      if (exe && !/\.exe$/i.test(exe)) {
        dialogs.toast('Informe o MotorLLM.exe, ou deixe vazio.', 'warning');
      } else {
        await commands.updateSettings({ motorLlmPath: exe });
        await refreshStatus();
      }

      path.value = state.settings.motorLlmPath || '';
    },
  });
  const renderTechnical = () => {
    clear(technical);
    const s = state.ai;
    if (!s || !s.available) return;
    technical.append(h('div', {
      class: 'muted small',
      text: [s.motorVersion && `motor-llm ${s.motorVersion}`, s.address, `${s.sessions} programa(s) conectado(s)`, `${s.queued} pedido(s) na fila`].filter(Boolean).join(' · '),
    }));
    technical.append(h('div', { class: 'ai-gpus' }, (s.gpus || []).map((g) => {
      const total = Number(g.vramTotal) || 0;
      const free = Number(g.vramFree) || 0;
      const used = total > 0 ? Math.round(((total - free) / total) * 100) : 0;
      return h('div', { class: 'ai-gpu' },
        h('div', { class: 'row' },
          h('span', { class: 'ai-gpu-icon', html: icons.chip }),
          h('span', { class: 'game-target-name ellipsis grow', text: `gpu:${g.index} — ${g.name}`, title: g.name })),
        h('div', { class: 'ai-bar', title: `${used}% em uso` }, h('div', { class: 'ai-bar-fill', style: { width: `${used}%` } })),
        h('div', { class: 'muted small', text: `${formatBytes(free)} livres de ${formatBytes(total)}` }));
    })));
  };

  // ---------------------------------------------------------------- abrir

  const root = h('div', { class: 'ai-dialog ai-sections' },
    status,
    h('div', { class: 'ai-card' },
      h('div', { class: 'field' },
        h('span', { class: 'field-label', text: 'IA padrão' }),
        standard.el,
        h('span', { class: 'field-hint', text: 'Vale em todos os projetos que não escolheram outra, já no próximo pedido.' })),
      project,
      test.el,
      h('details', { class: 'more', open: agentOpen },
        h('summary', { text: 'Outra IA para Criar mod, Programar e Blender' }),
        agentHost, agentNote)),
    online,
    models,
    h('details', { class: 'more' }, h('summary', { text: 'Avançado: placas e caminho do motor' }),
      h('label', { class: 'field' }, h('span', { class: 'field-label', text: 'Caminho do MotorLLM.exe' }), path),
      technical));

  const renderAll = () => {
    renderStatus();
    renderProject();
    renderOnline();
    renderModels();
    renderTechnical();
  };
  renderAll();
  if (!state.ai) refreshStatus();
  refreshOnline();
  const off = [on('ai', renderAll), on('settings', renderAll), on('aiOnline', renderOnline), on('projectAi', renderProject), on('aiLoad', renderModels)];

  try {
    await dialogs.modal({
      title: 'IA e modelos',
      body: ({ close }) => {
        closeDialog = close;
        return root;
      },
      width: 820,
      className: 'modal-large ai-modal',
      // Sem botão "primário": Enter num campo não fecha o diálogo.
      buttons: [{ label: 'Fechar', value: null }],
    });
  } finally {
    off.forEach((stop) => stop());
    for (const part of [standard, agents, test]) part.dispose();
    dialogOpen = false;
  }
}
