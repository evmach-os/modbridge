// Tela Jogar: escolher o jogo, conferir o que falta e abrir com um botão só (instala ou atualiza o mod antes, se precisar).
// Também o consentimento do SKSE64 (Skyrim) e do ViGEmBus (controle virtual), pedidos antes de instalar.

import * as rpc from './rpc.js';
import { state, on, emit } from './state.js';
import { h, clear, errorMessage, formatTime, basename, samePath, storageGet, storageSet } from './util.js';
import * as dialogs from './dialogs.js';
import { setRow, toggleRow, select, tabs, checkLine, section, keyName, keyPicker } from './ui.js';
import { gameArt } from './game-art.js';
import { go } from './pages.js';

const LINK_ORDER = { scriptsRunning: 3, connected: 2, modInstalled: 1, modNotInstalled: 0 };

const BRIDGE_LABEL = {
  stopped: 'parado',
  starting: 'iniciando…',
  running: 'rodando (iniciado pelo ModBridge)',
  attached: 'usando um bridge que já estava aberto',
  crashed: 'caiu — reiniciando',
  failed: 'falhou',
};

export function bridgeLabel(name) {
  return BRIDGE_LABEL[name] || name || '';
}

/** Jogo com o melhor estado (scripts rodando > conectado > mod instalado > nada). */
export function bestGame(games) {
  return [...(games || [])].sort((a, b) => (LINK_ORDER[b.state] || 0) - (LINK_ORDER[a.state] || 0))[0] || null;
}

/** Compara versões "1.2.10" x "1.2.9" (partes numéricas; texto vira 0). */
function compareVersions(a, b) {
  const pa = String(a || '').split(/[^0-9]+/).filter(Boolean).map(Number);
  const pb = String(b || '').split(/[^0-9]+/).filter(Boolean).map(Number);
  for (let i = 0; i < Math.max(pa.length, pb.length); i++) {
    const x = pa[i] || 0;
    const y = pb[i] || 0;
    if (x !== y) return x < y ? -1 : 1;
  }

  return 0;
}

const SELECTED_KEY = 'mb.playGame';
let playPage = null;

