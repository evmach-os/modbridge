// IA (motor-llm): status (notificações ai/status e ai/loadProgress), o aceite dos modelos online (registrado NO MOTOR, com o texto
// dele: ai/online, ai/acceptOnline, ai/revokeOnline) e a tela IA, o único lugar em que a IA padrão se escolhe e se
// testa. A IA de um projeto fica nas Opções dele (natives.js); os perfis que o código cita, em ai-profiles.js.

import * as rpc from './rpc.js';
import { state, emit, on } from './state.js';
import { h, clear, errorMessage } from './util.js';
import * as dialogs from './dialogs.js';
import * as commands from './commands.js';
import * as projectAi from './project-ai.js';
import { modelPicker } from './ai-picker.js';
import { testBox } from './ai-test.js';
import { AGENT_PANELS, commonAgentModel } from './ai-choice.js';
import { setRow, toggleRow, select, section, more } from './ui.js';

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

/** O modelo de IA padrão do ModBridge escolhido na tela IA (aiDefaultModel; '' = o padrão do motor-llm). */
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
          + 'conectados a ele e pode ser revogado a qualquer momento (tela IA, Modelos online, ou na tela do motor).',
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
    dialogs.toast('Modelos online permitidos: os pedidos a eles saem do computador. Revogue na tela IA › Modelos online.', 'success', 7000);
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

// ---------------------------------------------------------------- a tela IA

/** Texto da escolha vazia do seletor do modelo padrão. */
function motorDefaultText() {
  const name = state.ai && state.ai.defaultModel;
  return name ? `O padrão do motor-llm (${name})` : 'O padrão do motor-llm';
}

