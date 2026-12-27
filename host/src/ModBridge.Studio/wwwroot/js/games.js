// "Jogos e mods": um cartão por jogo (status ao vivo do monitor + detecção do instalador: mod instalado →
// conectado → scripts rodando), instalar/atualizar/remover o mod por destino (ex.: perfis Fabric do Minecraft), a parte
// do Skyrim (SKSE64 com consentimento explícito, bAlwaysActive, "Abrir com SKSE"), a do Cyberpunk (VR ou monitor, outros
// mods, última abertura) e o cartão do controle virtual (ViGEmBus, com consentimento explícito antes de instalar).

import * as rpc from './rpc.js';
import { state, on } from './state.js';
import { icons } from './icons.js';
import { h, clear, errorMessage, formatTime } from './util.js';
import * as dialogs from './dialogs.js';

const LINK_LABEL = {
  modNotInstalled: 'Mod não instalado',
  modInstalled: 'Mod instalado',
  connected: 'Conectado',
  scriptsRunning: 'Scripts rodando',
};

const LINK_ORDER = { scriptsRunning: 3, connected: 2, modInstalled: 1, modNotInstalled: 0 };

const INSTALL_LABEL = {
  notDetected: 'Jogo não encontrado',
  gameFound: 'Jogo encontrado, sem o mod',
  loaderMissing: 'Falta o loader de mods',
  installed: 'Mod instalado',
  outdated: 'Mod desatualizado',
  notSupportedYet: 'Em breve',
  notRequired: 'Sem mod (conexão direta)',
  unsupportedVersion: 'Versão não suportada',
};

const SKSE_LABEL = {
  missing: 'SKSE não instalado',
  otherRuntime: 'SKSE de outra versão',
  installed: 'SKSE instalado',
};

const BRIDGE_LABEL = {
  stopped: 'parado',
  starting: 'iniciando…',
  running: 'rodando (iniciado pelo ModBridge)',
  attached: 'usando um bridge que já estava aberto',
  crashed: 'caiu — reiniciando',
  failed: 'falhou',
};

export function linkLabel(name) {
  return LINK_LABEL[name] || name || '';
}

export function bridgeLabel(name) {
  return BRIDGE_LABEL[name] || name || '';
}

/** Jogo com o melhor estado (scripts rodando > conectado > mod instalado > nada). */
export function bestGame(games) {
  return [...(games || [])].sort((a, b) => (LINK_ORDER[b.state] || 0) - (LINK_ORDER[a.state] || 0))[0] || null;
}