/** Tela Jogar: os jogos à esquerda; à direita, o que falta e um botão só, que resolve o que faltar e abre o jogo. */
export async function openPlayPage(page) {
  const list = h('div', { class: 'play-list', attrs: { role: 'group', 'aria-label': 'Jogos' } });
  const detail = h('div', { class: 'play-detail' });
  const root = h('div', { class: 'play' }, list, detail);
  const busy = new Set();
  let data = null;
  let mods = [];
  let loadError = '';
  let gamepad = null;
  let gamepadBusy = false;
  /** O headset do jogo em VR: connected | missing | unknown. */
  let headset = { state: 'unknown' };
  let headsetAsked = 0;
  let selected = storageGet(SELECTED_KEY, '');
  /** Partes recolhidas que a pessoa abriu: a tela se refaz quando o status muda. */
  const opened = new Set();
  const more = (key, title, children, open = false) => h('details', {
    class: 'more', open: open || opened.has(key), ontoggle: (event) => (event.target.open ? opened.add(key) : opened.delete(key)),
  }, h('summary', { text: title }), children);
  const button = (text, onClick, options = {}) => h('button', {
    type: 'button', class: `btn${options.primary ? ' primary' : ''}${options.danger ? ' danger' : ''}`, text, disabled: !!options.disabled, title: options.title || '', onclick: onClick,
  });
  const working = () => busy.size > 0;

  // ---------------------------------------------------------------- lista

  const cards = () => {
    const all = data ? [...data.games] : [];
    // Jogos que conectaram depois da última leitura (ex.: o jogo simulado dos testes) também aparecem.
    for (const live of state.games || []) {
      const card = all.find((c) => c.gameId === live.gameId);
      if (card) card.status = live;
      else all.push({ gameId: live.gameId, displayName: live.displayName, status: live, install: null });
    }

    const order = ['cyberpunk', 'darksouls3', 're4', 're4-2005', 'minecraft', 'skyrim', 'vrchat'];
    const rank = (c) => (order.includes(c.gameId) ? order.indexOf(c.gameId) : 9);
    return all.filter((c) => !(c.install && c.install.state === 'notSupportedYet')).sort((a, b) => rank(a) - rank(b));
  };

  /** O estado do jogo em poucas palavras (lista). */
  const shortState = (card) => {
    const s = card.status;
    const inst = card.install;
    if (s && s.state === 'scriptsRunning') return ['mod ligado', 'ok'];
    if (s && s.connected) return ['conectado', 'ok'];
    if (!inst) return ['', ''];
    if (inst.state === 'notRequired') return ['sem instalação', ''];
    if (inst.state === 'notDetected') return ['não encontrado', ''];
    if (card.skyrim && card.skyrim.gameDirectory && card.skyrim.skse !== 'installed') return ['falta o SKSE', 'warn'];
    if ([card.cyberpunk, card.dllGame].some((c) => c && c.files === 'incomplete')) return ['mod incompleto', 'warn'];
    if (inst.state === 'installed') return ['pronto', 'ok'];
    if (inst.state === 'outdated') return ['atualizar o mod', 'warn'];
    if (inst.state === 'unsupportedVersion') return ['versão não suportada', 'warn'];
    return ['instalar o mod', ''];
  };

  const render = () => {
    const all = cards();
    if (!all.some((c) => c.gameId === selected)) {
      const best = all.find((c) => c.status && c.status.connected) || all.find((c) => c.install && ['installed', 'outdated'].includes(c.install.state)) || all[0];
      if (best) selected = best.gameId;
    }

    const focused = document.activeElement && root.contains(document.activeElement) ? document.activeElement.dataset.focus : null;
    clear(list);
    for (const card of all) {
      const [text, kind] = shortState(card);
      list.appendChild(h('button', {
        type: 'button', dataset: { focus: `game-${card.gameId}` }, attrs: { 'aria-current': card.gameId === selected ? 'true' : null },
        onclick: () => {
          selected = card.gameId;
          storageSet(SELECTED_KEY, selected);
          render();
          void loadHeadset();
        },
      }, h('span', { text: card.displayName }), text ? h('span', { class: `tag ${kind}`, text }) : null));
    }

    clear(detail);
    const card = all.find((c) => c.gameId === selected);
    if (loadError) detail.appendChild(h('p', { class: 'error-text play-body', text: loadError }));
    if (!card) {
      if (!loadError) detail.appendChild(h('p', { class: 'muted play-body', text: 'Procurando os jogos…' }));
      return;
    }

    detail.append(
      h('div', { class: 'play-art' }, h('div', { html: gameArt(card.gameId) }), h('div', { class: 'play-name' }, h('h1', { text: card.displayName }), h('span', { text: subtitle(card) }))),
      h('div', { class: 'play-body' }, gameBody(card)));
    if (focused) root.querySelector(`[data-focus="${focused}"]`)?.focus();
  };

  const subtitle = (card) => {
    const version = card.cyberpunk ? card.cyberpunk.gameVersion : card.dllGame ? card.dllGame.gameVersion : card.skyrim ? card.skyrim.gameVersion : ((card.install && card.install.targets) || []).length === 1 ? card.install.targets[0].displayName : '';
    if (card.gameId === 'vrchat') return 'Conversa pelo OSC';
    return version ? (/^\d/.test(version) ? `Versão ${version}` : version) : '';
  };

  // ---------------------------------------------------------------- leitura

  const load = async (refresh) => {
    try {
      const [games, known] = await Promise.all([rpc.request(refresh ? 'games/refresh' : 'games/status'), rpc.request('mods/list')]);
      data = games;
      mods = known;
      loadError = '';
    } catch (error) {
      loadError = errorMessage(error);
    }

    if (page.active) render();
    void loadHeadset();
  };

  // O jogo abre e fecha com a tela aberta: relê e só redesenha se algo mudou.
  const poll = async () => {
    if (!data || working() || document.hidden) return;
    void loadHeadset();
    try {
      const fresh = await rpc.request('games/status');
      if (working() || JSON.stringify(fresh) === JSON.stringify(data)) return;
      data = fresh;
      render();
    } catch {
      // a próxima volta tenta de novo
    }
  };

  /** Pergunta ao programa de VR, no máximo a cada 10 s, e só com um jogo em VR na tela e ele fechado. */
  const loadHeadset = async () => {
    const card = data ? data.games.find((c) => c.gameId === selected) : null;
    const vr = card && vrOf(card);
    if (!vr || !vr.enabled || !vr.openXrExists || vr.running || document.hidden || Date.now() - headsetAsked < 10000) return;
    headsetAsked = Date.now();
    let fresh = { state: 'unknown' };
    try {
      fresh = await rpc.request('cyberpunk/headset');
    } catch {
      // sem resposta, a tela não diz nada sobre o headset
    }

    if (fresh.state === headset.state && fresh.name === headset.name) return;
    headset = fresh;
    if (page.active) render();
  };

  const loadGamepad = async () => {
    try {
      gamepad = await rpc.request('gamepad/status');
    } catch (error) {
      gamepad = { bridgeReachable: false, error: errorMessage(error), cliAvailable: true };
    }

    if (page.active) render();
  };

  /** Pedido a um jogo, com a tela ocupada enquanto roda e o aviso no fim. Devolve se deu certo. */
  const act = async (label, method, params, quiet = false) => {
    busy.add(label);
    render();
    let ok = false;
    try {
      const result = await rpc.request(method, params);
      ok = result.success !== false;
      if (!ok || !quiet) dialogs.toast(result.message || (ok ? 'Pronto.' : 'Não deu certo.'), ok ? 'success' : 'error', 6000);
    } catch (error) {
      dialogs.toast(errorMessage(error), 'error', 8000);
    } finally {
      busy.delete(label);
      await load(false);
    }

    return ok;
  };

  // ---------------------------------------------------------------- o jogo escolhido

  const gameBody = (card) => {
    const inst = card.install;
    if (!inst) return h('p', { class: 'muted', text: 'Este jogo conectou direto: não há nada para instalar aqui.' });
    if (inst.state === 'notDetected' && !(card.cyberpunk || card.dllGame || (card.status && card.status.connected))) {
      return [
        h('p', { text: inst.message || 'O jogo não foi encontrado neste computador.' }),
        h('div', { class: 'acts' }, button('Procurar de novo', () => load(true), { primary: true }),
          inst.helpUrl ? button('Como instalar', () => openLink(inst.helpUrl)) : null),
      ];
    }

    if (card.cyberpunk) return cyberpunkBody(card, card.cyberpunk, inst);
    if (card.dllGame) return dllGameBody(card, card.dllGame, inst);
    if (card.skyrim) return skyrimBody(card, card.skyrim, inst);
    if (inst.state === 'notRequired') return noModBody(card, inst);
    return modBody(card, inst);
  };

  const connection = (card) => {
    const s = card.status;
    return s && s.connected ? checkLine(true, 'Jogo', `aberto e conectado${s.connectedSinceMs ? ` desde ${formatTime(s.connectedSinceMs).slice(0, 5)}` : ''}`) : null;
  };

  /** Qual mod liga neste jogo. "" = nenhum; a escolha vale só para ele. */
  const modRow = (card) => {
    // Um pronto diz em que jogos serve; nos da pessoa o jogo é um palpite pelo código, então ficam na lista, por último.
    const serves = (m) => !m.games.length || m.games.includes(card.gameId);
    const fit = [...mods.filter(serves), ...mods.filter((m) => !serves(m) && !m.ready)];
    const rt = state.runtime || {};
    const chosen = (rt.gameMods || {})[card.gameId];
    const value = chosen === undefined ? (rt.activeProject || '') : chosen;
    const options = [['', 'Nenhum'], ...fit.map((m) => [m.directory, m.name])];
    if (value && !options.some(([id]) => samePath(id, value))) options.push([value, (mods.find((m) => samePath(m.directory, value)) || { name: basename(value) }).name]);
    const current = (options.find(([id]) => samePath(id, value)) || options[0])[0];
    const picker = select({
      options, value: current, label: 'Mod ao jogar',
      onChange: async (directory) => {
        try {
          state.runtime = await rpc.request('games/setMod', { gameId: card.gameId, directory });
          emit('runtime', state.runtime);
        } catch (error) {
          dialogs.toast(errorMessage(error), 'error');
          render();
        }
      },
    });
    picker.dataset.focus = 'mod';
    return setRow('Mod ao jogar', fit.length ? 'Liga sozinho quando o jogo abre'
      : h('span', null, 'Nenhum mod para este jogo ainda. ', h('button', { type: 'button', class: 'link-btn inline', text: 'Ver os prontos', onclick: () => go('prontos') })), picker);
  };

  const launchBar = (card, ...buttons) => h('div', { class: 'play-launch' }, buttons, h('button', {
    type: 'button', class: 'btn', text: 'Criar atalho', disabled: working(), title: 'Põe na área de trabalho um atalho que abre o jogo com estas escolhas',
    onclick: () => act('shortcut', 'games/shortcut', { gameId: card.gameId }),
  }));

  const openLink = (url) => rpc.request('app/openExternal', { url }).catch(() => {});

  const removeMod = async (card, target) => {
    const note = card.gameId === 'skyrim'
      ? ' O SKSE que o ModBridge instalou também sai, a não ser que outros mods o usem. Antes, no jogo, use o poder "ModBridge", Desligar, e salve.'
      : card.gameId === 'cyberpunk' ? ' O jogo, os saves, os outros mods e a sua escolha entre VR e monitor ficam.'
        : card.gameId === 'darksouls3' ? ' O jogo volta a acessar a internet. Os saves e as suas escolhas ficam.' : '';
    const ok = await dialogs.confirmDialog({
      title: 'Remover o mod', message: `Remover o mod do ModBridge de "${target.displayName}"? Sai só o que o ModBridge instalou.${note}`, okLabel: 'Remover', danger: true,
    });
    if (ok) await act('install', 'games/uninstall', { gameId: card.gameId, targetId: target.id });
  };

  const install = (card, target, quiet) => act('install', 'games/install', { gameId: card.gameId, targetId: target.id }, quiet);
  const folder = (path) => h('p', { class: 'muted small mono play-path', text: path });
  const missingPackage = (inst) => (inst.bundledModFile ? null : h('p', { class: 'muted small', text: 'O mod deste jogo não veio nesta cópia do ModBridge.' }));

  // ---------------------------------------------------------------- jogos com mod comum (Minecraft)

  const isOutdated = (inst, target) => !!(target.installedModFile && inst.bundledVersion && target.installedModVersion && compareVersions(target.installedModVersion, inst.bundledVersion) < 0);

  const modBody = (card, inst) => {
    const targets = inst.targets || [];
    const outdated = targets.filter((t) => isOutdated(inst, t));
    const without = targets.filter((t) => !t.installedModFile);
    const installedSome = targets.some((t) => t.installedModFile);
    const loaderMissing = inst.state === 'loaderMissing';
    const lines = [connection(card)];
    if (loaderMissing) lines.push(checkLine(false, 'Carregador de mods', 'falta instalar'));
    else if (targets.length) lines.push(checkLine(true, card.gameId === 'minecraft' ? 'Fabric' : 'Carregador de mods', targets.length === 1 && targets[0].loaderVersion ? targets[0].loaderVersion : 'instalado'));
    lines.push(checkLine(installedSome && !outdated.length, 'Mod do jogo', outdated.length ? 'há uma versão nova' : installedSome ? 'atualizado' : 'não instalado'));

    let main;
    if (loaderMissing) main = button('Baixar o carregador de mods', () => openLink(inst.helpUrl), { primary: true, disabled: !inst.helpUrl });
    else if (outdated.length) {
      main = button(busy.has('install') ? 'Atualizando…' : 'Atualizar e jogar', async () => {
        for (const t of outdated) if (!(await install(card, t, true))) return;
        await launch(card);
      }, { primary: true, disabled: working() || !inst.bundledModFile });
    } else if (!installedSome && without.length === 1) {
      main = button(busy.has('install') ? 'Instalando…' : 'Instalar e jogar', async () => {
        if (await install(card, without[0], true)) await launch(card);
      }, { primary: true, disabled: working() || !inst.bundledModFile });
    } else if (!installedSome && without.length) main = null;
    else main = button(busy.has('launch') ? 'Abrindo…' : `Abrir o ${card.displayName}`, () => launch(card), { primary: true, disabled: working() || !!(card.status && card.status.connected) });

    const rows = targets.map((t) => setRow(t.displayName, [t.modsDirectory, t.installedModVersion ? `mod ${t.installedModVersion}` : 'sem o mod'].join(', '), [
      !t.installedModFile || isOutdated(inst, t) ? button(t.installedModFile ? 'Atualizar' : 'Instalar', () => install(card, t), { disabled: working() || !inst.bundledModFile }) : button('Reparar', () => install(card, t), { disabled: working() || !inst.bundledModFile }),
      t.installedModFile ? button('Remover', () => removeMod(card, t), { danger: true, disabled: working() }) : null,
    ]));
    return [
      lines, inst.message && !installedSome ? h('p', { class: 'muted', text: inst.message }) : null, modRow(card), missingPackage(inst),
      !installedSome && without.length > 1 ? section('Onde instalar', ...rows) : null,
      launchBar(card, main),
      more('targets', 'Detalhes e manutenção', [installedSome || without.length <= 1 ? rows : null, h('div', { class: 'acts' }, button('Procurar de novo', () => load(true), { disabled: working() }))]),
    ];
  };

  const launch = (card) => act('launch', 'games/launch', { gameId: card.gameId }, true);

  const noModBody = (card, inst) => [
    connection(card), checkLine(true, 'Mod do jogo', 'não precisa'), inst.message ? h('p', { text: inst.message }) : null, modRow(card),
    launchBar(card, button(busy.has('launch') ? 'Abrindo…' : `Abrir o ${card.displayName}`, () => launch(card), { primary: true, disabled: working() })),
  ];

  // ---------------------------------------------------------------- Skyrim

  const skyrimBody = (card, sk, inst) => {
    const target = (inst.targets || [])[0];
    const skse = sk.skse === 'installed';
    const installed = !!(target && target.installedModFile);
    const outdated = !!(target && isOutdated(inst, target));
    const running = !!(card.status && card.status.connected);
    const text = !skse ? 'Instalar tudo e jogar' : !installed ? 'Instalar e jogar' : outdated ? 'Atualizar e jogar' : 'Jogar';
    const play = async () => {
      if (!skse) {
        const choice = await confirmSkseInstall(sk);
        if (!choice || !(await act('install', 'skyrim/installSkse', choice, true))) return;
      }

      if (!installed || outdated) {
        const fresh = (data.games.find((g) => g.gameId === 'skyrim') || card).install.targets[0] || target;
        if (!fresh || !(await install(card, fresh, true))) return;
      }

      await act('launch', 'skyrim/launch', {}, true);
    };
    return [
      connection(card),
      sk.gameSupported ? null : checkLine(false, 'Versão do jogo', `${sk.gameVersion || 'desconhecida'}; o mod precisa da ${sk.supportedGameVersion}`),
      checkLine(skse, 'SKSE', skse ? sk.skseVersion || 'instalado' : sk.skse === 'otherRuntime' ? 'é de outra versão do jogo' : 'não instalado'),
      checkLine(installed && !outdated, 'Mod do jogo', outdated ? 'há uma versão nova' : installed ? 'atualizado' : 'não instalado'),
      sk.remoteSession && !sk.allowRemoteDesktop ? checkLine(false, 'Área de Trabalho Remota', 'o Skyrim recusa abrir assim; libere em Detalhes e manutenção') : null,
      modRow(card),
      sk.gameSupported ? toggleRow('Não pausar ao trocar de janela', 'Recomendado para usar com o ModBridge', !!sk.alwaysActive, (enabled) => act('ini', 'skyrim/setAlwaysActive', { enabled }), { disabled: working() }) : null,
      missingPackage(inst),
      launchBar(card, button(working() ? 'Aguarde…' : running ? 'Jogo aberto' : text, play, { primary: true, disabled: working() || running || !sk.gameSupported || !target || (!installed && !inst.bundledModFile) })),
      more('skyrim', 'Detalhes e manutenção', [
        folder(sk.gameDirectory || ''),
        toggleRow('Permitir pela Área de Trabalho Remota', 'Para jogar de outro computador ou celular', !!sk.allowRemoteDesktop, (enabled) => act('rdp', 'skyrim/setAllowRemoteDesktop', { enabled }), { disabled: working() }),
        h('p', { class: 'muted small', text: 'Abra sempre por aqui: pelo botão da Steam, o ModBridge não carrega.' }),
        h('div', { class: 'acts' },
          target ? button('Reparar o mod', () => install(card, target), { disabled: working() || running || !inst.bundledModFile }) : null,
          button('Página do SKSE', () => openLink(inst.helpUrl || sk.skseNexusUrl)),
          installed ? button('Remover o mod', () => removeMod(card, target), { danger: true, disabled: working() || running }) : null),
      ]),
    ];
  };

  const DLSS_MODES = [['dlaa', 'DLAA, o mais nítido'], ['quality', 'Qualidade'], ['balanced', 'Equilibrado'], ['performance', 'Desempenho'], ['ultra', 'Ultradesempenho']];
  const SHARPNESS = [0, 15, 30, 45, 60, 80, 100];
  const nearest = (all, value) => all.reduce((best, v) => (Math.abs(v - value) < Math.abs(best - value) ? v : best));
  const sharpnessRow = (now, none, hint, change) => setRow('Nitidez', hint, select({
    options: SHARPNESS.map((v) => [String(v), v ? `${v}%` : none]), value: String(nearest(SHARPNESS, Math.round(now * 100))), label: 'Nitidez',
    onChange: (value) => change(Number(value) / 100),
  }));
  // O jogo tem a dele, que soma com a nossa. Com o DLSS do jogo, só a dele vale.
  const cyberpunkSharpness = (own, now, change) => (own
    ? sharpnessRow(now, 'Só a do menu do jogo', 'Realça os detalhes depois do DLSS do ModBridge. O jogo tem a dele no menu de vídeo; use uma das duas', change)
    : setRow('Nitidez', 'Com o DLSS do jogo, ela fica no menu de vídeo dele', h('span', { class: 'muted small', text: 'No menu do jogo' })));

  // ---------------------------------------------------------------- VR, igual em todos os jogos que têm

  /** O VR do cartão, ou nulo se o jogo não tem. */
  const vrOf = (card) => (card.cyberpunk ? { enabled: !!card.cyberpunk.vrEnabled, openXr: card.cyberpunk.openXr, openXrExists: card.cyberpunk.openXrExists, running: card.cyberpunk.running }
    : card.dllGame && card.dllGame.vr ? { ...card.dllGame.vr, running: card.dllGame.running } : null);

  const vrProgramReady = (vr) => !!(vr.openXr && vr.openXrExists);
  const waitsHeadset = (vr) => vr.enabled && vrProgramReady(vr) && !vr.running && headset.state === 'missing';

  const playModeRow = (vr, set) => h('div', { class: 'page-head play-mode' }, h('h2', { text: 'Jogar em' }),
    tabs({ options: [['monitor', 'Monitor'], ['vr', 'VR']], value: vr.enabled ? 'vr' : 'monitor', label: 'Jogar em', onChange: (id) => set(id === 'vr') }));

  const vrLines = (vr) => (!vr.enabled ? [] : [
    checkLine(vrProgramReady(vr), 'Programa de VR', vrProgramReady(vr) ? vr.openXr : vr.openXr ? `${vr.openXr} não está mais no computador` : 'nenhum ligado; abra o do seu headset'),
    vrProgramReady(vr) && headset.state !== 'unknown' ? checkLine(headset.state === 'connected', 'Headset', headset.state === 'connected' ? headset.name || 'conectado' : `não conectado; entre no ${vr.openXr} por ele`) : null,
  ]);

  const vrHelp = () => h('p', { class: 'muted small', text: 'No headset: segure Menu e aperte o analógico esquerdo para abrir o painel; segure os dois por 2 segundos para sair do VR.' });

  /** Como se joga em VR. `gameDlss`: o jogo traz DLSS e Reflex próprios, que continuam como opção. `oneEye`: aceita desenhar um olho e refazer o outro. */
  const vrRows = (v, setPlay, { gameDlss, oneEye }) => [
    !oneEye ? null : setRow('Imagem', 'Qualidade: o jogo desenha os dois olhos. Desempenho: desenha um e o outro é refeito, com mais quadros por segundo', select({
      options: [['quality', 'Qualidade'], ['performance', 'Desempenho']], value: v.performance ? 'performance' : 'quality', label: 'Imagem',
      onChange: (value) => setPlay({ performance: value === 'performance' }),
    })),
    setRow('Quadros gerados', 'Imagens a mais entre as do jogo. A Reprojeção é nossa, serve a qualquer placa e responde mais rápido. A da NVIDIA deixa menos rastro no que se mexe, atrasa um pouco mais e pede uma RTX 40 ou mais nova', select({
      options: [['off', 'Desligados'], ['nvidia', 'NVIDIA, 1 para cada 1 do jogo'], ['1:1', 'Reprojeção, 1 para cada 1'], ['2:3', 'Reprojeção, 2 para cada 3'], ['1:2', 'Reprojeção, 1 para cada 2'], ['1:3', 'Reprojeção, 1 para cada 3'], ['auto', 'Reprojeção automática']],
      value: v.frames || 'off', label: 'Quadros gerados', onChange: (value) => setPlay({ frames: value }),
    })),
    gameDlss ? [
      setRow('DLSS', 'Quem amplia a imagem. O do ModBridge cuida de cada olho separado', select({
        options: [['mod', 'Do ModBridge'], ['game', 'Do jogo']], value: v.ownDlss === false ? 'game' : 'mod', label: 'DLSS',
        onChange: (value) => setPlay({ ownDlss: value === 'mod' }),
      })),
      setRow('Modo do DLSS', 'Vale só em VR; ao sair, volta o do menu do jogo', select({
        options: [['game', 'O do menu do jogo'], ...DLSS_MODES], value: v.dlss || 'game', label: 'Modo do DLSS', onChange: (value) => setPlay({ dlss: value }),
      })),
      cyberpunkSharpness(v.ownDlss !== false, v.sharpness ?? 0, (sharpness) => setPlay({ sharpness })),
    ] : [
      setRow('DLSS', 'Cuida de cada olho separado. O jogo não tem DLSS: desligado, vale o FSR do menu dele. Pede uma placa RTX', select({
        options: [['off', 'Desligado'], ...DLSS_MODES], value: v.ownDlss !== false && v.dlss !== 'game' ? v.dlss : 'off', label: 'DLSS',
        onChange: (value) => setPlay(value === 'off' ? { dlss: 'game', ownDlss: false } : { dlss: value, ownDlss: true }),
      })),
      v.ownDlss !== false && v.dlss !== 'game' ? sharpnessRow(v.sharpness ?? 0, 'Desligada', 'Realça os detalhes depois do DLSS', (sharpness) => setPlay({ sharpness })) : null,
    ],
    setRow('Baixa latência', 'O jogo lê os comandos mais tarde, e eles aparecem mais cedo', select({
      options: [['on', 'Do ModBridge'], ['boost', 'Do ModBridge, com Boost'], ['off', 'Desligada'], gameDlss ? ['game', 'Do jogo (Reflex)'] : null].filter(Boolean), value: v.latency || 'on', label: 'Baixa latência',
      onChange: (value) => setPlay({ latency: value }),
    })),
    setRow('Andar para onde', 'O que vale como "em frente" no analógico', select({
      options: [['head', 'Você olha'], ['hand', 'A mão aponta']], value: v.walkByHand ? 'hand' : 'head', label: 'Andar para onde',
      onChange: (value) => setPlay({ walkByHand: value === 'hand' }),
    })),
    setRow('Recarga das armas', 'Manual: cada arma pelos passos dela, como tirar o carregador, encaixar outro e puxar o ferrolho. Gesto simples: pegue a munição no corpo e leve à arma', select({
      options: [['manual', 'Manual'], ['simple', 'Gesto simples']], value: v.manualReload === false ? 'simple' : 'manual', label: 'Recarga das armas',
      onChange: (value) => setPlay({ manualReload: value === 'manual' }),
    })),
    setRow('Segurar a arma', 'Enquanto aperto: ao soltar o botão lateral, a arma volta para o lugar dela no corpo. Até eu guardar: um aperto pega, e ela fica na mão até você levar ao lugar dela. Nos dois, a arma nunca cai, e a mão de apoio solta à vontade', select({
      options: [['grip', 'Enquanto aperto'], ['keep', 'Até eu guardar']], value: v.keepWeapon ? 'keep' : 'grip', label: 'Segurar a arma',
      onChange: (value) => setPlay({ keepWeapon: value === 'keep' }),
    })),
    toggleRow('Mostrar equipamentos no corpo', 'Armas, faca, granadas e munição à vista. Desligado, nada aparece, e a mão pega tudo nos mesmos lugares, guiada pela vibração', v.bodyItems === true, (value) => setPlay({ bodyItems: value }), { disabled: working() }),
    toggleRow('Acompanhar o meu corpo', 'Usa o tronco, os cotovelos e as pernas vistos pelo headset ou por rastreadores. O que faltar, o ModBridge calcula', v.followBody !== false, (value) => setPlay({ followBody: value }), { disabled: working() }),
    setRow('Vida, munição e mapa', 'Na mão sem arma, os itens aceitam o toque do dedo. Holograma: vire a palma para você. Relógio: vire as costas da mão', select({
      options: [['hologram', 'Na mão, em holograma'], ['watch', 'Na mão, como relógio'], ['screen', 'Sempre à vista']], value: !v.hud || v.hud === 'wrist' ? 'hologram' : v.hud, label: 'Vida, munição e mapa',
      onChange: (value) => setPlay({ hud: value }),
    })),
    v.hud === 'watch' || v.hud === 'screen' ? null : setRow('Abrir o painel da palma', 'Com o botão: vire a palma, olhe para ela e segure o botão de cima da mesma mão (Y na esquerda, B na direita); ao soltar, fecha. Só olhar: a mão fica parada perto do rosto por um instante', select({
      options: [['button', 'Segurando o botão'], ['look', 'Só olhar']], value: v.palmByLook ? 'look' : 'button', label: 'Abrir o painel da palma',
      onChange: (value) => setPlay({ palmByLook: value === 'look' }),
    })),
  ];

  // ---------------------------------------------------------------- jogos que entram por DLL

  /** O que muda de um jogo para outro. `window`: a janela sem bordas é uma escolha. `mods`: aceita os mods do ModBridge. */
  const DLL_GAMES = {
    darksouls3: {
      play: 'Jogar offline', okInstall: 'Instalar e jogar offline', window: true, latency: true, mods: true,
      note: 'Só offline: o ModBridge fecha a internet para o jogo. Se ele mostrar o acordo do serviço online, recuse. Para voltar ao online, remova o mod. O save daqui é separado do seu save normal.',
      dlss: (image) => (image.fill ? 'O jogo desenha menor e a NVIDIA amplia até a resolução do monitor; em DLAA, ele já desenha nela. Vale por completo ao abrir o jogo de novo. Pede uma placa RTX' : 'O jogo desenha na resolução do menu dele e a NVIDIA amplia: 1,5 vez em Qualidade, 2 vezes em Desempenho. Escolha no jogo uma resolução menor que a do monitor. Pede uma placa RTX'),
      frames: 'O jogo para em 60 por segundo; com um a mais para cada um, chega a 120. A da NVIDIA pede uma RTX 40 ou mais nova. A Reprojeção é nossa, serve a qualquer placa e responde mais rápido. Só em janela ou sem bordas',
    },
    re4: {
      play: 'Jogar', window: false, latency: true, mods: true,
      note: 'Em desenvolvimento, no monitor e em VR: a campanha inteira ainda não foi jogada. O save daqui é separado do seu, que fica como está na nuvem da Steam.',
      dlss: () => 'Tira o serrilhado e o borrão da imagem. O jogo não traz DLSS: desligado, vale o FSR do menu dele. Pede uma placa RTX',
      frames: 'Uma imagem a mais para cada uma do jogo. A da NVIDIA pede uma RTX 40 ou mais nova. A Reprojeção é nossa, serve a qualquer placa e responde mais rápido. Use o jogo em janela ou sem bordas',
    },
    're4-2005': {
      play: 'Jogar', window: false, latency: false, mods: true,
      note: 'Em desenvolvimento: a campanha inteira ainda não foi jogada, e o co-op está no começo. Câmera livre, mira e movimento modernos. As teclas novas, como a da faca e a do desvio, ficam em Comandos; de 1 a 5 trocam de arma. O save e as opções daqui são separados dos seus.',
      dlss: () => 'Tira o serrilhado e o borrão da imagem. DLAA dá a melhor imagem. Vale por completo ao abrir o jogo de novo. Pede uma placa RTX',
      frames: 'O jogo para em 60 por segundo; com um a mais para cada um, chega a 120. A da NVIDIA pede uma RTX 40 ou mais nova. A Reprojeção é nossa, serve a qualquer placa e responde mais rápido. Vale por completo ao abrir o jogo de novo',
    },
  };

  const dllGameBody = (card, ds, inst) => {
    const about = DLL_GAMES[card.gameId];
    const vr = vrOf(card);
    const inVr = !!(vr && vr.enabled);
    const jogar = !vr ? about.play : waitsHeadset(vr) ? 'Abrir e esperar o headset' : `Jogar ${inVr ? 'em VR' : 'no monitor'}`;
    const pick = async () => {
      const directory = await rpc.request('dialog/pickFolder', { title: `Pasta de ${card.displayName}` });
      if (directory) await act('dir', 'dllGame/setDirectory', { gameId: card.gameId, directory });
    };
    if (!ds.gameDirectory) {
      return [h('p', { text: 'O jogo não foi encontrado na Steam. Escolha a pasta dele.' }),
        h('div', { class: 'acts' }, button('Escolher a pasta do jogo', pick, { primary: true, disabled: working() }), button('Procurar de novo', () => load(true), { disabled: working() }))];
    }

    const target = (inst.targets || [])[0];
    const complete = ds.files === 'complete';
    const usable = ds.gameSupported && !ds.foreign.length && target;
    const play = async () => {
      if (ds.files === 'none' && ds.asksBeforeInstall) {
        const ok = await dialogs.confirmDialog({ title: `Instalar em ${card.displayName}`, message: ds.notice, okLabel: about.okInstall });
        if (!ok) return;
      }

      if (!complete && !(await install(card, target, true))) return;
      await launch(card);
    };
    const text = ds.running ? 'Jogo aberto' : busy.has('install') ? 'Instalando o mod…' : busy.has('launch') ? 'Abrindo…'
      : complete ? jogar : `${{ none: 'Instalar', incomplete: 'Reparar', outdated: 'Atualizar' }[ds.files]} e jogar`;
    const image = ds.monitor || {};
    const set = (params) => act('image', 'dllGame/setMonitorPlay', { gameId: card.gameId, ...params }, true);
    const missing = ds.missingNvidia || [];
    const nvidia = (params) => act('image', 'dllGame/findNvidia', { gameId: card.gameId, ...params });
    const pickNvidia = async () => {
      const directory = await rpc.request('dialog/pickFolder', { title: 'Pasta de um jogo com DLSS' });
      if (directory) await nvidia({ directory });
    };
    const setChoice = (c, value) => act('image', 'dllGame/setChoice', { gameId: card.gameId, key: c.key, value }, true);
    const changeKey = (c, value) => {
      const other = ds.choices.find((o) => o.anyKey && o.key !== c.key && ds.choiceValues[o.key] === value);
      if (!other) return setChoice(c, value);
      dialogs.toast(`${keyName(value)} já é de "${other.label}". Escolha outra tecla.`, 'error', 6000);
      return render();
    };
    const choiceRow = (c) => setRow(c.label, c.hint, c.anyKey
      ? keyPicker({ value: ds.choiceValues[c.key], label: c.label, onChange: (value) => changeKey(c, value) })
      : select({ options: c.options.map((o) => [o.value, o.label]), value: ds.choiceValues[c.key], label: c.label, onChange: (value) => setChoice(c, value) }));
    const groups = [...new Set((ds.choices || []).map((c) => c.group).filter(Boolean))];
    return [
      vr ? playModeRow(vr, (enabled) => act('vr', 'dllGame/setVr', { gameId: card.gameId, enabled }, true)) : null,
      connection(card),
      ds.gameSupported ? null : checkLine(false, 'Versão do jogo', `${ds.gameVersion || 'desconhecida'}; o mod precisa da ${ds.supportedGameVersion}`),
      ds.foreign.length ? checkLine(false, 'Outro mod', inst.message) : null,
      checkLine(complete, 'Mod do jogo', { none: 'não instalado', incomplete: 'faltam arquivos', outdated: 'há uma versão nova', complete: 'atualizado' }[ds.files]),
      vr ? vrLines(vr) : null,
      ds.conflicts.length ? checkLine(false, 'Outro mod de imagem', `${ds.conflicts.join(' e ')} na pasta do jogo; se a imagem falhar, teste sem ele`) : null,
      h('p', { class: 'muted small', text: ds.files === 'none' ? ds.notice : about.note }),
      about.mods ? modRow(card) : null,
      (ds.choices || []).filter((c) => !c.group).map(choiceRow),
      about.window ? setRow('Tela', 'Sem bordas, o jogo abre na resolução do monitor, e a do Windows não muda. Vale por completo ao abrir o jogo de novo', select({
        options: [['game', 'Como no menu do jogo'], ['fill', 'Cheia, sem bordas']], value: image.fill ? 'fill' : 'game', label: 'Tela',
        onChange: (value) => set({ fill: value === 'fill' }),
      })) : null,
      inVr ? [vrRows(vr.play, (params) => act('vr', 'dllGame/setVrPlay', { gameId: card.gameId, ...params }, true), { gameDlss: false, oneEye: false }), vrHelp()] : [
        setRow('DLSS', about.dlss(image), select({
          options: [['off', 'Desligado'], ...DLSS_MODES], value: image.ownDlss && image.dlss !== 'game' ? image.dlss : 'off', label: 'DLSS',
          onChange: (value) => set(value === 'off' ? { dlss: 'game', ownDlss: false } : { dlss: value, ownDlss: true }),
        })),
        image.ownDlss && image.dlss !== 'game' ? sharpnessRow(image.sharpness ?? 0.3, 'Desligada', 'Realça os detalhes depois do DLSS, sem mexer no HUD', (sharpness) => set({ sharpness })) : null,
        setRow('Quadros gerados', about.frames, select({
          options: [['game', 'Desligados'], ['nvidia', 'NVIDIA'], ['reprojection', 'Reprojeção (ModBridge)']], value: image.frames || 'game', label: 'Quadros gerados',
          onChange: (value) => set({ frames: value }),
        })),
        about.latency ? setRow('Baixa latência', 'O jogo lê os comandos mais tarde, e eles aparecem mais cedo. Ajuda quando a placa está no limite. Automática: liga junto com os quadros gerados', select({
          options: [['game', 'Automática'], ['on', 'Ligada'], ['boost', 'Ligada, com Boost'], ['off', 'Desligada']], value: image.latency || 'game', label: 'Baixa latência',
          onChange: (value) => set({ latency: value }),
        })) : null,
      ],
      groups.map((group) => more(`${card.gameId}-${group}`, group, ds.choices.filter((c) => c.group === group).map(choiceRow))),
      missing.length ? setRow('Arquivos do DLSS', `Falta ${missing.join(' e ')}. São da NVIDIA e vêm com outros jogos: o ModBridge copia de um deles`, [
        button('Procurar nos meus jogos', () => nvidia({}), { disabled: working() }), button('Escolher a pasta', pickNvidia, { disabled: working() })]) : null,
      missingPackage(inst),
      startLine(ds),
      launchBar(card, inVr && ds.running ? button('Ligar o VR de novo', () => act('launch', 'dllGame/enterVr', { gameId: card.gameId }), { disabled: working(), title: 'Para quem saiu do VR com o jogo aberto' }) : null, button(text, play, { primary: true, disabled: working() || ds.running || (!complete && (!usable || !inst.bundledModFile)) })),
      more(card.gameId, 'Detalhes e manutenção', [
        folder(ds.gameDirectory),
        ds.savesDirectory ? h('p', { class: 'muted small', text: 'Saves de jogar com o mod:' }) : null,
        ds.savesDirectory ? folder(ds.savesDirectory) : null,
        h('div', { class: 'acts' },
          button('Trocar a pasta', pick, { disabled: working() }),
          ds.savesDirectory ? button('Abrir a pasta dos saves', () => rpc.request('app/revealInExplorer', { path: ds.savesDirectory })) : null,
          ds.chosen ? button('Usar a da Steam', () => act('dir', 'dllGame/setDirectory', { gameId: card.gameId }), { disabled: working() }) : null,
          usable && ds.files !== 'none' ? button('Reparar o mod', () => install(card, target), { disabled: working() || ds.running || !inst.bundledModFile }) : null,
          target && ds.files !== 'none' ? button('Remover o mod', () => removeMod(card, target), { danger: true, disabled: working() || ds.running }) : null),
      ]),
    ];
  };

  // ---------------------------------------------------------------- Cyberpunk

  const cyberpunkBody = (card, cp, inst) => {
    const pick = async () => {
      const directory = await rpc.request('dialog/pickFolder', { title: 'Pasta do Cyberpunk 2077' });
      if (directory) await act('dir', 'cyberpunk/setDirectory', { directory });
    };
    if (!cp.gameDirectory) {
      return [h('p', { text: 'O jogo não foi encontrado na Steam. Escolha a pasta dele.' }),
        h('div', { class: 'acts' }, button('Escolher a pasta do jogo', pick, { primary: true, disabled: working() }), button('Procurar de novo', () => load(true), { disabled: working() }))];
    }

    const target = (inst.targets || [])[0];
    const complete = cp.files === 'complete';
    const vrCard = vrOf(card);
    const vr = vrCard.enabled;
    const place = vr ? 'em VR' : 'no monitor';
    const waits = waitsHeadset(vrCard);
    const setStart = (params) => act('vr', 'cyberpunk/setVrStart', params, true);
    const setPlay = (params) => act('vr', 'cyberpunk/setVrPlay', params, true);
    const flat = cp.monitor || {};
    const setFlat = (params) => act('vr', 'cyberpunk/setMonitorPlay', params, true);
    const dlssModes = [['game', 'O do menu do jogo'], ...DLSS_MODES];
    const text = cp.running ? 'Jogo aberto' : busy.has('install') ? 'Instalando o mod…' : busy.has('launch') ? 'Abrindo…'
      : complete ? (waits ? 'Abrir e esperar o headset' : `Jogar ${place}`) : `${{ none: 'Instalar', incomplete: 'Reparar', outdated: 'Atualizar' }[cp.files]} e jogar`;
    const play = async () => {
      if (!complete && !(await install(card, target, true))) return;
      await act('launch', 'cyberpunk/launch', {}, true);
    };
    const usable = cp.gameSupported && !cp.foreign.length && target;
    return [
      playModeRow(vrCard, (enabled) => act('vr', 'cyberpunk/setVr', { enabled }, true)),
      connection(card),
      cp.gameSupported ? null : checkLine(false, 'Versão do jogo', inst.message || 'ainda não funciona com o mod'),
      checkLine(complete, 'Mod do jogo', { none: 'não instalado', incomplete: 'faltam arquivos', outdated: 'há uma versão nova', complete: 'atualizado' }[cp.files]),
      vrLines(vrCard),
      cp.conflicts.map((c) => checkLine(false, c.name, c.text)),
      modRow(card),
      vr ? [
        vrRows(cp, setPlay, { gameDlss: true, oneEye: true }),
        toggleRow('Continuar do último save', cp.menuOnMonitor ? 'Só com o menu no headset' : 'Cinco segundos para escolher outro', cp.continueLast && !cp.menuOnMonitor, (value) => setStart({ continueLast: value }), { disabled: working() || cp.menuOnMonitor }),
        setRow('No menu do jogo', 'O 3D entra só dentro da fase', select({
          options: [['headset', 'Tela grande no headset'], ['monitor', 'Só no monitor']], value: cp.menuOnMonitor ? 'monitor' : 'headset', label: 'No menu do jogo',
          onChange: (value) => setStart({ menuOnMonitor: value === 'monitor' }),
        })),
        vrHelp(),
      ] : [
        setRow('Quadros gerados', 'Uma imagem a mais para cada uma do jogo. A da NVIDIA pede uma RTX 40 ou mais nova. A Reprojeção é nossa, serve a qualquer placa e responde mais rápido. Use o jogo em janela ou sem bordas', select({
          options: [['game', 'Como no menu do jogo'], ['nvidia', 'NVIDIA'], ['reprojection', 'Reprojeção (ModBridge)']], value: flat.frames || 'game', label: 'Quadros gerados',
          onChange: (value) => setFlat({ frames: value }),
        })),
        setRow('DLSS', 'Quem amplia a imagem', select({
          options: [['game', 'Do jogo'], ['mod', 'Do ModBridge']], value: flat.ownDlss ? 'mod' : 'game', label: 'DLSS',
          onChange: (value) => setFlat({ ownDlss: value === 'mod' }),
        })),
        setRow('Modo do DLSS', 'O menu do jogo fica como está', select({
          options: dlssModes, value: flat.dlss || 'game', label: 'Modo do DLSS', onChange: (value) => setFlat({ dlss: value }),
        })),
        cyberpunkSharpness(Boolean(flat.ownDlss), flat.sharpness ?? 0, (sharpness) => setFlat({ sharpness })),
        setRow('Baixa latência', 'O jogo lê os comandos mais tarde, e eles aparecem mais cedo', select({
          options: [['game', 'Do jogo (Reflex)'], ['on', 'Do ModBridge'], ['boost', 'Do ModBridge, com Boost'], ['off', 'Desligada']], value: flat.latency || 'game', label: 'Baixa latência',
          onChange: (value) => setFlat({ latency: value }),
        })),
      ],
      missingPackage(inst),
      startLine(cp),
      launchBar(card, vr && cp.running ? button('Ligar o VR de novo', () => act('launch', 'cyberpunk/enterVr', {}), { disabled: working(), title: 'Para quem saiu do VR com o jogo aberto' }) : null, button(text, play, { primary: true, disabled: working() || cp.running || (!complete && (!usable || !inst.bundledModFile)) })),
      more('cyberpunk', 'Detalhes e manutenção', [
        folder(cp.gameDirectory),
        h('div', { class: 'acts' },
          button('Trocar a pasta', pick, { disabled: working() }),
          cp.chosen ? button('Usar a da Steam', () => act('dir', 'cyberpunk/setDirectory', { directory: null }), { disabled: working() }) : null,
          usable && cp.files !== 'none' ? button('Reparar o mod', () => install(card, target), { disabled: working() || cp.running || !inst.bundledModFile }) : null,
          target && cp.files !== 'none' ? button('Remover o mod', () => removeMod(card, target), { danger: true, disabled: working() || cp.running }) : null),
      ]),
    ];
  };

  /** A última abertura, só quando algo não ligou. */
  const startLine = (cp) => {
    if (cp.notLoaded) return checkLine(false, 'O mod não ligou', 'O jogo está aberto sem o ModBridge. Feche-o e veja se outro mod atrapalha.');
    const s = cp.lastStart;
    if (!s) return null;
    const vrFailed = s.on && (cp.vrEnabled || (cp.vr && cp.vr.enabled)) && s.vrOn === false;
    if (s.on && !s.reason && !vrFailed) return null;
    const when = new Date(s.atMs).toLocaleString('pt-BR', { dateStyle: 'short', timeStyle: 'short' });
    return checkLine(false, !s.on ? 'Na última vez o mod não ligou' : vrFailed ? 'Na última vez o VR não ligou' : 'Na última vez houve uma falha', `${when}. ${s.reason || (vrFailed ? s.vrReason : '') || 'O registro não diz o motivo.'}`);
  };

  // ---------------------------------------------------------------- controle virtual e jogos em estudo

  const extras = h('div', { class: 'play-extras' });
  const renderExtras = () => {
    clear(extras);
    const g = gamepad;
    const installing = gamepadBusy || !!(state.runtime && state.runtime.gamepadInstalling);
    const text = !g ? 'verificando' : !g.bridgeReachable ? 'sem resposta do ModBridge' : g.gamepad ? `instalado${g.driverVersion ? `, ${g.driverVersion}` : ''}` : 'não instalado';
    extras.append(more('extras', 'Controle virtual e outros jogos', [
      setRow('Controle virtual', `Só para mods que apertam botões por você: ${text}`, g && g.gamepad ? h('span', { class: 'tag ok', text: 'pronto' })
        : button(installing ? 'Instalando…' : 'Instalar', installGamepad, { disabled: installing || (g && g.cliAvailable === false) })),
      h('p', { class: 'muted small', text: "Baldur's Gate 3 e The Witcher 3 estão em estudo." }),
    ]));
  };

  const installGamepad = async () => {
    if (!(await confirmGamepadInstall())) return;
    gamepadBusy = true;
    renderExtras();
    try {
      const result = await rpc.request('gamepad/install');
      dialogs.toast(result.message, result.success ? 'success' : 'error', 8000);
    } catch (error) {
      dialogs.toast(errorMessage(error), 'error', 8000);
    } finally {
      gamepadBusy = false;
      await loadGamepad();
      renderExtras();
    }
  };
  root.insertBefore(h('div', { class: 'play-side' }, list, extras), detail);

  const off = [on('games', render), on('runtime', () => { if (!working()) render(); })];
  render();
  renderExtras();
  load(false);
  loadGamepad().then(renderExtras);
  const timer = setInterval(poll, 5000);
  playPage = { select: (id) => { selected = id; render(); } };
  await page.show({ body: root, className: 'full' });
  clearInterval(timer);
  off.forEach((stop) => stop());
  playPage = null;
}

