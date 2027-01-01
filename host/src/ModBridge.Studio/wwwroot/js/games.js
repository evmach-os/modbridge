// Tela Jogar: escolher o jogo, conferir o que falta e abrir com um botão só (instala ou atualiza o mod antes, se precisar).
// Também o consentimento do SKSE64 e do ViGEmBus (controle virtual), pedidos antes de instalar.

import * as rpc from './rpc.js';
import { state, on, emit } from './state.js';
import { h, clear, errorMessage, formatTime, basename, samePath, storageGet, storageSet } from './util.js';
import * as dialogs from './dialogs.js';
import { setRow, toggleRow, select, tabs, checkLine, section, shape, keyName, keyPicker } from './ui.js';
import { logDetailRow } from './log-detail.js';
import { gameArt } from './game-art.js';
import { go } from './pages.js';
import { openMod, modPicker } from './mods-page.js';
import { connectorOf, connectorNote, connectorDetails, loadConnectors, onConnectors, prepareBody, unknownGames } from './connectors.js';
import { connectorState, mustPrepare } from './connector-rules.js';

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
const FAVORITES_KEY = 'mb.favoriteGames';
const TABS = [['config', 'Configurações'], ['mods', 'Mods'], ['amigos', 'Amigos'], ['checks', 'Verificações'], ['log', 'Registro']];
let playPage = null;

/** O estado do jogo em poucas palavras: [texto, tipo]. */
export function shortState(card) {
  const s = card.status;
  const inst = card.install;
  if (s && s.state === 'scriptsRunning') return ['Mod ligado', 'ok'];
  if (s && s.connected) return ['Conectado', 'ok'];
  if (!inst) return ['', ''];
  if (inst.state === 'needsModBridge') return ['Atualize o ModBridge', 'warn'];
  const con = connectorState(connectorOf(card.gameId), inst);
  if (con) return { preparing: ['Preparando…', ''], prepare: ['Preparar', ''], missing: ['Sem mod para baixar', ''], update: ['Atualizar o mod', 'warn'] }[con];
  if (inst.state === 'notRequired') return ['Sem instalação', 'ok'];
  if (inst.state === 'notDetected') return ['Não encontrado', ''];
  if (card.skse && card.skse.gameDirectory && card.skse.skse !== 'installed') return ['Falta o SKSE', 'warn'];
  if (card.dllGame && card.dllGame.files === 'incomplete') return ['Mod incompleto', 'warn'];
  if (inst.state === 'installed') return ['Pronto', 'ok'];
  if (inst.state === 'outdated') return ['Atualizar o mod', 'warn'];
  if (inst.state === 'unsupportedVersion') return ['Versão não suportada', 'warn'];
  return ['Instalar o mod', ''];
}

/** O jogo está neste computador (ou conectado agora)? */
export const isHere = (card) => !!((card.status && card.status.connected) || !(card.install && ['notDetected', 'needsModBridge', 'notSupportedYet'].includes(card.install.state)));

