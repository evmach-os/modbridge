// Respostas simuladas do .NET para abrir as telas do Studio num navegador comum (screens.mjs). Os exemplos e os prontos são os
// do repositório; o resto é o bastante para cada tela mostrar os seus estados mais cheios.

import fs from 'node:fs';
import path from 'node:path';

const LANGUAGE = { lua: 'lua', typescript: 'typescript' };
const GROUPS = { geral: 'Geral', minecraft: 'Minecraft', skyrim: 'Skyrim', vrchat: 'VRChat', cyberpunk: 'Cyberpunk 2077', darksouls3: 'Dark Souls III', midia: 'Mídia', ia: 'IA local' };
const readManifest = (folder) => JSON.parse(fs.readFileSync(path.join(folder, 'modbridge.project.json'), 'utf8').replace(/^\uFEFF/, ''));

/** Um cartão por exemplo, com as linguagens juntas (a regra de verdade é a do ExampleCatalog.cs, que tem o teste dela). */
function examples(host) {
  const cards = new Map();
  const add = (group, folder, key) => {
    const manifest = readManifest(folder);
    const version = {
      id: `${group}/${path.basename(folder)}`, language: LANGUAGE[manifest.language] || 'csharp', label: manifest.requiresAi || group === 'ia' ? 'com IA' : 'sem IA',
      name: manifest.name, description: manifest.description, summary: manifest.description, fileCount: 3, requiresAi: !!manifest.requiresAi || group === 'ia', games: manifest.games || [],
    };
    const card = cards.get(key);
    if (card) card.versions.push(version);
    else cards.set(key, { ...version, group, groupName: GROUPS[group] || 'Geral', groupOrder: 0, level: 'simples', versions: [version], games: GROUPS[group] && !['geral', 'midia', 'ia'].includes(group) ? [group] : [] });
  };
  for (const group of [...Object.keys(GROUPS), 'linguagens']) {
    const root = path.join(host, 'examples', group);
    for (const name of fs.existsSync(root) ? fs.readdirSync(root).sort() : []) {
      const folder = path.join(root, name);
      if (!fs.existsSync(path.join(folder, 'modbridge.project.json'))) continue;
      add(group, folder, group === 'linguagens' ? name.replace(/^\d+-/, '').replace(/-(Lua|TypeScript)$/, '') : name.replace(/^\d+-/, ''));
    }
  }

  return [...cards.values()];
}

const DIR = 'C:\\Projetos\\MeusMods\\Parceiro';
const files = [['Principal', 'PartnerBrain.cs', 'main'], ['Cerebros', 'PartnerMind.cs', 'brains'], ['Compartilhado', 'PartnerAutonomy.cs', 'shared'], ['Compartilhado', 'PartnerSkills.cs', 'shared']]
  .map(([folder, name, group]) => ({ path: `${DIR}\\${folder}\\${name}`, relativePath: `${folder}/${name}`, name, group, eventType: null, eventFolder: null, native: false }));
const project = {
  directory: DIR, name: 'Meu parceiro', description: 'Um parceiro que conversa e ajuda.', sdkVersion: '0.1', tickMs: 50, session: '', manifestPath: `${DIR}\\modbridge.project.json`,
  folders: [['Principal', 'main'], ['Cerebros', 'brains'], ['Compartilhado', 'shared']].map(([name, kind]) => ({ relativePath: name, kind, displayName: name, description: '', exists: true })), files, eventFolders: [], native: null, nativeOrigin: { id: 'parceiro-ia', version: '0.2.0' }, optionCount: 18, isEmpty: false, newerOrigin: '0.4.0', stateDirectory: `${DIR}\\.state`, language: 'csharp',
};