/** "client"/"server"/"both" → texto. */
export function sidesText(sides) {
  const list = sides || [];
  const client = list.includes('client');
  const server = list.includes('server');
  if (list.includes('both') || (client && server)) return 'cliente + servidor';
  if (client) return 'cliente';
  if (server) return 'servidor';
  return '';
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

let dialogOpen = false;

/** Abre o diálogo "Jogos e mods" (um só por vez). */
export async function openGamesDialog() {
  if (dialogOpen) return;
  dialogOpen = true;

  const root = h('div', { class: 'games' });
  const busy = new Set();
  let data = null;
  let loadError = '';
  let gamepad = null;
  let gamepadBusy = false;
  /** Partes recolhidas que a pessoa abriu: a tela se refaz quando o status muda. */
  const opened = new Set();
  const more = (key, title, children, open = false) => h('details', {
    class: 'more', open: open || opened.has(key), ontoggle: (event) => (event.target.open ? opened.add(key) : opened.delete(key)),
  }, h('summary', { text: title }), children);

  const liveStatus = (gameId) => (state.games || []).find((g) => g.gameId === gameId) || null;

  const render = () => {
    clear(root);
    const rt = state.runtime;
    root.appendChild(h('div', { class: 'games-bridge muted small' },
      h('span', { class: `status-dot ${rt && (rt.bridgeState === 'running' || rt.bridgeState === 'attached') ? 'connected' : rt && rt.bridgeState === 'starting' ? 'connecting' : 'disconnected'}` }),
      h('span', { text: rt ? `Bridge: ${bridgeLabel(rt.bridgeState)}${rt.bridgeMessage && rt.bridgeState === 'failed' ? ` — ${rt.bridgeMessage}` : ''}` : 'Bridge: …' }),
      h('span', { class: 'muted', text: ' · Instale o mod e abra o jogo: ele conecta sozinho.' })));

    if (loadError) {
      root.appendChild(h('div', { class: 'error-text small', text: loadError }));
    }

    if (!data) {
      root.appendChild(h('div', { class: 'empty', text: 'Procurando os jogos…' }));
    } else {
      const grid = h('div', { class: 'games-grid' });
      const cards = [...data.games];
      // Jogos que conectaram depois da última leitura (ex.: mock) também aparecem.
      for (const live of state.games || []) {
        if (!cards.some((c) => c.gameId === live.gameId)) {
          cards.push({ gameId: live.gameId, displayName: live.displayName, status: live, install: null });
        }
      }

      const missing = [];
      for (const card of cards) {
        const status = liveStatus(card.gameId) || card.status;
        const away = card.install && ['notDetected', 'notSupportedYet'].includes(card.install.state) && !(status && status.connected);
        if (away) missing.push(card);
        else grid.appendChild(gameCard({ ...card, status }));
      }

      grid.appendChild(gamepadCard());
      root.appendChild(grid);
      if (missing.length) {
        root.appendChild(more('missing', `Outros jogos (${missing.length}): ${missing.map((c) => c.displayName).join(', ')}`,
          h('div', { class: 'games-grid' }, missing.map((card) => gameCard({ ...card, status: liveStatus(card.gameId) || card.status })))));
      }
    }
  };

  const load = async (refresh) => {
    try {
      data = await rpc.request(refresh ? 'games/refresh' : 'games/status');
      loadError = '';
    } catch (error) {
      loadError = errorMessage(error);
    }

    render();
  };

  // O jogo abre e fecha com a tela aberta: relê e só redesenha se algo mudou.
  const poll = async () => {
    if (!data || busy.size || document.hidden) return;
    try {
      const fresh = await rpc.request('games/status');
      if (busy.size || JSON.stringify(fresh) === JSON.stringify(data)) return;
      data = fresh;
      render();
    } catch {
      // a próxima volta tenta de novo
    }
  };

  const loadGamepad = async () => {
    try {
      gamepad = await rpc.request('gamepad/status');
    } catch (error) {
      gamepad = { bridgeReachable: false, error: errorMessage(error), cliAvailable: true };
    }

    render();
  };

  // ---------------------------------------------------------------- cartão de jogo

  const gameCard = (card) => {
    const s = card.status;
    const inst = card.install;
    const comingSoon = inst && inst.state === 'notSupportedYet';
    // Jogos que não precisam de mod (ex.: VRChat via OSC): "pronto" em vez de "mod instalado".
    const noModNeeded = inst && inst.state === 'notRequired';
    const link = s ? s.state : (noModNeeded ? 'modInstalled' : 'modNotInstalled');
    const gameMissing = inst && inst.state === 'notDetected' && link === 'modNotInstalled';
    const linkText = noModNeeded && link === 'modInstalled' ? 'Pronto (sem mod)'
      : gameMissing ? 'Jogo não encontrado'
      : linkLabel(link);
    const children = [];

    children.push(h('div', { class: 'game-head' },
      h('span', { class: 'game-icon', html: icons.gamepad }),
      h('span', { class: 'game-name', text: card.displayName }),
      h('span', { class: `badge link-${comingSoon ? 'soon' : link}`, text: comingSoon ? 'Em breve' : linkText })));

    if (s && s.connected) {
      const parts = [`Sessão ${s.sessionId}`];
      if (s.gameVersion) parts.push(`versão ${s.gameVersion}`);
      const sides = sidesText(s.sides);
      if (sides) parts.push(sides);
      if (s.connectedSinceMs) parts.push(`desde ${formatTime(s.connectedSinceMs).slice(0, 8)}`);
      children.push(h('div', { class: 'game-line', text: parts.join(' · ') }));
    }

    if (s && s.state === 'scriptsRunning' && s.summary) {
      children.push(h('div', { class: 'muted small', text: s.summary }));
    }

    if (!inst) {
      children.push(h('div', { class: 'field-hint', text: 'Jogo sem instalador (ex.: o mock de testes): só o status da conexão.' }));
      return h('div', { class: `game-card link-${link}` }, children);
    }

    const versions = [];
    if (inst.installedVersion) versions.push(`instalado: ${inst.installedVersion}`);
    if (inst.bundledVersion) versions.push(`no pacote: ${inst.bundledVersion}`);
    // O selo do alto já diz "instalado", "não instalado" e "não encontrado": aqui, só o que falta resolver.
    const incomplete = card.cyberpunk && card.cyberpunk.files === 'incomplete';
    const problem = incomplete || ['loaderMissing', 'outdated', 'unsupportedVersion'].includes(inst.state);
    if (problem || versions.length) children.push(h('div', { class: 'game-install' },
      problem ? h('span', { class: `badge install-${inst.state}`, text: incomplete ? 'Instalação incompleta' : INSTALL_LABEL[inst.state] || inst.state }) : null,
      versions.length ? h('span', { class: 'muted small', text: versions.join(' · ') }) : null));

    if (inst.message && !(card.cyberpunk && inst.state === 'installed')) {
      children.push(h('p', { class: 'game-message', text: inst.message }));
    }

    if (inst.helpUrl) {
      children.push(h('div', { class: 'row gap' },
        h('button', {
          type: 'button',
          class: `btn small${inst.state === 'loaderMissing' ? ' primary' : ''}`,
          text: card.gameId === 'skyrim' ? 'Página do SKSE…'
            : inst.state === 'loaderMissing' ? 'Baixar o instalador do loader…' : 'Ajuda…',
          title: inst.helpUrl,
          onclick: () => rpc.request('app/openExternal', { url: inst.helpUrl }).catch(() => {}),
        })));
    }

    if (noModNeeded) {
      // Nada a instalar: só a mensagem (ex.: "Ative o OSC no Menu de Ação → Opções → OSC").
      return h('div', { class: `game-card link-${link}` }, children);
    }

    if (card.skyrim) {
      children.push(...skyrimSection(card.skyrim));
    }

    if (card.cyberpunk) {
      children.push(...cyberpunkSection(card, card.cyberpunk, inst));
      return h('div', { class: `game-card link-${link}` }, children);
    }

    if ((inst.targets || []).length) {
      children.push(h('div', { class: 'field-label', text: 'Onde instalar' }));
      for (const target of inst.targets) {
        children.push(targetRow(card, inst, target));
      }
    }

    const canInstallSomewhere = (inst.targets || []).length > 0;
    if (!inst.bundledModFile && canInstallSomewhere) {
      children.push(h('div', { class: 'field-hint', text: 'O mod deste jogo não veio neste pacote: em desenvolvimento, compile o mod (games/<jogo>) ou use o ModBridge.exe publicado.' }));
    }

    return h('div', { class: `game-card link-${comingSoon ? 'soon' : link}` }, children);
  };

  const targetRow = (card, inst, target) => {
    const key = `${card.gameId}|${target.id}`;
    const working = busy.has(key);
    const installed = !!target.installedModFile;
    const outdated = installed && inst.bundledVersion && target.installedModVersion
      && compareVersions(target.installedModVersion, inst.bundledVersion) < 0;

    const details = [];
    if (target.gameVersion) details.push(`jogo ${target.gameVersion}`);
    if (target.loaderVersion) details.push(`loader ${target.loaderVersion}`);
    details.push(installed ? `mod ${target.installedModVersion || 'instalado'}` : 'sem o mod');

    const buttons = [];
    if (!installed || outdated) {
      buttons.push(h('button', {
        type: 'button',
        class: 'btn small primary',
        text: working ? 'Aguarde…' : outdated ? 'Atualizar' : 'Instalar',
        disabled: working || !inst.bundledModFile,
        title: inst.bundledModFile ? `Copia ${inst.bundledModFile} para ${target.modsDirectory}` : 'O mod não veio neste pacote.',
        onclick: () => runInstall(card, target, false),
      }));
    }

    if (installed) {
      buttons.push(h('button', {
        type: 'button',
        class: 'btn small danger',
        text: 'Remover',
        disabled: working,
        title: target.installedModFile,
        onclick: () => runInstall(card, target, true),
      }));
    }

    return h('div', { class: 'game-target' },
      h('div', { class: 'game-target-text' },
        h('div', { class: 'game-target-name', text: target.displayName }),
        h('div', { class: 'muted small', text: details.join(' · ') }),
        h('div', { class: 'muted small mono ellipsis', text: target.modsDirectory, title: target.modsDirectory })),
      h('div', { class: 'row gap' }, buttons));
  };

  const runInstall = async (card, target, uninstall) => {
    if (uninstall) {
      const skyrimNote = card.gameId === 'skyrim'
        ? '\n\nRemove só o que o ModBridge instalou (pelo manifesto), tira o ModBridge.esp do Plugins.txt e desfaz o bAlwaysActive. O SKSE instalado pelo ModBridge também sai, a menos que outros mods usem o SKSE. Antes, no jogo, use o poder "ModBridge" → Desligar e salve.'
        : card.gameId === 'cyberpunk' ? '\n\nSai só o que o ModBridge instalou. O jogo, os saves, os outros mods e a sua escolha entre VR e monitor ficam.' : '';
      const ok = await dialogs.confirmDialog({
        title: 'Remover o mod',
        message: `Remover o mod ModBridge de "${target.displayName}"?\n${target.modsDirectory}${skyrimNote}`,
        okLabel: 'Remover',
        danger: true,
      });
      if (!ok) return;
    }

    const key = `${card.gameId}|${target.id}`;
    busy.add(key);
    render();
    try {
      const result = await rpc.request(uninstall ? 'games/uninstall' : 'games/install', { gameId: card.gameId, targetId: target.id });
      dialogs.toast(result.message || (result.success ? 'Pronto.' : 'Não deu certo.'), result.success ? 'success' : 'error', 6000);
    } catch (error) {
      dialogs.toast(errorMessage(error), 'error', 8000);
    } finally {
      busy.delete(key);
      await load(false);
    }
  };

  // ---------------------------------------------------------------- Skyrim (SKSE, bAlwaysActive, abrir)

  const skyrimSection = (sk) => {
    const out = [];
    if (!sk.gameDirectory) return out;
    const working = busy.has('skyrim|skse') || busy.has('skyrim|ini') || busy.has('skyrim|launch') || busy.has('skyrim|rdp');

    const skseText = sk.skse === 'installed'
      ? `SKSE ${sk.skseVersion || '?'}${sk.skseInstalledByModBridge ? ' (instalado pelo ModBridge)' : ''}`
      : SKSE_LABEL[sk.skse] || sk.skse;
    out.push(h('div', { class: 'game-install' },
      h('span', { class: `badge ${sk.skse === 'installed' ? 'ok' : 'warn'}`, text: skseText }),
      h('span', { class: 'muted small', text: `jogo ${sk.gameVersion || '?'} · suportado: ${sk.supportedGameVersion} + SKSE ${sk.supportedSkseVersion}` })));

    const buttons = [];
    if (sk.gameSupported && sk.skse !== 'installed') {
      buttons.push(h('button', {
        type: 'button',
        class: 'btn small primary',
        text: busy.has('skyrim|skse') ? 'Instalando o SKSE…' : 'Instalar SKSE…',
        disabled: working,
        onclick: () => installSkse(sk),
      }));
    }

    if (sk.canLaunch) {
      buttons.push(h('button', {
        type: 'button',
        class: 'btn small',
        text: busy.has('skyrim|launch') ? 'Abrindo…' : 'Abrir com SKSE',
        title: `${sk.gameDirectory}\\skse64_loader.exe`,
        disabled: working,
        onclick: () => skyrimAction('launch', 'skyrim/launch', {}),
      }));
    }

    const activeBtn = !sk.gameSupported ? null : h('button', {
      type: 'button',
      class: 'btn small',
      text: sk.alwaysActive ? 'Voltar a pausar sem foco' : 'Não pausar sem foco (recomendado)',
      title: `bAlwaysActive em ${sk.alwaysActiveFile}`,
      disabled: working,
      onclick: () => skyrimAction('ini', 'skyrim/setAlwaysActive', { enabled: !sk.alwaysActive }),
    });
    if (activeBtn && !sk.alwaysActive) buttons.push(activeBtn);
    if (buttons.length) out.push(h('div', { class: 'row gap wrap' }, buttons));

    if (sk.gameSupported) {
      const remote = sk.remoteSession && !sk.allowRemoteDesktop;
      out.push(more('skyrim', 'Avançado', [
        sk.alwaysActive ? h('div', { class: 'row gap' }, activeBtn) : null,
        h('label', { class: 'row gap small', title: 'Grava [game] allow_remote_desktop no ModBridge.toml do jogo; volta ao atualizar ou reinstalar o mod.' },
          h('input', {
            type: 'checkbox',
            checked: !!sk.allowRemoteDesktop,
            disabled: working,
            onchange: (event) => skyrimAction('rdp', 'skyrim/setAllowRemoteDesktop', { enabled: event.target.checked }),
          }),
          h('span', { text: 'Permitir pela área de trabalho remota' })),
        remote ? h('div', { class: 'game-install' },
          h('span', { class: 'badge warn', text: 'Área de Trabalho Remota' }),
          h('span', { class: 'muted small', text: 'Esta sessão é remota: o Skyrim recusa abrir assim. Marque a opção acima para abrir mesmo assim.' })) : null,
        h('div', { class: 'muted small', text: sk.pluginActive ? 'ModBridge.esp ativo no Plugins.txt.' : 'ModBridge.esp ainda não está ativo no Plugins.txt (ativa ao instalar).' }),
      ], remote));
    }

    const hints = [];
    if (sk.gameSupported) {
      hints.push('Sempre abra pelo SKSE ("Abrir com SKSE"): pelo launcher da Steam o ModBridge não carrega.');
    }
    for (const text of hints) out.push(h('div', { class: 'muted small', text }));
    return out;
  };

  const skyrimAction = async (key, method, params) => {
    busy.add(`skyrim|${key}`);
    render();
    try {
      const result = await rpc.request(method, params);
      dialogs.toast(result.message || (result.success ? 'Pronto.' : 'Não deu certo.'), result.success ? 'success' : 'error', 8000);
    } catch (error) {
      dialogs.toast(errorMessage(error), 'error', 8000);
    } finally {
      busy.delete(`skyrim|${key}`);
      await load(false);
    }
  };

  const installSkse = async (sk) => {
    const choice = await confirmSkseInstall(sk);
    if (!choice) return;
    await skyrimAction('skse', 'skyrim/installSkse', choice);
  };

  // ---------------------------------------------------------------- Cyberpunk (VR ou monitor)

  const cyberpunkSection = (card, cp, inst) => {
    const out = [];
    const working = [...busy].some((k) => k.startsWith('cyberpunk|'));
    const pick = h('button', { type: 'button', class: 'btn small', text: cp.gameDirectory ? 'Trocar…' : 'Escolher a pasta do jogo…', disabled: working, onclick: () => pickCyberpunk() });
    if (!cp.gameDirectory) return [h('div', { class: 'row gap' }, pick)];

    const installed = cp.files !== 'none';
    out.push(h('div', { class: 'game-target' },
      h('div', { class: 'game-target-text' },
        h('div', { class: 'game-target-name', text: `Cyberpunk 2077 ${cp.gameVersion || ''}`.trim() }),
        h('div', { class: 'muted small mono ellipsis', text: cp.gameDirectory, title: cp.gameDirectory })),
      h('div', { class: 'row gap' },
        cp.chosen ? h('button', { type: 'button', class: 'btn small', text: 'Usar a da Steam', disabled: working, onclick: () => gameAction('cyberpunk|dir', 'cyberpunk/setDirectory', { directory: null }) }) : null,
        pick)));

    // Numa versão desconhecida nada liga: a mensagem do cartão já diz.
    if (installed && cp.gameSupported) {
      const option = (vr, text) => h('label', { class: 'row gap small' },
        h('input', {
          type: 'radio',
          name: 'cyberpunk-mode',
          checked: !!cp.vrEnabled === vr,
          disabled: working,
          onchange: () => gameAction('cyberpunk|vr', 'cyberpunk/setVr', { enabled: vr }),
        }),
        h('span', { text }));
      out.push(h('div', { class: 'game-install', attrs: { role: 'radiogroup', 'aria-label': 'Jogar em' } },
        h('strong', { class: 'small', text: 'Jogar em' }), option(false, 'Monitor'), option(true, 'VR')));
      if (cp.vrEnabled) {
        out.push(badgeLine('warn', cp.openXr && cp.openXrExists ? null : 'Sem VR', openXrText(cp)));
      }

      out.push(...startLines(cp));
    }

    for (const c of cp.conflicts) {
      out.push(badgeLine('warn', c.name, c.text, c.files.join('\n')));
    }

    const target = (inst.targets || [])[0];
    const buttons = [];
    if (target && cp.gameSupported && !cp.foreign.length && cp.files !== 'complete') {
      const text = { none: 'Instalar…', incomplete: 'Reparar', outdated: 'Atualizar' }[cp.files];
      buttons.push(h('button', {
        type: 'button',
        class: 'btn small primary',
        text: busy.has('cyberpunk|game') ? 'Aguarde…' : text,
        disabled: working || cp.running || !inst.bundledModFile,
        title: cp.running ? 'Feche o jogo antes.' : inst.bundledModFile ? `Copia para ${target.modsDirectory}` : 'O mod não veio neste pacote.',
        onclick: () => installCyberpunk(card, target, cp),
      }));
    }

    buttons.push(h('button', {
      type: 'button',
      class: `btn small${cp.files === 'complete' ? ' primary' : ''}`,
      text: cp.running ? 'Jogo aberto' : busy.has('cyberpunk|launch') ? 'Abrindo…' : 'Abrir o jogo',
      disabled: working || cp.running,
      onclick: () => gameAction('cyberpunk|launch', 'cyberpunk/launch', {}),
    }));
    if (target && installed) {
      buttons.push(h('button', {
        type: 'button',
        class: 'btn small danger',
        text: 'Remover',
        disabled: working || cp.running,
        title: cp.running ? 'Feche o jogo antes.' : target.modsDirectory,
        onclick: () => runInstall(card, target, true),
      }));
    }

    out.push(h('div', { class: 'row gap' }, buttons));
    if (!inst.bundledModFile && cp.gameSupported) {
      out.push(h('div', { class: 'field-hint', text: 'As DLLs do Cyberpunk não vieram neste pacote: compile-as (games/cyberpunk) ou use o ModBridge.exe publicado.' }));
    }

    return out;
  };

  /** Selo e frase na mesma linha de texto. */
  const badgeLine = (level, badge, text, title) => h('div', { class: 'muted small', title },
    badge ? h('span', { class: `badge ${level}`, text: badge }) : null, badge ? ' ' : null, text);

  /** A última abertura: ligou, não ligou e por quê. */
  const startLines = (cp) => {
    if (cp.notLoaded) return [badgeLine('warn', 'Não ligou', 'O jogo está aberto, mas o ModBridge não entrou nele. Feche o jogo e veja se outro mod atrapalha.')];
    const s = cp.lastStart;
    if (!s) return [h('div', { class: 'muted small', text: cp.running ? 'Esperando o ModBridge ligar…' : 'Abra o jogo para conferir se o ModBridge liga.' })];
    const when = new Date(s.atMs).toLocaleString('pt-BR', { dateStyle: 'short', timeStyle: 'short' });
    const vrFailed = s.on && cp.vrEnabled && s.vrOn === false;
    const good = s.on && !s.reason && !vrFailed;
    const label = !s.on ? 'Não ligou' : vrFailed ? 'Ligou sem o VR' : s.reason ? 'Ligou com falha' : s.vrOn && cp.vrEnabled ? 'Ligou em VR' : 'Ligou';
    const why = s.reason || (vrFailed ? s.vrReason : s.on ? '' : 'O log não diz o motivo.');
    return [badgeLine(good ? 'ok' : 'warn', label, `${cp.running ? 'Jogo aberto.' : `Última vez: ${when}.`} ${why || ''}`, s.logFile)];
  };

  const installCyberpunk = async (card, target, cp) => {
    if (cp.files === 'none') {
      const mode = await chooseCyberpunkMode(cp);
      if (mode === null) return;
      if (!(await gameAction('cyberpunk|vr', 'cyberpunk/setVr', { enabled: mode }, true))) return;
    }

    await runInstall(card, target, false);
  };

  const pickCyberpunk = async () => {
    const directory = await rpc.request('dialog/pickFolder', { title: 'Pasta do Cyberpunk 2077' });
    if (directory) await gameAction('cyberpunk|dir', 'cyberpunk/setDirectory', { directory });
  };

  /** Pedido curto de um cartão, com aviso no fim. Devolve se deu certo. */
  const gameAction = async (key, method, params, quiet = false) => {
    busy.add(key);
    render();
    let ok = false;
    try {
      const result = await rpc.request(method, params);
      ok = result.success;
      if (!ok || !quiet) dialogs.toast(result.message, ok ? 'success' : 'error', 6000);
    } catch (error) {
      dialogs.toast(errorMessage(error), 'error', 8000);
    } finally {
      busy.delete(key);
      await load(false);
    }

    return ok;
  };

  // ---------------------------------------------------------------- controle virtual

  const gamepadCard = () => {
    const g = gamepad;
    const installing = gamepadBusy || !!(state.runtime && state.runtime.gamepadInstalling);
    let badge;
    let text;
    if (!g) {
      badge = h('span', { class: 'badge', text: 'Verificando…' });
      text = 'Perguntando ao bridge…';
    } else if (!g.bridgeReachable) {
      badge = h('span', { class: 'badge warn', text: 'Desconhecido' });
      text = g.error || 'O bridge não respondeu; o status do driver aparece quando ele estiver no ar.';
    } else if (g.gamepad) {
      badge = h('span', { class: 'badge ok', text: 'Disponível' });
      text = `ViGEmBus instalado${g.driverVersion ? ` (versão ${g.driverVersion})` : ''}: o controle de Xbox 360 virtual está pronto.`;
    } else {
      badge = h('span', { class: 'badge warn', text: 'Indisponível' });
      text = g.reason || 'O driver ViGEmBus não está instalado.';
    }

    const children = [
      h('div', { class: 'game-head' },
        h('span', { class: 'game-icon', html: icons.gamepad }),
        h('span', { class: 'game-name', text: 'Controle virtual' }),
        badge),
      h('p', { class: 'game-message', text }),
    ];

    if (g && g.bridgeReachable) {
      children.push(h('div', { class: 'muted small', text: `Teclado e mouse virtuais: ${g.keyboard && g.mouse ? 'disponíveis' : 'indisponíveis'} (não dependem do ViGEmBus).` }));
    }

    if (!g || !g.gamepad) {
      children.push(h('div', { class: 'row gap' },
        h('button', {
          type: 'button',
          class: 'btn small primary',
          text: installing ? 'Instalando… (aceite o aviso do Windows)' : 'Instalar driver…',
          disabled: installing || (g && g.cliAvailable === false),
          onclick: () => installGamepad(),
        })));
      if (g && g.cliAvailable === false) {
        children.push(h('div', { class: 'field-hint', text: 'O modbridge.exe (que instala o driver) não foi encontrado: use o ModBridge.exe publicado ou compile o bridge (cargo build).' }));
      }
    }

    children.push(h('div', { class: 'field-hint', text: 'Só os scripts que usam o controle virtual (input.gamepad) precisam do ViGEmBus.' }));
    return h('div', { class: 'game-card gamepad' }, children);
  };

  const installGamepad = async () => {
    if (!(await confirmGamepadInstall())) return;
    gamepadBusy = true;
    render();
    try {
      const result = await rpc.request('gamepad/install');
      dialogs.toast(result.message, result.success ? 'success' : 'error', 8000);
    } catch (error) {
      dialogs.toast(errorMessage(error), 'error', 8000);
    } finally {
      gamepadBusy = false;
      await loadGamepad();
    }
  };

  // ---------------------------------------------------------------- diálogo

  const offGames = on('games', () => render());
  const offRuntime = on('runtime', () => render());
  render();
  load(false);
  loadGamepad();
  const timer = setInterval(poll, 5000);

  try {
    await dialogs.modal({
      title: 'Jogos e mods',
      body: root,
      width: 900,
      className: 'modal-large',
      buttons: [
        {
          label: 'Procurar de novo',
          validate: async () => {
            await Promise.all([load(true), loadGamepad()]);
            return false; // fica aberto
          },
        },
        { label: 'Fechar', value: null, primary: true },
      ],
    });
  } finally {
    clearInterval(timer);
    offGames();
    offRuntime();
    dialogOpen = false;
  }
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

function openXrText(cp) {
  return !cp.openXr ? 'Nenhum programa de VR ativo no Windows. Abra o do seu headset e defina-o como runtime OpenXR; até lá, o jogo abre no monitor.'
    : cp.openXrExists ? `O VR vai usar o ${cp.openXr} (runtime OpenXR ativo).`
    : `O programa de VR ativo (${cp.openXr}) não está mais no computador. Defina outro como runtime OpenXR.`;
}

/** "VR" ou "monitor" antes de instalar. Devolve true (VR), false (monitor) ou null (cancelado). */
async function chooseCyberpunkMode(cp) {
  let vr = !!cp.vrEnabled;
  const option = (value, title, text) => h('label', { class: 'row gap game-mode' },
    h('input', { type: 'radio', name: 'cyberpunk-install-mode', checked: vr === value, onchange: () => { vr = value; } }),
    h('span', {}, h('strong', { text: title }), h('span', { class: 'muted small', text })));
  const ok = await dialogs.modal({
    title: 'Instalar no Cyberpunk 2077',
    body: h('div', { class: 'consent' },
      h('p', { class: 'modal-message', text: 'Como você vai jogar? Dá para trocar depois, sem reinstalar.' }),
      option(false, 'Monitor', 'Imagem, teclado, mouse e controle como sempre. No jogo, F8 + T liga a tela virtual e F8 + V o VR.'),
      option(true, 'VR', openXrText(cp)),
      h('p', { class: 'field-hint', text: `Duas DLLs vão para ${cp.gameDirectory}\\bin\\x64. Nenhum arquivo do jogo é trocado.` })),
    width: 520,
    cancelValue: false,
    buttons: [{ label: 'Instalar', value: true, primary: true }, { label: 'Cancelar', value: false }],
  });
  return ok ? vr : null;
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