/** Tela Jogar: os jogos à esquerda; à direita, as partes do escolhido e um botão só, que resolve o que faltar e abre o jogo. */
export async function openPlayPage(page) {
  const list = h('div', { class: 'play-list', attrs: { role: 'group', 'aria-label': 'Jogos' } });
  const detail = h('div', { class: 'play-detail' });
  const root = h('div', { class: 'play' });
  let find = '';
  let filter = 0;
  let part = 'config';
  let findOption = '';
  let favorites = storageGet(FAVORITES_KEY, []) || [];
  const findGame = h('input', { type: 'text', class: 'input', placeholder: 'Procurar', attrs: { 'aria-label': 'Procurar jogo' }, oninput: () => { find = findGame.value.trim().toLowerCase(); renderList(); } });
  const optionInput = h('input', { type: 'text', class: 'input play-find', placeholder: 'Procurar opção deste jogo', dataset: { focus: 'find-option' }, attrs: { 'aria-label': 'Procurar opção' }, oninput: () => { findOption = optionInput.value.trim().toLowerCase(); applyFind(); } });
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

    // Os favoritos vêm antes, depois os que estão neste computador; em cada parte, por nome.
    const fav = (c) => favorites.includes(c.gameId);
    return [...all, ...unknownGames(all.map((c) => c.gameId))].filter((c) => !(c.install && c.install.state === 'notSupportedYet'))
      .sort((a, b) => fav(b) - fav(a) || isHere(b) - isHere(a) || a.displayName.localeCompare(b.displayName, 'pt-BR'));
  };

  const FILTERS = [['Todos os jogos', () => true], ['Só os prontos', (c) => shortState(c)[1] === 'ok'], ['Com amigos', (c) => c.coop], ['Com VR', (c) => !!(c.dllGame && c.dllGame.vr)], ['Favoritos', (c) => favorites.includes(c.gameId)]];
  const filterName = h('div', { class: 'play-filter-name', attrs: { 'aria-live': 'polite' } });

  const choose = (id) => {
    selected = id;
    storageSet(SELECTED_KEY, selected);
    findOption = '';
    optionInput.value = '';
    render();
    detail.querySelector('.play-scroll')?.scrollTo(0, 0);
    void loadHeadset();
  };

  const renderList = () => {
    const all = cards();
    if (!all.some((c) => c.gameId === selected)) {
      const best = all.find((c) => c.status && c.status.connected) || all.find((c) => c.install && ['installed', 'outdated'].includes(c.install.state)) || all[0];
      if (best) selected = best.gameId;
    }

    clear(list);
    filterName.textContent = FILTERS[filter][0];
    const shown = all.filter((c) => c.displayName.toLowerCase().includes(find) && FILTERS[filter][1](c));
    if (all.length && !shown.length) list.appendChild(h('p', { class: 'muted small', text: 'Nenhum jogo assim.' }));
    for (const card of shown) {
      const [text, kind] = shortState(card);
      const fav = favorites.includes(card.gameId);
      list.appendChild(h('div', { class: `play-item${card.gameId === selected ? ' on' : ''}` },
        h('button', { type: 'button', class: 'play-pick', dataset: { focus: `game-${card.gameId}` }, attrs: { 'aria-current': card.gameId === selected ? 'true' : null }, onclick: () => choose(card.gameId) },
          h('span', { class: 'play-thumb', html: gameArt(card.art) }),
          h('span', { class: 'play-label' }, h('span', { class: 'play-title', text: card.displayName }), text ? h('span', { class: 'play-state' }, h('i', { class: `dot ${kind}` }), text) : null)),
        h('button', { type: 'button', class: `play-star${fav ? ' on' : ''}`, dataset: { focus: `star-${card.gameId}` }, html: shape('fav'), attrs: { 'aria-pressed': String(fav), 'aria-label': `Favorito: ${card.displayName}` },
          onclick: () => {
            favorites = fav ? favorites.filter((id) => id !== card.gameId) : [...favorites, card.gameId];
            storageSet(FAVORITES_KEY, favorites);
            render();
          } })));
    }

    return all;
  };

  const render = () => {
    const focused = document.activeElement && root.contains(document.activeElement) ? document.activeElement.dataset.focus : null;
    const scrolled = detail.querySelector('.play-scroll')?.scrollTop || 0;
    const all = renderList();
    clear(detail);
    const card = all.find((c) => c.gameId === selected);
    if (loadError) detail.appendChild(h('p', { class: 'error-text play-alone', text: loadError }));
    if (!card) {
      if (!loadError) detail.appendChild(h('p', { class: 'muted play-alone', text: 'Procurando os jogos…' }));
      return;
    }

    const parts = gameParts(card);
    const version = subtitle(card);
    const names = TABS.filter(([id]) => parts.play && (id !== 'amigos' || card.coop) && (id !== 'config' || parts.config));
    const tab = names.some(([id]) => id === part) ? part : (names[0] || ['config'])[0];
    detail.append(...[
      h('div', { class: 'play-art' }, h('div', { html: gameArt(card.art) }), h('div', { class: 'play-name' }, h('h2', { text: card.displayName }), version ? h('span', { text: version }) : null)),
      names.length ? h('nav', { class: 'page-tabs', attrs: { 'aria-label': 'Partes do jogo' } }, names.map(([id, label]) => h('button', {
        type: 'button', text: id === 'mods' ? `Mods (${modsFor(card).length})` : label, dataset: { focus: `tab-${id}` }, attrs: { 'aria-current': id === tab ? 'page' : null }, onclick: () => show(id),
      }))) : null,
      parts.play ? launchBar(card, parts) : null,
      h('div', { class: 'play-scroll' }, h('div', { class: 'play-body' }, parts.top, parts.play ? [stateCard(parts), tabBody(card, parts, tab)] : parts.body)),
    ].filter(Boolean));
    applyFind();
    detail.querySelector('.play-scroll').scrollTop = scrolled;
    if (focused) root.querySelector(`[data-focus="${focused}"]`)?.focus();
  };

  const show = (id) => {
    part = id;
    render();
    detail.querySelector('.play-scroll').scrollTop = 0;
  };

  /** Some com as opções que não têm o texto procurado, e com a parte que ficou vazia. */
  const applyFind = () => {
    for (const fold of detail.querySelectorAll('.play-config > .fold')) {
      const title = fold.querySelector('h2').textContent.toLowerCase();
      const rows = [...fold.querySelectorAll('.set')];
      let left = 0;
      for (const row of rows) {
        row.hidden = !!findOption && !`${title} ${row.textContent.toLowerCase()}`.includes(findOption);
        if (!row.hidden) left += 1;
      }

      fold.hidden = !!findOption && !left;
      if (findOption && left) fold.open = true;
    }
  };

  /** Tudo certo, ou o que falta, com o caminho para resolver. */
  const stateCard = (parts) => {
    const lines = parts.checks.filter(Boolean);
    const bad = lines.filter((line) => line.classList.contains('missing'));
    const name = (line) => line.querySelector('.chk-title').textContent;
    const detailOf = (line) => line.querySelector('.chk-detail').textContent;
    return h('button', { type: 'button', class: 'play-check', dataset: { focus: 'checks' }, onclick: () => show('checks') },
      h('i', { class: `dot ${bad.length ? 'warn' : 'ok'}` }),
      h('span', { class: 'play-check-text' }, h('b', { text: !bad.length ? 'Tudo pronto para jogar' : bad.length === 1 ? `${name(bad[0])}: ${detailOf(bad[0])}` : `${bad.length} pontos para conferir` }),
        h('span', { text: bad.length > 1 ? bad.map(name).join(', ') : bad.length ? parts.hint || '' : `Conferido: ${lines.map(name).map((t) => t.charAt(0).toLowerCase() + t.slice(1)).join(', ')}` })),
      h('span', { class: 'play-check-more', text: 'Ver tudo' }));
  };

  const tabBody = (card, parts, tab) => {
    if (tab === 'config') return [parts.config.length > 1 ? optionInput : null, h('div', { class: 'play-config' }, parts.config), parts.note ? h('p', { class: 'muted small', text: parts.note }) : null];
    if (tab === 'mods') {
      const mod = chosenMod(card);
      return section('Mod ao jogar', modRow(card),
        mod ? setRow('Opções do mod', 'Nome, voz, personagem e memória', button('Ajustar', () => adjust(mod))) : null,
        setRow('Quer outro?', 'Os prontos e os seus', button('Ver todos os mods', () => go('mods'))));
    }

    if (tab === 'amigos') {
      return section('Jogar com amigos', setRow('Sala', 'Cada pessoa com o próprio jogo, no monitor ou em VR, pela internet ou na mesma rede', [
        button('Abrir uma sala', () => go('amigos'), { primary: true }), button('Entrar com um convite', () => go('amigos'))]));
    }

    if (tab === 'checks') return [section('Verificação do ambiente', parts.checks), parts.version ? section('Versão do mod', parts.version) : null, parts.care ? section('Pasta e manutenção', parts.care) : null, gamepadPart()];
    return [section('Última abertura', lastStart(card)), section('Investigar um problema', logDetailRow()), section('Desempenho', setRow('Medir', 'Quadros por segundo, tempo de resposta e o que cada parte gasta', button('Ver em Desempenho', () => go('desempenho'))))];
  };

  /** O que o registro diz da última vez que o jogo abriu com o mod. */
  const lastStart = (card) => {
    const s = card.dllGame && card.dllGame.lastStart;
    const report = setRow('Relatório', 'Junta os registros, sem conversas nem dados pessoais', button('Abrir o Diagnóstico', () => go('diagnostico')));
    if (!s) return [h('p', { class: 'muted', text: 'Ainda não há registro de uma abertura com o mod.' }), report];
    const failed = startLine(card.dllGame);
    const when = new Date(s.atMs).toLocaleString('pt-BR', { dateStyle: 'short', timeStyle: 'short' });
    return [failed || checkLine(true, when, `O ModBridge ligou${s.vrOn ? ', e a imagem chegou ao headset' : ''}`),
      s.logFile ? setRow('Registro completo', 'Do mod e da entrada no jogo', button('Abrir a pasta', () => rpc.request('app/revealInExplorer', { path: s.logFile }))) : null, report];
  };

  const modsFor = (card) => mods.filter((m) => !m.games.length || m.games.includes(card.gameId));
  /** O mod que liga neste jogo, ou nulo. */
  const chosenMod = (card) => {
    const rt = state.runtime || {};
    const chosen = (rt.gameMods || {})[card.gameId];
    const directory = chosen === undefined ? rt.activeProject || '' : chosen;
    return directory ? mods.find((m) => samePath(m.directory, directory)) || { name: basename(directory), directory } : null;
  };
  const adjust = async (mod) => {
    if (await openMod(mod.directory)) go('opcoes');
  };

  const subtitle = (card) => {
    const version = card.dllGame ? card.dllGame.gameVersion : card.skse ? card.skse.gameVersion : ((card.install && card.install.targets) || []).length === 1 ? card.install.targets[0].displayName : '';
    return version ? (/^\d/.test(version) ? `Versão ${version}` : version) : '';
  };

  // ---------------------------------------------------------------- leitura

  const load = async (refresh) => {
    try {
      const [games, known] = await Promise.all([rpc.request(refresh ? 'games/refresh' : 'games/status'), rpc.request('mods/list'), loadConnectors()]);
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
      fresh = await rpc.request('vr/headset');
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

  /**
   * As partes do jogo na tela: `play` (o botão), `checks` (o que foi conferido), `config` (as opções, em grupos), `care` (pasta e manutenção),
   * `version` (a do mod) e `mode` (monitor ou VR). Sem `play`, o jogo ainda não dá para abrir por aqui, e `body` diz por quê.
   */
  const gameParts = (card) => {
    const inst = card.install;
    if (!inst) return { body: h('p', { class: 'muted', text: 'Este jogo conectou direto: não há nada para instalar aqui.' }) };
    if (inst.state === 'notDetected' && !(card.dllGame || (card.status && card.status.connected))) {
      return { body: [
        h('p', { text: inst.message || 'O jogo não foi encontrado neste computador.' }),
        h('div', { class: 'acts' }, button('Procurar de novo', () => load(true), { primary: true }),
          inst.helpUrl ? button('Como instalar', () => openLink(inst.helpUrl)) : null),
      ] };
    }

    if (inst.state === 'needsModBridge') return { body: h('p', { text: inst.message }) };
    const con = connectorOf(card.gameId);
    const open = isRunning(card);
    const again = () => load(false);
    if (mustPrepare(con, inst)) return { body: prepareBody(con, inst, again, open) };
    const parts = card.dllGame ? dllGameParts(card, card.dllGame, inst)
      : card.skse ? skseParts(card, card.skse, inst) : inst.state === 'notRequired' ? noModParts(card, inst) : modParts(card, inst);
    return { ...parts, top: connectorNote(con, inst, again, open), version: connectorDetails(con, again, open) };
  };

  const isRunning = (card) => !!((card.status && card.status.connected) || (card.dllGame && card.dllGame.running));

  const connection = (card) => {
    const s = card.status;
    return s && s.connected ? checkLine(true, 'Jogo', `aberto e conectado${s.connectedSinceMs ? ` desde ${formatTime(s.connectedSinceMs).slice(0, 5)}` : ''}`) : null;
  };

  /** Qual mod liga neste jogo. */
  const modRow = (card) => {
    const picker = modPicker(card.gameId, mods, 'Mod ao jogar', render);
    picker.dataset.focus = 'mod';
    return setRow('Mod ao jogar', modsFor(card).length ? 'Liga sozinho quando o jogo abre'
      : h('span', null, 'Nenhum mod para este jogo ainda. ', h('button', { type: 'button', class: 'link-btn inline', text: 'Ver os prontos', onclick: () => go('prontos') })), picker);
  };

  /** O botão de jogar, o que mais dá para fazer com ele, o mod do jogo e onde se joga. */
  const launchBar = (card, parts) => {
    const mod = chosenMod(card);
    const menu = h('button', { type: 'button', class: 'btn primary play-more', html: shape('down1'), attrs: { 'aria-label': 'Mais jeitos de abrir', 'aria-haspopup': 'menu' }, onclick: () => {
      const rect = menu.parentElement.getBoundingClientRect();
      dialogs.showContextMenu(rect.left, rect.bottom + 6, [
        { label: 'Criar atalho com estas escolhas', disabled: working(), onClick: () => act('shortcut', 'games/shortcut', { gameId: card.gameId }) },
        card.coop ? { label: 'Jogar com amigos', onClick: () => go('amigos') } : null,
        parts.again ? { label: 'Ligar o VR de novo', disabled: working(), onClick: parts.again } : null,
        { label: 'Medir o desempenho', onClick: () => go('desempenho') },
        mod ? { label: 'Ajustar o mod', onClick: () => adjust(mod) } : null,
      ].filter(Boolean));
    } });
    const { text, run, disabled } = parts.play;
    return h('div', { class: 'play-launch' },
      h('div', { class: 'play-split' }, h('button', { type: 'button', class: 'btn primary play-go', dataset: { focus: 'play' }, disabled: !!disabled, onclick: run }, h('span', { class: 'btn-icon', html: shape('play') }), h('span', { text })), menu),
      h('span', { class: 'play-mod', text: mod ? `Mod: ${mod.name}` : 'Sem mod de história' }), parts.mode || null);
  };

  const openLink = (url) => rpc.request('app/openExternal', { url }).catch(() => {});

  const removeMod = async (card, target) => {
    const note = card.removing ? ` ${card.removing}` : '';
    const ok = await dialogs.confirmDialog({
      title: 'Remover o mod', message: `Remover o mod do ModBridge de "${target.displayName}"? Sai só o que o ModBridge instalou.${note}`, okLabel: 'Remover', danger: true,
    });
    if (ok) await act('install', 'games/uninstall', { gameId: card.gameId, targetId: target.id });
  };

  const install = (card, target, quiet) => act('install', 'games/install', { gameId: card.gameId, targetId: target.id }, quiet);
  const folder = (path) => h('p', { class: 'muted small mono play-path', text: path });
  const missingPackage = (inst) => (inst.bundledModFile ? null : h('p', { class: 'muted small', text: 'Para reparar ou instalar de novo, o mod precisa ser baixado antes.' }));

  // ---------------------------------------------------------------- jogos com mod comum

  const isOutdated = (inst, target) => !!(target.installedModFile && inst.bundledVersion && target.installedModVersion && compareVersions(target.installedModVersion, inst.bundledVersion) < 0);

  const modParts = (card, inst) => {
    const targets = inst.targets || [];
    const outdated = targets.filter((t) => isOutdated(inst, t));
    const without = targets.filter((t) => !t.installedModFile);
    const installedSome = targets.some((t) => t.installedModFile);
    const loaderMissing = inst.state === 'loaderMissing';
    const lines = [connection(card)];
    if (loaderMissing) lines.push(checkLine(false, 'Carregador de mods', 'falta instalar'));
    else if (targets.length) lines.push(checkLine(true, 'Carregador de mods', targets.length === 1 && targets[0].loaderVersion ? targets[0].loaderVersion : 'instalado'));
    lines.push(checkLine(installedSome && !outdated.length, 'Mod do jogo', outdated.length ? 'há uma versão nova' : installedSome ? 'atualizado' : 'não instalado'));

    let play;
    if (loaderMissing) play = { text: 'Baixar o carregador de mods', run: () => openLink(inst.helpUrl), disabled: !inst.helpUrl };
    else if (outdated.length) {
      play = { text: busy.has('install') ? 'Atualizando…' : 'Atualizar e jogar', disabled: working() || !inst.bundledModFile, run: async () => {
        for (const t of outdated) if (!(await install(card, t, true))) return;
        await launch(card);
      } };
    } else if (!installedSome && without.length === 1) {
      play = { text: busy.has('install') ? 'Instalando…' : 'Instalar e jogar', disabled: working() || !inst.bundledModFile, run: async () => {
        if (await install(card, without[0], true)) await launch(card);
      } };
    } else if (!installedSome && without.length) play = { text: 'Escolha onde instalar', disabled: true };
    else play = { text: busy.has('launch') ? 'Abrindo…' : 'Jogar', run: () => launch(card), disabled: working() || !!(card.status && card.status.connected) };

    const rows = targets.map((t) => setRow(t.displayName, [t.modsDirectory, t.installedModVersion ? `mod ${t.installedModVersion}` : 'sem o mod'].join(', '), [
      !t.installedModFile || isOutdated(inst, t) ? button(t.installedModFile ? 'Atualizar' : 'Instalar', () => install(card, t), { disabled: working() || !inst.bundledModFile }) : button('Reparar', () => install(card, t), { disabled: working() || !inst.bundledModFile }),
      t.installedModFile ? button('Remover', () => removeMod(card, t), { danger: true, disabled: working() }) : null,
    ]));
    return {
      play, checks: lines, hint: installedSome ? '' : inst.message || '',
      config: [section('Onde instalar', rows, missingPackage(inst))],
      care: h('div', { class: 'acts' }, button('Procurar de novo', () => load(true), { disabled: working() })),
    };
  };

  const launch = (card) => act('launch', 'games/launch', { gameId: card.gameId }, true);

  const noModParts = (card, inst) => ({
    play: { text: busy.has('launch') ? 'Abrindo…' : 'Jogar', run: () => launch(card), disabled: working() },
    checks: [connection(card), checkLine(true, 'Mod do jogo', 'não precisa')],
    config: inst.message ? [section('Antes de jogar', h('p', { text: inst.message }))] : null,
  });

  // ---------------------------------------------------------------- jogos do SKSE

  const skseParts = (card, sk, inst) => {
    const target = (inst.targets || [])[0];
    const skse = sk.skse === 'installed';
    const installed = !!(target && target.installedModFile);
    const outdated = !!(target && isOutdated(inst, target));
    const running = !!(card.status && card.status.connected);
    const text = !skse ? 'Instalar tudo e jogar' : !installed ? 'Instalar e jogar' : outdated ? 'Atualizar e jogar' : 'Jogar';
    const play = async () => {
      if (!skse) {
        const choice = await confirmSkseInstall(sk, card.displayName);
        if (!choice || !(await act('install', 'skse/install', { gameId: card.gameId, ...choice }, true))) return;
      }

      if (!installed || outdated) {
        const fresh = (data.games.find((g) => g.gameId === card.gameId) || card).install.targets[0] || target;
        if (!fresh || !(await install(card, fresh, true))) return;
      }

      await act('launch', 'games/launch', { gameId: card.gameId }, true);
    };
    return {
      play: { text: working() ? 'Aguarde…' : running ? 'Jogo aberto' : text, run: play, disabled: working() || running || !sk.gameSupported || !target || (!installed && !inst.bundledModFile) },
      checks: [
        connection(card),
        sk.gameSupported ? null : checkLine(false, 'Versão do jogo', `${sk.gameVersion || 'desconhecida'}; o mod precisa da ${sk.supportedGameVersion}`),
        checkLine(skse, 'SKSE', skse ? sk.skseVersion || 'instalado' : sk.skse === 'otherRuntime' ? 'é de outra versão do jogo' : 'não instalado'),
        checkLine(installed && !outdated, 'Mod do jogo', outdated ? 'há uma versão nova' : installed ? 'atualizado' : 'não instalado'),
        sk.remoteSession && !sk.allowRemoteDesktop ? checkLine(false, 'Área de Trabalho Remota', 'o jogo recusa abrir assim; libere em Configurações') : null,
      ],
      config: [section('Janela',
        sk.gameSupported ? toggleRow('Não pausar ao trocar de janela', 'Recomendado para usar com o ModBridge', !!sk.alwaysActive, (enabled) => act('ini', 'skse/setAlwaysActive', { gameId: card.gameId, enabled }), { disabled: working() }) : null,
        toggleRow('Permitir pela Área de Trabalho Remota', 'Para jogar de outro computador ou celular', !!sk.allowRemoteDesktop, (enabled) => act('rdp', 'skse/setAllowRemoteDesktop', { gameId: card.gameId, enabled }), { disabled: working() }))],
      note: 'Abra sempre por aqui: pelo botão da Steam, o ModBridge não carrega.',
      care: [
        missingPackage(inst),
        folder(sk.gameDirectory || ''),
        h('div', { class: 'acts' },
          target ? button('Reparar o mod', () => install(card, target), { disabled: working() || running || !inst.bundledModFile }) : null,
          button('Página do SKSE', () => openLink(inst.helpUrl || sk.skseNexusUrl)),
          installed ? button('Remover o mod', () => removeMod(card, target), { danger: true, disabled: working() || running }) : null),
      ],
    };
  };

  const DLSS_MODES = [['dlaa', 'DLAA, o mais nítido'], ['quality', 'Qualidade'], ['balanced', 'Equilibrado'], ['performance', 'Desempenho'], ['ultra', 'Ultradesempenho']];
  const SHARPNESS = [0, 15, 30, 45, 60, 80, 100];
  const nearest = (all, value) => all.reduce((best, v) => (Math.abs(v - value) < Math.abs(best - value) ? v : best));
  const sharpnessRow = (now, none, hint, change) => setRow('Nitidez', hint, select({
    options: SHARPNESS.map((v) => [String(v), v ? `${v}%` : none]), value: String(nearest(SHARPNESS, Math.round(now * 100))), label: 'Nitidez',
    onChange: (value) => change(Number(value) / 100),
  }));
  // O jogo tem a dele, que soma com a nossa. Com o DLSS do jogo, só a dele vale.
  const ownSharpness = (own, now, change) => (own
    ? sharpnessRow(now, 'Só a do menu do jogo', 'Realça os detalhes depois do DLSS do ModBridge. O jogo tem a dele no menu de vídeo; use uma das duas', change)
    : setRow('Nitidez', 'Com o DLSS do jogo, ela fica no menu de vídeo dele', h('span', { class: 'muted small', text: 'No menu do jogo' })));

  // ---------------------------------------------------------------- VR, igual em todos os jogos que têm

  /** O VR do cartão, ou nulo se o jogo não tem. */
  const vrOf = (card) => (card.dllGame && card.dllGame.vr ? { ...card.dllGame.vr, running: card.dllGame.running } : null);

  const vrProgramReady = (vr) => !!(vr.openXr && vr.openXrExists);
  const waitsHeadset = (vr) => vr.enabled && vrProgramReady(vr) && !vr.running && headset.state === 'missing';

  const playMode = (vr, set) => h('div', { class: 'play-mode' }, h('span', { class: 'play-mode-label', text: 'Jogar em' }),
    tabs({ options: [['monitor', 'Monitor'], ['vr', vr.inProgress ? 'VR (em desenvolvimento)' : 'VR']], value: vr.enabled ? 'vr' : 'monitor', label: 'Jogar em', onChange: (id) => set(id === 'vr') }));

  const vrLines = (vr) => (!vr.enabled ? [] : [
    vr.inProgress ? checkLine(false, 'VR em desenvolvimento', 'partes do jogo ainda podem falhar no headset. Para jogar sem isso, escolha Monitor') : null,
    checkLine(vrProgramReady(vr), 'Programa de VR', vrProgramReady(vr) ? vr.openXr : vr.openXr ? `${vr.openXr} não está mais no computador` : 'nenhum ligado; abra o do seu headset'),
    vrProgramReady(vr) && headset.state !== 'unknown' ? checkLine(headset.state === 'connected', 'Headset', headset.state === 'connected' ? headset.name || 'conectado' : `não conectado; entre no ${vr.openXr} por ele`) : null,
  ]);

  const vrHelp = () => section('Atalhos no headset', setRow('Abrir o painel', 'Segure Menu e aperte o analógico esquerdo'), setRow('Sair do VR', 'Segure os dois por 2 segundos'));

  /** Como se joga em VR. `offer`: o que a placa aceita e o que já foi baixado. `oneEye`: aceita desenhar um olho e refazer o outro. */
  const vrParts = (v, setPlay, { offer, oneEye }) => [
    section('Imagem', !oneEye ? null : setRow('Imagem em VR', 'Qualidade: o jogo desenha os dois olhos. Desempenho: desenha um e o outro é refeito, com mais quadros por segundo', select({
      options: [['quality', 'Qualidade'], ['performance', 'Desempenho']], value: v.performance ? 'performance' : 'quality', label: 'Imagem em VR',
      onChange: (value) => setPlay({ performance: value === 'performance' }),
    })),
    offer.own ? ownDlssRows({ ...v, ownDlss: v.ownDlss !== false }, 'Vale só em VR; ao sair, volta o do menu do jogo', setPlay, offer)
      : modDlssRows({ ...v, ownDlss: v.ownDlss !== false }, '', 0, setPlay, offer)),
    section('Fluidez', setRow('Quadros gerados', FRAME_HINTS[vrMaker(v.frames, offer)], select({
      options: [['off', 'Desligados'], ['1:1', 'Reprojeção, 1 para cada 1 do jogo'], ['2:3', 'Reprojeção, 2 para cada 3'], ['1:2', 'Reprojeção, 1 para cada 2'], ['1:3', 'Reprojeção, 1 para cada 3'], ['auto', 'Reprojeção automática'], offer.nvidia ? ['nvidia', 'NVIDIA, 1 para cada 1'] : null].filter(Boolean),
      value: v.frames === 'nvidia' && !offer.nvidia ? '1:1' : v.frames || 'off', label: 'Quadros gerados', onChange: (value) => setPlay({ frames: value }),
    })), offer.getNvidia,
    setRow('Baixa latência', 'Os comandos aparecem mais cedo na tela', select({
      options: [['on', 'Do ModBridge'], ['boost', 'Do ModBridge, com Boost'], ['off', 'Desligada'], offer.own ? ['game', 'Do jogo (Reflex)'] : null].filter(Boolean), value: v.latency || 'on', label: 'Baixa latência',
      onChange: (value) => setPlay({ latency: value }),
    })), offer.card),
    section('Movimento e corpo', [setRow('Direção ao andar', 'O que vale como "em frente" no analógico', select({
      options: [['head', 'Você olha'], ['hand', 'A mão aponta']], value: v.walkByHand ? 'hand' : 'head', label: 'Direção ao andar',
      onChange: (value) => setPlay({ walkByHand: value === 'hand' }),
    })),
    toggleRow('Mostrar equipamentos no corpo', 'Armas, faca, granadas e munição à vista. Desligado, nada aparece, e a mão pega tudo nos mesmos lugares, guiada pela vibração', v.bodyItems === true, (value) => setPlay({ bodyItems: value }), { disabled: working() }),
    toggleRow('Acompanhar seu corpo', 'Usa o tronco, os cotovelos e as pernas vistos pelo headset ou por rastreadores. O que faltar, o ModBridge calcula', v.followBody !== false, (value) => setPlay({ followBody: value }), { disabled: working() })]),
    section('Mãos e armas', [setRow('Recarga das armas', 'Manual: cada arma pelos passos dela, como tirar o carregador, encaixar outro e puxar o ferrolho. Gesto simples: pegue a munição no corpo e leve à arma', select({
      options: [['manual', 'Manual'], ['simple', 'Gesto simples']], value: v.manualReload === false ? 'simple' : 'manual', label: 'Recarga das armas',
      onChange: (value) => setPlay({ manualReload: value === 'manual' }),
    })),
    setRow('Segurar a arma', 'Enquanto aperto: ao soltar o botão lateral, a arma volta para o lugar dela no corpo. Até eu guardar: um aperto pega, e ela fica na mão até você levar ao lugar dela. Nos dois, a arma nunca cai, e a mão de apoio solta à vontade', select({
      options: [['grip', 'Enquanto aperto'], ['keep', 'Até eu guardar']], value: v.keepWeapon ? 'keep' : 'grip', label: 'Segurar a arma',
      onChange: (value) => setPlay({ keepWeapon: value === 'keep' }),
    }))]),
    section('Painéis em VR', [    setRow('Vida, munição e mapa', 'Na mão sem arma, os itens aceitam o toque do dedo. Holograma: vire a palma para você. Relógio: vire as costas da mão', select({
      options: [['hologram', 'Na mão, em holograma'], ['watch', 'Na mão, como relógio'], ['screen', 'Sempre à vista']], value: !v.hud || v.hud === 'wrist' ? 'hologram' : v.hud, label: 'Vida, munição e mapa',
      onChange: (value) => setPlay({ hud: value }),
    })),
    v.hud === 'watch' || v.hud === 'screen' ? null : setRow('Abrir o painel da palma', 'Com o botão: vire a palma, olhe para ela e segure o botão de cima da mesma mão (Y na esquerda, B na direita); ao soltar, fecha. Só olhar: a mão fica parada perto do rosto por um instante', select({
      options: [['button', 'Segurando o botão'], ['look', 'Só olhar']], value: v.palmByLook ? 'look' : 'button', label: 'Abrir o painel da palma',
      onChange: (value) => setPlay({ palmByLook: value === 'look' }),
    }))]),
  ];

  /** Como o VR começa, nos jogos que têm essas escolhas. */
  const vrStartRows = (start, set) => (!start ? null : [
    toggleRow('Continuar do último save', start.menuOnMonitor ? 'Só com o menu no headset' : 'Cinco segundos para escolher outro', start.continueLast && !start.menuOnMonitor, (value) => set({ continueLast: value }), { disabled: working() || start.menuOnMonitor }),
    setRow('No menu do jogo', 'O 3D entra só dentro da fase', select({
      options: [['headset', 'Tela grande no headset'], ['monitor', 'Só no monitor']], value: start.menuOnMonitor ? 'monitor' : 'headset', label: 'No menu do jogo',
      onChange: (value) => set({ menuOnMonitor: value === 'monitor' }),
    })),
  ]);

  // ---------------------------------------------------------------- a imagem no monitor

  const FRAME_HINTS = { game: 'Deixam o movimento mais fluido, com imagens a mais entre as do jogo', reprojection: 'Responde na hora. Pode deixar um rastro em volta de quem se move',
    xess: 'Deixa pouco rastro. A imagem atrasa um pouco', nvidia: 'Deixa pouco rastro. A imagem atrasa um pouco' };
  const vrMaker = (frames, offer) => (!frames || frames === 'off' ? 'game' : frames === 'nvidia' && offer.nvidia ? 'nvidia' : 'reprojection');

  /** Do texto do conector, só o que este jogo tem de diferente: a placa já foi conferida, e cada gerador diz o que faz. */
  const ownWords = (text) => (text || '').split('. ').filter((t) => !/^Pede uma placa|NVIDIA pede|^A Reprojeção|^Uma imagem a mais/.test(t)).join('. ');
  const both = (...texts) => texts.filter(Boolean).map((t) => t.replace(/\.$/, '')).join('. ');

  /** O DLSS do jogo e o do ModBridge, lado a lado. */
  const ownDlssRows = (image, modeHint, set, offer) => (!offer.rtx ? [] : [
    setRow('DLSS usado', 'Escolha entre o do jogo e o do ModBridge', select({
      options: [['game', 'Do jogo'], ['mod', 'Do ModBridge']], value: image.ownDlss ? 'mod' : 'game', label: 'DLSS usado',
      onChange: (value) => set({ ownDlss: value === 'mod' }),
    })),
    setRow('Modo do DLSS', modeHint, select({
      options: [['game', 'O do menu do jogo'], ...DLSS_MODES], value: image.dlss || 'game', label: 'Modo do DLSS', onChange: (value) => set({ dlss: value }),
    })),
    ownSharpness(Boolean(image.ownDlss), image.sharpness ?? 0, (sharpness) => set({ sharpness })),
  ]);

  /** O do ModBridge, no jogo que não tem. `words`: o que muda neste jogo, dito só com ele ligado. Falta o arquivo: o botão fica no lugar da escolha. */
  const modDlssRows = (image, words, sharp, set, offer) => {
    if (!offer.rtx) return [];
    if (offer.getDlss) return [offer.getDlss];
    const on = image.ownDlss && image.dlss !== 'game';
    return [
      setRow('DLSS', (on && words) || 'Melhora a imagem e o desempenho. O DLAA melhora só a imagem', select({
        options: [['off', 'Desligado'], ...DLSS_MODES], value: on ? image.dlss : 'off', label: 'DLSS',
        onChange: (value) => set(value === 'off' ? { dlss: 'game', ownDlss: false } : { dlss: value, ownDlss: true }),
      })),
      on ? sharpnessRow(image.sharpness ?? sharp, 'Desligada', 'Realça os detalhes depois do DLSS', (sharpness) => set({ sharpness })) : null,
    ];
  };

  /** Em duas partes: a imagem, e o quanto ela é fluida. O que a placa não aceita não aparece, e o que falta baixar tem o botão ali mesmo. */
  const monitorParts = (image, about, set, offer, fill) => {
    const asked = image.frames || 'game';
    const frames = (asked === 'xess' && !offer.xess) || (asked === 'nvidia' && !offer.nvidia) ? 'reprojection' : asked;
    const words = ownWords((image.fill && about.dlssFill) || about.dlss);
    const picture = [...(offer.own ? ownDlssRows(image, words, set, offer) : modDlssRows(image, words, 0.3, set, offer)), fill].filter(Boolean);
    return [
      picture.length ? section('Imagem', picture) : null,
      section('Fluidez', setRow('Quadros gerados', frames === 'game' ? FRAME_HINTS.game : both(FRAME_HINTS[frames], ownWords(about.frames)), select({
        options: [['game', offer.own ? 'Como no menu do jogo' : 'Desligados'], ['reprojection', 'Reprojeção (ModBridge)'], offer.xess ? ['xess', 'XeSS (Intel)'] : null, offer.nvidia ? ['nvidia', 'NVIDIA'] : null].filter(Boolean),
        value: frames, label: 'Quadros gerados', onChange: (value) => set({ frames: value }),
      })), offer.getXess, offer.getNvidia,
      offer.own || about.latency ? setRow('Baixa latência', 'Os comandos aparecem mais cedo na tela', select({
        options: offer.own ? [['game', 'Do jogo (Reflex)'], ['on', 'Do ModBridge'], ['boost', 'Do ModBridge, com Boost'], ['off', 'Desligada']] : [['game', 'Automática'], ['on', 'Ligada'], ['boost', 'Ligada, com Boost'], ['off', 'Desligada']],
        value: image.latency || 'game', label: 'Baixa latência', onChange: (value) => set({ latency: value }),
      })) : null, offer.card),
    ].filter(Boolean);
  };

  // ---------------------------------------------------------------- jogos que entram por DLL

  const dllGameParts = (card, ds, inst) => {
    const about = ds.screen;
    const vr = vrOf(card);
    const inVr = !!(vr && vr.enabled);
    const jogar = !vr ? about.play : waitsHeadset(vr) ? 'Abrir e esperar o headset' : `Jogar ${inVr ? 'em VR' : 'no monitor'}`;
    const pick = async () => {
      const directory = await rpc.request('dialog/pickFolder', { title: `Pasta de ${card.displayName}` });
      if (directory) await act('dir', 'dllGame/setDirectory', { gameId: card.gameId, directory });
    };
    if (!ds.gameDirectory) {
      return { body: [h('p', { text: 'O jogo não foi encontrado na Steam. Escolha a pasta dele.' }),
        h('div', { class: 'acts' }, button('Escolher a pasta do jogo', pick, { primary: true, disabled: working() }), button('Procurar de novo', () => load(true), { disabled: working() }))] };
    }

    const target = (inst.targets || [])[0];
    const complete = ds.files === 'complete';
    const usable = ds.gameSupported && !ds.foreign.length && target;
    const play = async () => {
      if (ds.files === 'none' && ds.asksBeforeInstall) {
        const ok = await dialogs.confirmDialog({ title: `Instalar em ${card.displayName}`, message: ds.notice, okLabel: about.installAndPlay });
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
    const fromMyGames = async () => {
      if (await nvidia({})) return;
      const ok = await dialogs.confirmDialog({ title: 'Não achei nos jogos da Steam', message: 'Se você tem um jogo com DLSS em outra pasta, escolha a pasta dele.', okLabel: 'Escolher a pasta' });
      if (ok) await pickNvidia();
    };
    const download = async (vendor, maker, what, file) => {
      let license;
      try {
        license = await rpc.request('dllGame/vendorLicense', { gameId: card.gameId, vendor, file });
      } catch (error) {
        dialogs.toast(error.message, 'error', 6000);
        return;
      }
      const ok = await dialogs.modal({
        title: `Licença da ${maker}`,
        body: h('div', null,
          h('p', { class: 'modal-message', text: `Os arquivos do ${what} ${license.version} são da ${maker} e vêm direto do endereço dela: ${Math.ceil(license.bytes / 1e6)} MB. Para baixar, leia e aceite a licença.` }),
          h('pre', { class: 'license-text', text: license.text, tabIndex: 0, attrs: { 'aria-label': 'Texto da licença' } })),
        buttons: [{ label: 'Aceito a licença, baixar', value: true, primary: true }, { label: 'Cancelar', value: false }],
        cancelValue: false,
        width: 680,
      });
      if (ok) await act('image', 'dllGame/downloadVendor', { gameId: card.gameId, vendor, file, license: license.sha256 });
    };
    const get = (text, run) => button(text, run, { disabled: working() });
    const gpu = ds.gpu || { dlss: true, frames: true };
    const lacks = (name) => missing.includes(name);
    const offer = {
      own: ds.gameDlss,
      rtx: gpu.dlss,
      xess: !(ds.missingIntel || []).length,
      nvidia: gpu.frames && !lacks('nvngx_dlssg.dll'),
      getDlss: gpu.dlss && lacks('nvngx_dlss.dll') ? setRow('DLSS', 'Melhora a imagem e o desempenho. O arquivo vem direto da NVIDIA', [
        get('Já tenho em outro jogo', fromMyGames), get('Baixar (59 MB)', () => download('nvidia', 'NVIDIA', 'DLSS', 'nvngx_dlss.dll'))]) : null,
      getXess: (ds.missingIntel || []).length ? setRow('XeSS, da Intel', 'Outro jeito de gerar quadros, com menos rastro. O arquivo vem direto da Intel', get('Baixar (24 MB)', () => download('intel', 'Intel', 'XeSS', null))) : null,
      getNvidia: gpu.frames && lacks('nvngx_dlssg.dll') ? setRow('Quadros gerados da NVIDIA', 'Com menos rastro, para a sua placa. O arquivo vem direto da NVIDIA', get('Baixar (8 MB)', () => download('nvidia', 'NVIDIA', 'DLSS', 'nvngx_dlssg.dll'))) : null,
      card: ds.gpu ? h('p', { class: 'muted small', text: `Sua placa: ${ds.gpu.name}. Aqui só aparece o que funciona nela.` }) : null,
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
    const free = (ds.choices || []).filter((c) => !c.group).map(choiceRow);
    const fill = about.fill ? setRow('Tela', 'Sem bordas, o jogo abre na resolução do monitor, e a do Windows não muda. Vale por completo ao abrir o jogo de novo', select({
      options: [['game', 'Como no menu do jogo'], ['fill', 'Cheia, sem bordas']], value: image.fill ? 'fill' : 'game', label: 'Tela',
      onChange: (value) => set({ fill: value === 'fill' }),
    })) : null;
    const start = inVr ? vrStartRows(vr.start, (params) => act('vr', 'dllGame/setVrStart', { gameId: card.gameId, ...params }, true)) : null;
    return {
      play: { text, run: play, disabled: working() || ds.running || (!complete && (!usable || !inst.bundledModFile)) },
      mode: vr ? playMode(vr, (enabled) => act('vr', 'dllGame/setVr', { gameId: card.gameId, enabled }, true)) : null,
      again: inVr && ds.running ? () => act('launch', 'dllGame/enterVr', { gameId: card.gameId }) : null,
      checks: [
        connection(card),
        checkLine(ds.gameSupported, 'Versão do jogo', ds.gameSupported ? ds.gameVersion : `${ds.gameVersion || 'desconhecida'}; o mod precisa da ${ds.supportedGameVersion}`),
        ds.foreign.length ? checkLine(false, 'Outro mod', inst.message) : null,
        checkLine(complete, 'Mod do jogo', { none: 'não instalado', incomplete: 'faltam arquivos', outdated: 'há uma versão nova', complete: 'atualizado' }[ds.files]),
        vr ? vrLines(vr) : null,
        ds.conflicts.map((c) => checkLine(false, c.name, c.text)),
        startLine(ds),
      ].flat(),
      note: ds.files === 'none' ? ds.notice : about.note,
      config: [
        ...(inVr ? vrParts(vr.play, (params) => act('vr', 'dllGame/setVrPlay', { gameId: card.gameId, ...params }, true), { offer, oneEye: vr.oneEye })
          : monitorParts(image, about, set, offer, fill)),
        start ? section('Ao abrir', start) : null,
        free.length || (inVr && fill) ? section('Do jogo', free, inVr ? fill : null) : null,
        ...groups.map((group) => section(group, ds.choices.filter((c) => c.group === group).map(choiceRow))),
        inVr ? vrHelp() : null,
      ].filter(Boolean),
      care: [
        missingPackage(inst),
        setRow('Pasta do jogo', ds.gameDirectory, [button('Trocar a pasta', pick, { disabled: working() }), ds.chosen ? button('Usar a da Steam', () => act('dir', 'dllGame/setDirectory', { gameId: card.gameId }), { disabled: working() }) : null]),
        ds.savesDirectory ? setRow('Saves de jogar com o mod', ds.savesDirectory, button('Abrir a pasta dos saves', () => rpc.request('app/revealInExplorer', { path: ds.savesDirectory }))) : null,
        target && ds.files !== 'none' ? setRow('Mod do jogo', 'Repara o que faltar, sem mexer nas suas escolhas', [
          usable ? button('Reparar o mod', () => install(card, target), { disabled: working() || ds.running || !inst.bundledModFile }) : null,
          button('Remover o mod', () => removeMod(card, target), { danger: true, disabled: working() || ds.running })]) : null,
      ],
    };
  };

  /** A última abertura, só quando algo não ligou. */
  const startLine = (cp) => {
    if (cp.notLoaded) return checkLine(false, 'O mod não ligou', 'O jogo está aberto sem o ModBridge. Feche-o e veja se outro mod atrapalha.');
    const s = cp.lastStart;
    if (!s) return null;
    const vrFailed = s.on && cp.vr && cp.vr.enabled && s.vrOn === false;
    if (s.on && !s.reason && !vrFailed) return null;
    const when = new Date(s.atMs).toLocaleString('pt-BR', { dateStyle: 'short', timeStyle: 'short' });
    return checkLine(false, !s.on ? 'Na última vez o mod não ligou' : vrFailed ? 'Na última vez o VR não ligou' : 'Na última vez houve uma falha', `${when}. ${s.reason || (vrFailed ? s.vrReason : '') || 'O registro não diz o motivo.'}`);
  };

  // ---------------------------------------------------------------- controle virtual e jogos em estudo

  const gamepadPart = () => {
    const g = gamepad;
    const installing = gamepadBusy || !!(state.runtime && state.runtime.gamepadInstalling);
    const text = !g ? 'verificando' : !g.bridgeReachable ? 'sem resposta do ModBridge' : g.gamepad ? `instalado${g.driverVersion ? `, ${g.driverVersion}` : ''}` : 'não instalado';
    return section('Controle virtual', setRow('ViGEmBus', `Só para mods que apertam botões por você. Vale para todos os jogos: ${text}`, g && g.gamepad ? h('span', { class: 'tag ok', text: 'pronto' })
      : button(installing ? 'Instalando…' : 'Instalar', installGamepad, { disabled: installing || !!(g && g.cliAvailable === false) })));
  };

  /** Os jogos que o ModBridge conhece e não achou aqui. */
  const addGame = () => {
    const away = cards().filter((c) => !isHere(c));
    const close = () => document.querySelector('.modal-header .icon-btn')?.click();
    return dialogs.modal({
      title: 'Adicionar jogo', width: 620, cancelValue: false, buttons: [{ label: 'Fechar', value: false }],
      body: h('div', null, h('p', { text: 'Os jogos que o ModBridge conhece. O mod de cada um só é baixado quando você escolhe.' }),
        away.map((c) => setRow(c.displayName, c.install.message || 'Não encontrado neste computador', button('Abrir', () => { close(); choose(c.gameId); }))),
        away.length ? null : h('p', { class: 'muted', text: 'Todos os que ele conhece já estão na lista.' }),
        setRow('Acabou de instalar um?', 'Procura de novo na Steam e nas pastas escolhidas', button('Procurar de novo', () => { close(); load(true); }, { primary: true }))),
    });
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
  root.append(h('div', { class: 'play-side' },
    h('div', { class: 'play-search' }, findGame, h('button', { type: 'button', class: 'btn', html: shape('filter'), title: 'Filtrar os jogos', attrs: { 'aria-label': 'Filtrar os jogos' }, onclick: () => { filter = (filter + 1) % FILTERS.length; renderList(); } })),
    filterName, list), detail);

  const off = [onConnectors(() => { if (page.active && data) render(); }), on('games', render), on('runtime', () => { if (!working()) render(); })];
  render();
  load(false);
  loadGamepad();
  const timer = setInterval(poll, 5000);
  playPage = { select: (id) => { selected = id; render(); } };
  await page.show({ title: 'Jogar', intro: 'Escolha um jogo, ajuste do seu jeito e inicie.', className: 'full',
    actions: h('button', { type: 'button', class: 'btn inverse', onclick: addGame }, h('span', { class: 'btn-icon', html: shape('plus') }), 'Adicionar jogo'), body: root });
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
async function confirmSkseInstall(sk, name) {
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
    h('p', { class: 'modal-message', text: `O SKSE64 é o carregador de mods do ${name}, gratuito, feito por Ian Patterson, Stephen Abel e equipe (skse.silverlock.org). O ModBridge é um plugin do SKSE: sem ele, o mod não carrega.` }),
    h('ul', { class: 'consent-list' },
      h('li', { text: `O ModBridge copia o SKSE ${sk.supportedSkseVersion} (skse64_loader.exe, a DLL da versão do jogo e os scripts em Data\\Scripts) para a pasta do jogo: ${sk.gameDirectory}. Arquivos que já estavam lá são guardados e voltam ao desinstalar.` }),
      h('li', { text: 'Não precisa de permissão de administrador nem muda nada fora da pasta do jogo. O executável do jogo não é alterado: o SKSE só age quando o jogo é aberto pelo skse64_loader.exe.' }),
      h('li', { text: `O binário oficial só está no Nexus (exige conta): baixe ${sk.skseArchiveName} em ${sk.skseNexusUrl}. Sem ele, use o build do código-fonte oficial que vem no ModBridge.` }),
      h('li', { text: 'Para remover: "Remover" no cartão do jogo tira o ModBridge e o SKSE que ele instalou (o SKSE fica se outros mods o usarem).' })),
    h('div', { class: 'field-label', text: 'De onde instalar' }),
    ...radios);

  const ok = await dialogs.modal({
    title: `Instalar o SKSE64 (carregador de mods do ${name})`,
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
