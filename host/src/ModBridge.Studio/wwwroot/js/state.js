// Estado da aplicação + barramento de eventos simples entre os módulos.
//
// Eventos emitidos:
//   settings   (settings)        configurações mudaram
//   project    (projectInfo|null) projeto aberto/fechado/árvore atualizada
//   projectOpened (projectInfo)  o usuário (ou o início do Studio) abriu/criou/copiou um projeto — não a cada atualização
//                                 da árvore nem ao religar/tornar seu um nativo; open-with-ai.js abre a IA sozinha
//   bridge     (bridgeStatus)    status da conexão com o bridge
//   session    (sessionDetails|null)
//   run        (runState)
//   actions    ({running, actions})
//   tabs       ()                abas mudaram (abrir/fechar/sujo)
//   activeTab  (tab|null)
//   cursor     ({lineNumber, column}|null)
//   dirty      (count)
//   runtime    (runtimeStatus)   bridge supervisionado + projeto ativo (agente em segundo plano)
//   games      (gameStatus[])    status por jogo (mod instalado → conectado → scripts rodando)
//   ai         (aiStatus)        IA local: motor-llm, modelos, placas (notificação ai/status)
//   aiLoad     ({model, stage, progress, done, error}) progresso de carregamento de modelo
//   projectAi  (projectAi|null) a IA do projeto aberto, ou a dos painéis de criar, mudou (project-ai.js)
//   openAiDialog ()              abrir "IA e modelos" (de um diálogo que não importa o ai.js)
//   sidePanel  (aberto)          painel Execução aberto ou fechado (session.js)
//   aiShowCall (traceId)         mostrar uma chamada no painel IA (ex.: depois de um teste)
//   nativeEditAttempt ({path, key}) tentou editar uma aba do nativo (só leitura): natives.js pergunta "Tornar seu?"
//   nativeOwnRequest ()          "Tornar este projeto seu…" pedido num menu (natives.js)

export const state = {
  version: '',
  debug: false,
  settingsPath: '',
  settings: {
    completionEnabled: true,
    formatOnSave: false,
    theme: 'dark',
    fontSize: 14,
    recentProjects: [],
    controlAddress: '',
    autoConnect: true,
    reopenLastProject: true,
    activeProject: '',
    autoRunActiveProject: true,
    closeToTray: true,
    gameNotifications: true,
    startWithWindows: false,
    aiEnabled: true,
    motorLlmPath: '',
    startMotorWithStudio: false,
    autoOpenAiTool: '',
    aiDefaultModel: '',
  },
  runtime: null,
  ai: null,
  aiOnline: null, // modelos online (ai/online): o aceite como o motor guarda + provedores; null = não consultado
  games: [],
  legend: { tokenTypes: [], tokenModifiers: [] },
  project: null,
  bridge: { state: 'disconnected', address: null, error: null, sessions: [], selectedSession: null, autoRetry: false },
  session: null,
  run: { state: 'stopped', version: 0, sessionId: null, projectDirectory: null, startedAtMs: null, message: null },
  actions: { running: false, actions: [] },
  examplesAvailable: false,
};

const listeners = new Map();

export function on(event, handler) {
  let set = listeners.get(event);
  if (!set) {
    set = new Set();
    listeners.set(event, set);
  }

  set.add(handler);
  return () => set.delete(handler);
}

export function emit(event, data) {
  const set = listeners.get(event);
  if (!set) {
    return;
  }

  for (const handler of [...set]) {
    try {
      handler(data);
    } catch (error) {
      console.error(`evento ${event}`, error);
    }
  }
}

export function setState(key, value, event = key) {
  state[key] = value;
  emit(event, value);
}