/** Tela IA: ligar, escolher o modelo padrão e testar; no Studio, também o modelo de criar. O resto fica recolhido. */
export async function openAiPage(page) {
  const studio = state.mode === 'studio';
  const devices = new Map(); // modelo → placa escolhida
  const busy = new Set(); // modelos com pedido em andamento
  const situation = h('span', { attrs: { 'aria-live': 'polite' } });
  const switches = h('div');
  const project = h('p', { class: 'muted' });
  const online = h('div');
  const models = h('div');
  const technical = h('div');
  const button = (text, onclick, options = {}) => h('button', { type: 'button', class: `btn${options.kind ? ` ${options.kind}` : ''}`, text, onclick, disabled: !!options.disabled, title: options.title || '' });

  // ---------------------------------------------------------------- ligar

  const renderStatus = () => {
    const s = state.ai;
    const short = shortStatus(s);
    situation.className = `tag ${short.kind === 'ready' ? 'ok' : short.kind === 'off' ? '' : 'warn'}`;
    situation.textContent = short.kind === 'ready' ? 'Funcionando neste computador' : short.text;
    clear(switches);
    if (s && s.enabled && !s.available) {
      switches.append(h('div', { class: 'banner inset' },
        h('span', { text: s.canStartMotor ? 'O programa que roda a IA está fechado.' : 'O programa que roda a IA está fechado. Abra o MotorLLM.exe uma vez, e o ModBridge guarda onde ele fica.' }),
        h('div', { class: 'acts' }, s.canStartMotor ? button('Abrir agora', startMotor, { kind: 'primary' }) : button('Procurar de novo', refreshStatus))));
    }

    switches.append(
      toggleRow('Usar a IA', 'Para personagens que conversam e para criar mods', state.settings.aiEnabled !== false, async (on) => {
        if (await commands.updateSettings({ aiEnabled: on })) await refreshStatus();
      }),
      toggleRow('Abrir o motor de IA junto', 'Desligado, abra o motor-llm quando for usar', !!state.settings.startMotorWithStudio, (on) => commands.updateSettings({ startMotorWithStudio: on })));
  };

  // ---------------------------------------------------------------- o modelo padrão e o de criar

  const standard = modelPicker({
    value: defaultModelSetting(),
    first: motorDefaultText,
    label: 'Modelo padrão',
    onChange: async (value) => {
      const updated = await commands.updateSettings({ aiDefaultModel: value });
      standard.set(defaultModelSetting());
      if (updated) dialogs.toast(value ? `Modelo padrão: ${value}.` : 'Modelo padrão: o do motor-llm.', 'success');
    },
  });
  const test = testBox({ profile: () => 'modelo:padrao', close: () => {}, label: 'Testar o modelo' });

  const EACH = 'Cada painel com o seu';
  const agentHost = h('div', { class: 'agent-model' });
  const agentNote = h('p', { class: 'muted' });
  let agents = null;
  const renderAgents = () => {
    if (agents) agents.dispose();
    const saved = projectAi.agentModels();
    const common = commonAgentModel(saved);
    agents = modelPicker({
      value: common || '',
      first: () => (common === null ? EACH : 'O mesmo do projeto'),
      label: 'Modelo para criar',
      onChange: (value) => {
        projectAi.setAgentModel(value);
        renderAgents();
      },
    });
    clear(agentHost);
    agentHost.append(agents.el);
    if (common === null) agentHost.append(button('Usar o do projeto em todos', () => { projectAi.setAgentModel(''); renderAgents(); }));
    agentNote.textContent = common === null
      ? Object.entries(AGENT_PANELS).map(([key, name]) => `${name}: ${saved[key] || 'o do projeto'}`).join('. ')
      : 'Vale em Criar mod, Programar e Blender. Um modelo maior costuma errar menos ao escrever código. O jogo continua com o do projeto.';
  };
  if (studio) renderAgents();

  const renderProject = () => {
    clear(project);
    if (!state.project) {
      project.append('Vale para todos os mods que não escolheram outro.');
      return;
    }

    const { model, from } = projectAi.modelInUse();
    project.append(
      from === 'project' ? `O projeto "${state.project.name}" usa outro: ${model}. ` : `O projeto "${state.project.name}" usa o padrão. `,
      h('button', { type: 'button', class: 'link-btn inline', text: 'Trocar neste projeto', onclick: () => commands.openOptions() }));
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
    const providers = (st.providers || []).map((p) => `${p.name || p.id}${p.hasKey ? ' (com chave)' : ''}`).join(', ');
    online.append(section('Modelos online',
      setRow(st.accepted ? `Permitidos: ${ONLINE_NOTICE}` : 'Não permitidos',
        `Mensagens, prints e contexto do jogo vão para o provedor, e o custo é seu.${st.accepted && st.acceptedAt ? ` Permitido em ${new Date(st.acceptedAt).toLocaleDateString('pt-BR')}.` : ''}`,
        st.accepted ? button('Deixar de permitir', act(revokeOnlineConsent), { kind: 'danger', disabled: onlineBusy }) : button('Ler e permitir', act(() => openConsentDialog()), { disabled: onlineBusy })),
      h('p', { class: 'muted small', text: `${providers ? `${providers}. ` : ''}As chaves ficam na tela do motor-llm e nunca passam pelo ModBridge.` })));
  };

  // ---------------------------------------------------------------- modelos deste computador

  const renderModels = () => {
    clear(models);
    const s = state.ai;
    if (!s || !s.available) return;
    const list = (s.models || []).filter((m) => !isOnlineModel(m));
    models.append(h('p', { class: 'muted', text: list.length
      ? 'O motor carrega sozinho no primeiro pedido. Carregar antes evita a espera; descarregar libera a memória.'
      : 'Nenhum modelo ainda. Baixe um na tela do motor-llm.' }), ...list.map((m) => modelRow(m, s.gpus || [])));
  };

  const modelRow = (m, gpus) => {
    const load = loads.get(m.name);
    const working = busy.has(m.name);
    const loadingNow = isLoading(m) || !!load;
    const accepts = [['image', 'imagem'], ['audio', 'áudio'], ['video', 'vídeo'], ['tools', 'ferramentas'], ['thinking', 'pensamento']].filter(([key]) => m[key]).map(([, name]) => name);
    const isDefault = defaultModelSetting() ? sameModel(m.name, defaultModelSetting()) : m.isDefault;
    const facts = [
      loadingNow ? `carregando, ${percent(load ? load.progress : m.progress)}%` : modelStateLabel(m.state),
      m.device && isReady(m) ? m.device : '',
      Number(m.bytesVram) > 0 ? `${formatBytes(m.bytesVram)} de vídeo` : '',
      Number(m.bytesRam) > 0 ? `${formatBytes(m.bytesRam)} de memória` : '',
      accepts.length ? `aceita ${accepts.join(', ')}` : '',
    ].filter(Boolean).join(', ');
    let actions;
    if (isReady(m)) {
      actions = button(working ? 'Aguarde…' : 'Descarregar', () => unload(m), { disabled: working });
    } else {
      const options = [['', 'Placa padrão'], ...gpus.map((g) => [`gpu:${g.index}`, g.name || `Placa ${g.index}`]), ['cpu', 'Processador']];
      const where = select({ options, value: devices.get(m.name) || '', label: `Onde carregar ${m.name}`, onChange: (value) => devices.set(m.name, value) });
      where.disabled = working || loadingNow;
      actions = [where, button(working || loadingNow ? 'Carregando…' : 'Carregar', () => loadModel(m), { disabled: working || loadingNow })];
    }

    return setRow(isDefault ? `${m.name} (padrão)` : m.name, m.error ? h('span', { class: 'error-text', text: m.error }) : facts, actions);
  };

  const withModel = async (m, method, params, done) => {
    busy.add(m.name);
    renderModels();
    try {
      applyStatus(await rpc.request(method, params));
      dialogs.toast(done, 'success');
    } catch (error) {
      if (!rpc.isCancelled(error)) dialogs.toast(errorMessage(error), 'error', 8000);
    } finally {
      busy.delete(m.name);
      if (page.active) renderModels();
    }
  };
  const loadModel = (m) => withModel(m, 'ai/loadModel', { model: m.name, device: devices.get(m.name) || null, residency: null }, `${m.name} carregado.`);
  const unload = (m) => withModel(m, 'ai/unloadModel', { model: m.name }, `${m.name} descarregado.`);

  // ---------------------------------------------------------------- avançado

  const path = h('input', {
    type: 'text',
    class: 'input',
    spellcheck: false,
    value: state.settings.motorLlmPath || '',
    placeholder: 'achado sozinho',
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
    technical.append(...(s.gpus || []).map((g) => setRow(g.name || `Placa ${g.index}`, `${formatBytes(g.vramFree)} livres de ${formatBytes(g.vramTotal)}`, null)),
      h('p', { class: 'muted small', text: [s.motorVersion && `motor-llm ${s.motorVersion}`, s.address, `${s.sessions} programa(s) conectado(s)`, `${s.queued} pedido(s) na fila`].filter(Boolean).join(', ') }));
  };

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
  await page.show({
    title: 'IA',
    actions: situation,
    body: [
      switches,
      section('Modelo padrão', standard.el, project, test.el),
      studio ? section('Modelo para criar', agentHost, agentNote) : null,
      online,
      h('div', { class: 'sec' },
        more('Modelos deste computador', models),
        more('Avançado: placas de vídeo e caminho do motor', setRow('Caminho do MotorLLM.exe', 'Vazio, o ModBridge acha sozinho quando ele abre', path), technical)),
    ],
  });
  off.forEach((stop) => stop());
  for (const part of [standard, agents, test]) if (part) part.dispose();
}