/** Marca um jogo na tela Jogar (aberta agora ou depois). */
export function selectGame(gameId) {
  storageSet(SELECTED_KEY, gameId);
  if (playPage) playPage.select(gameId);
}

/**
 * Consentimento explícito antes de instalar o SKSE64 (loader de terceiros aceito, PLANO-SKYRIM §3), com a escolha da
 * origem: o arquivo oficial (achado em Downloads ou escolhido) ou o build do código-fonte oficial que vem no pacote.
 * Devolve { source, archivePath } ou null (cancelado).
 */
async function confirmSkseInstall(sk) {
  const options = [];
  for (const path of sk.skseArchives || []) {
    options.push({ source: 'archive', archivePath: path, label: `Arquivo oficial: ${path}` });
  }
  options.push({ source: 'archive', archivePath: null, pick: true, label: `Escolher o arquivo oficial (${sk.skseArchiveName} ou a pasta extraída)…` });
  if (sk.bundledSkse) {
    options.push({
      source: 'bundled',
      archivePath: null,
      label: `Build do código-fonte oficial que vem no ModBridge (SKSE ${sk.supportedSkseVersion}, tag fixada)${sk.bundledSkseHasScripts ? '' : ' — sem os scripts Papyrus do SKSE'}`,
    });
  }

  let selected = 0;
  const radios = options.map((option, index) => h('label', { class: 'row gap' },
    h('input', { type: 'radio', name: 'skse-source', checked: index === 0, onchange: () => { selected = index; } }),
    h('span', { text: option.label })));

  const body = h('div', { class: 'consent' },
    h('p', { class: 'modal-message', text: `O SKSE64 (Skyrim Script Extender) é o carregador de mods do Skyrim, gratuito, feito por Ian Patterson, Stephen Abel e equipe (skse.silverlock.org). O ModBridge é um plugin do SKSE: sem ele, o mod não carrega.` }),
    h('ul', { class: 'consent-list' },
      h('li', { text: `O ModBridge copia o SKSE ${sk.supportedSkseVersion} (skse64_loader.exe, skse64_1_7_104.dll e os scripts em Data\\Scripts) para a pasta do jogo: ${sk.gameDirectory}. Arquivos que já estavam lá são guardados e voltam ao desinstalar.` }),
      h('li', { text: 'Não precisa de permissão de administrador nem muda nada fora da pasta do jogo. O executável do Skyrim não é alterado: o SKSE só age quando o jogo é aberto pelo skse64_loader.exe.' }),
      h('li', { text: `O binário oficial só está no Nexus (exige conta): baixe ${sk.skseArchiveName} em ${sk.skseNexusUrl}. Sem ele, use o build do código-fonte oficial que vem no ModBridge.` }),
      h('li', { text: 'Para remover: "Remover" no cartão do Skyrim tira o ModBridge e o SKSE que ele instalou (o SKSE fica se outros mods o usarem).' })),
    h('div', { class: 'field-label', text: 'De onde instalar' }),
    ...radios);

  const ok = await dialogs.modal({
    title: 'Instalar o SKSE64 (loader de mods do Skyrim)',
    body,
    width: 640,
    cancelValue: false,
    buttons: [
      { label: 'Concordo, instalar', value: true, primary: true },
      { label: 'Cancelar', value: false },
      { label: 'Abrir o Nexus…', validate: async () => { rpc.request('app/openExternal', { url: sk.skseNexusUrl }).catch(() => {}); return false; } },
    ],
  });
  if (!ok) return null;

  const option = options[selected];
  if (option.pick) {
    const picked = await rpc.request('dialog/pickFile', {
      title: `Arquivo oficial do SKSE (${sk.skseArchiveName})`,
      filters: [{ name: 'SKSE64 (7z/zip)', extensions: ['7z', 'zip'] }],
    });
    if (!picked || !picked.path) return null;
    return { source: 'archive', archivePath: picked.path };
  }

  return { source: option.source, archivePath: option.archivePath };
}