export function studioData({ host, mode, theme }) {
  const natives = ['parceiro', 'parceiro-ia'].map((id) => {
    const folder = path.join(host, 'nativos', id);
    const manifest = readManifest(folder);
    return { ...manifest.native, directory: folder, fileCount: 40, optionCount: manifest.options.length, options: manifest.options };
  });
  const steam = 'D:\\SteamLibrary\\steamapps\\common\\';
  const live = (gameId, displayName, state) => ({ gameId, displayName, state, connected: false, summary: '', sides: [] });
  const games = [live('cyberpunk', 'Cyberpunk 2077', 'modInstalled'), live('minecraft', 'Minecraft', 'modInstalled'), live('skyrim', 'Skyrim', 'modNotInstalled')];
  const now = Date.now();
  return {
    'app/init': {
      mode, askMode: false, startPage: null, version: '0.8.0', debug: false, settingsPath: 'studio.json', legend: { tokenTypes: [], tokenModifiers: [] }, examplesAvailable: true,
      settings: { theme, textScale: 100, closeOnPlay: true, fontSize: 14, completionEnabled: true, formatOnSave: false, autoConnect: false, reopenLastProject: false, controlAddress: '', recentProjects: [DIR, 'C:\\Projetos\\MeusMods\\Lia'], autoRunActiveProject: true, closeToTray: true, gameNotifications: true, startWithWindows: false, modCreationEnabled: true, autoOpenAiTool: '' },
      bridge: { state: 'disconnected' }, session: null, run: { state: 'stopped' }, project: null, games,
      runtime: { bridgeState: 'running', activeProject: DIR, activeProjectName: 'Meu parceiro', agentState: 'waitingForGame', agentProject: DIR, agentProjectName: 'Meu parceiro', gameMods: { vrchat: '' }, autoRun: true, closeToTray: true, gameNotifications: true, startWithWindows: false, controlAddress: 'pipe://x' },
      ai: { enabled: true, available: true, canStartMotor: true, defaultModel: 'gemma-4-E4B-it', summary: 'IA pronta', models: [{ name: 'gemma-4-E4B-it', state: 'NaVram', bytesVram: 5.2e9, device: 'gpu:0', isDefault: true, image: true, tools: true }, { name: 'gemma-4-E2B-it', state: 'NoDisco' }], gpus: [{ index: 0, name: 'NVIDIA GeForce RTX 4080', vramTotal: 16e9, vramFree: 9e9 }], sessions: 1, queued: 0, motorVersion: '0.9', address: 'pipe://motor' },
    },
    'project/open': project,
    'fs/read': { text: '// O parceiro espera você antes de sair\npublic override async Task OnTick(Context ctx)\n{\n}\n' },
    'lang/types': { typeScript: '', lua: '' }, 'lang/diagnostics': [], 'lang/projectDiagnostics': [], 'lang/semanticTokens': { data: [] }, 'catalog/events': { events: [] }, 'catalog/templates': [],
    'project/ai': { model: '', source: 'none', option: null, choices: [] },
    'project/options': { source: 'native', nativeTitle: 'Parceiro com IA', running: false, values: {},
      options: natives[1].options.map((o) => (o.choices ? { ...o, choices: o.choices.map((c) => ({ value: c, label: c })) } : o)) },
    'runtime/log': [], 'examples/list': examples(host), 'natives/list': natives,
    'mods/list': [
      { directory: DIR, name: 'Meu parceiro', description: natives[1].description, games: ['minecraft', 'skyrim', 'cyberpunk'], ready: 'parceiro-ia', version: '0.4.0', requiresAi: true, optionCount: 18, character: true },
      { directory: 'C:\\Projetos\\MeusMods\\Lia', name: 'Parceiro de rua', description: 'Anda com você pela cidade.', games: ['cyberpunk'], ready: null, version: null, requiresAi: false, optionCount: 0 },
    ],
    'ai-tools/autoOpen': { project: null, global: '', effective: null, source: 'none' }, 'learning/now': null, 'ai/trace': [], 'run/brains': [], 'plans/list': [],
    'ai-tools/list': { tools: [{ id: 'claude', name: 'Claude Code', found: true }] },
    'memory/list': { projectDirectory: DIR, source: 'disk', storage: 'json', location: '.state/memoria', warning: null, memories: [
      { world: 'Meu Mundo', name: 'Parceiro', isGlobal: false, facts: 21, episodes: 48, relationships: 2, hasSummary: true, updatedAtMs: now },
      { world: '*', name: 'Parceiro', isGlobal: true, facts: 6, episodes: 0, relationships: 0, hasSummary: false, updatedAtMs: now }] },
    'memory/get': { world: 'Meu Mundo', name: 'Parceiro', isGlobal: false, summary: 'Construíram uma casa perto do rio.', source: 'disk', updatedAtMs: now,
      facts: [{ key: 'nome do jogador', value: 'Ana' }, { key: 'casa', value: { x: 120, y: 64, z: -40 } }],
      episodes: [{ id: 2, time: now, text: 'Achamos diamante na mina do norte, logo depois de quase cair na lava.', kind: 'acontecimento', about: ['Ana'], importance: 0.8 }, { id: 1, time: now - 9e7, text: 'Ana pediu para guardar o ferro no baú azul.', kind: 'conversa', about: ['Ana'], importance: 0.4 }],
      relationships: [{ who: 'Ana', affinity: 0.7, meetings: 12, notes: ['dividiu comida'] }] },
    'state/summary': { project: 'Meu parceiro', origin: 'Parceiro com IA', createdAtMs: now, memories: 69, conversations: 148, decisions: 340, options: 18, undoReason: 'Antes de importar', undoAtMs: now },
    'state/inspect': { project: 'Meu parceiro', origin: 'Parceiro com IA', createdAtMs: now, memories: 69, conversations: 148, decisions: 340, options: 0 },
    'dialog/pickFile': { path: 'C:\\x.modbridge-memoria' },
    'natives/updatePlan': { id: 'parceiro-ia', title: 'Parceiro com IA', fromVersion: '0.2.0', toVersion: '0.4.0', hasBase: true, files: [
      { path: 'Compartilhado/PartnerAutonomy.cs', change: 'original', inMine: true, inOriginal: true }, { path: 'Compartilhado/PartnerGame.cs', change: 'original', inMine: false, inOriginal: true },
      { path: 'Cerebros/PartnerMind.cs', change: 'both', inMine: true, inOriginal: true }, { path: 'Principal/PartnerBrain.cs', change: 'mine', inMine: true, inOriginal: true }] },
    'natives/compareFile': { mine: '// o seu\nint a = 1;\n', original: '// o original\nint a = 2;\n' },
    'learning/list': [{ name: 'combate', task: 'lutar ao lado do jogador', decisions: 340, enabled: true, running: false, training: false }],
    'cyberpunk/headset': { state: 'connected', name: 'Meta Quest 3' },
    'games/status': { bridgeState: 'running', games: [
      { gameId: 'cyberpunk', displayName: 'Cyberpunk 2077', status: games[0], install: { state: 'installed', installedVersion: '0.8.0', bundledVersion: '0.8.0', bundledModFile: 'x', targets: [{ id: 'g', displayName: 'Cyberpunk', modsDirectory: `${steam}Cyberpunk 2077\\bin\\x64`, installedModFile: 'x', installedModVersion: '0.8.0' }] },
        cyberpunk: { gameDirectory: `${steam}Cyberpunk 2077`, gameVersion: '2.51', gameSupported: true, files: 'complete', vrEnabled: true, openXr: 'Virtual Desktop', openXrExists: true, conflicts: [], foreign: [], running: false, people: ['iris', 'kael'], continueLast: true, menuOnMonitor: false, performance: false, walkByHand: false, lastStart: { atMs: now - 9e6, on: true, vrOn: true } } },
      { gameId: 'minecraft', displayName: 'Minecraft', status: games[1], install: { state: 'outdated', installedVersion: '0.7.0', bundledVersion: '0.8.0', bundledModFile: 'x', targets: [{ id: 'a', displayName: 'Fabric 26.4.1', modsDirectory: 'C:\\Users\\Jogador\\AppData\\Roaming\\.minecraft\\mods', gameVersion: '26.4.1', loaderVersion: '0.18', installedModFile: 'x', installedModVersion: '0.7.0' }] } },
      { gameId: 'skyrim', displayName: 'Skyrim Special Edition', status: games[2], install: { state: 'gameFound', bundledVersion: '0.8.0', bundledModFile: 'x', targets: [{ id: 's', displayName: 'Skyrim SE', modsDirectory: `${steam}Skyrim Special Edition\\Data`, gameVersion: '1.7.104' }] },
        skyrim: { gameDirectory: `${steam}Skyrim Special Edition`, skse: 'missing', gameVersion: '1.7.104', gameSupported: true, supportedGameVersion: '1.7.104', supportedSkseVersion: '2.3.0', canLaunch: false, alwaysActive: false, skseArchives: [], skseArchiveName: 'skse64.7z' } },
      { gameId: 'darksouls3', displayName: 'Dark Souls III', status: null, install: { state: 'gameFound', bundledVersion: '0.8.0', bundledModFile: 'x', targets: [{ id: 'game', displayName: 'Dark Souls III 1.15.2.0', modsDirectory: `${steam}DARK SOULS III\\Game` }] },
        darkSouls3: { gameDirectory: `${steam}DARK SOULS III`, chosen: false, gameVersion: '1.15.2.0', gameSupported: true, supportedGameVersion: '1.15.2', files: 'none', foreign: [], running: false, lastStart: null, missingNvidia: ['nvngx_dlssg.dll'], conflicts: [], offlineNotice: 'Com o mod instalado, o Dark Souls III joga só offline.', monitor: { frames: 'game', dlss: 'game', ownDlss: false, latency: 'game', fill: false }, savesDirectory: 'C:\\Users\\Ana\\AppData\\Local\\ModBridge\\saves\\darksouls3' } },
      { gameId: 'vrchat', displayName: 'VRChat', status: null, install: { state: 'notRequired', message: 'Ative o OSC no Menu de Ação, Opções, OSC.', targets: [] } },
      { gameId: 'bg3', displayName: "Baldur's Gate 3", status: null, install: { state: 'notSupportedYet', targets: [] } }] },
    'gamepad/status': { bridgeReachable: true, gamepad: false, keyboard: true, mouse: true, reason: 'O driver ViGEmBus não está instalado.', cliAvailable: true },
    'audio/state': {"models":[{"name":"whisper-small","recommended":true,"bytes":500000000,"downloaded":false,"description":""}],"modelProblem":"","microphone":{"state":"off"},"game":{"state":"off"},"voice":{"state":"off","model":"kokoro","voice":"Dora"},"settings":{"model":"","language":"pt","vocabulary":"","microphone":{"enabled":false,"muted":false,"deviceId":"","gainDb":0,"triggerDb":-45,"endSilenceMs":700,"sensitivity":"medium","cancelEcho":true,"pushToTalk":false,"talkKey":86},"game":{"enabled":false,"gainDb":0,"triggerDb":-45,"endSilenceMs":700,"sensitivity":"medium"},"companion":{"enabled":true,"muted":false,"deviceId":"","volume":80,"minimumVolume":30,"directional":true,"othersHear":false,"stopWhenISpeak":true,"softInterrupt":true}}},
    'audio/voiceRefresh': null, 'audio/devices': [{ id: 'a', name: 'Headset (Quest 3)' }], 'audio/outputs': [], 'audio/history': [], 'audio/voices': [],
    'ai/online': { supported: true, accepted: false, providers: [{ id: 'anthropic', name: 'Anthropic', hasKey: true }, { id: 'openai', name: 'OpenAI' }] },
    'diagnostics/run': { files: [{ name: 'studio.json', text: '{}' }], items: [{ group: 'Jogos', level: 'ok', title: 'Cyberpunk 2077', text: 'O mod está no jogo.' }, { group: 'IA', level: 'warning', title: 'Motor fechado', text: 'A IA está ligada, mas o motor-llm está fechado.', fix: 'open:ai', fixLabel: 'Abrir a tela IA' }] },
    'coop/addresses': { addresses: ['Rede local: 192.168.0.10'] },
    'coop/saveCopies': { copies: [{ game: 'jogo', gameName: 'Jogo simulado', id: 'a', atMs: 1735000000000, folder: 'C:\\Users\\Ana\\.modbridge\\coop\\copias\\jogo\\a' }] },
    'coop/state': { room: null, busy: null, unavailable: null, ended: null, support: { bodies: true, combat: true, progress: true }, settings: { name: 'Ana', avatar: '', maxPlayers: 4, address: '', copySaves: true, takeAll: false, shareWorld: true, shareMilestones: false, options: {} } },
    'coop/state (sala)': { busy: null, unavailable: null, ended: null, support: { bodies: false, combat: false, progress: true },
      settings: { name: 'Ana', avatar: '', maxPlayers: 4, address: '', copySaves: true, takeAll: false, shareWorld: true, shareMilestones: true, options: {} },
      room: { isHost: true, invite: 'MB1-convite', port: 47810, maxPlayers: 4, options: {}, joinAsks: [], visitAsks: [], offers: [], lines: [], inRegion: true, visitRefused: 'Você é o host.', problem: null,
        players: [{ id: 1, name: 'Ana', self: true, host: true, connected: true, rttMs: 0, loss: 0, health: 1, downed: false, near: true, place: '', companion: '', hands: false },
          { id: 2, name: 'Bia', self: false, host: false, connected: true, rttMs: 20, loss: 0, health: 1, downed: false, near: true, place: '', companion: '', hands: false }],
        progress: { world: true, milestones: true, ready: true, copy: 'C:\\Users\\Ana\\.modbridge\\coop\\copias\\jogo\\2026-12-28 10-00-00', problem: null, items: [
          { key: 'a', name: 'Gigante da ponte', kind: 'milestone', by: 'Bia', mine: false, state: 1, max: 1, result: 'Applied' },
          { key: 'b', name: 'Alavanca da ponte', kind: 'world', by: 'Ana', mine: true, state: 1, max: 2, result: 'Sent' },
          { key: 'c', name: 'Uma porta com um nome bem comprido, para ver se a linha quebra', kind: 'world', by: 'Bia', mine: false, state: 1, max: 1, result: 'Waiting' }] } } },
  };
}