/** Consentimento explícito antes de instalar o ViGEmBus (driver; precisa de administrador). */
function confirmGamepadInstall() {
  const body = h('div', { class: 'consent' },
    h('p', { class: 'modal-message', text: 'O ViGEmBus é um driver gratuito e de código aberto (Nefarius Software Solutions) que cria um controle de Xbox 360 virtual no Windows. O ModBridge usa esse controle para os scripts "apertarem botões" em jogos que só aceitam controle.' }),
    h('ul', { class: 'consent-list' },
      h('li', { text: 'O ModBridge baixa o instalador oficial do ViGEmBus, confere o SHA-256 e a assinatura digital e o executa.' }),
      h('li', { text: 'Instalar um driver exige permissão de administrador: o Windows vai mostrar o aviso do Controle de Conta de Usuário (UAC). Sem o seu "Sim" lá, nada é instalado.' }),
      h('li', { text: 'Só o controle virtual depende do ViGEmBus. Teclado e mouse virtuais, os mods dos jogos e os seus projetos funcionam sem ele.' }),
      h('li', { text: 'Depois da instalação o bridge é reiniciado para detectar o driver (uma execução em andamento é interrompida). Para desinstalar: Configurações do Windows → Aplicativos → ViGEmBus Driver.' })));

  return dialogs.modal({
    title: 'Instalar o driver do controle virtual (ViGEmBus)',
    body,
    width: 580,
    cancelValue: false,
    buttons: [
      { label: 'Concordo, instalar', value: true, primary: true },
      { label: 'Cancelar', value: false },
    ],
  });
}
