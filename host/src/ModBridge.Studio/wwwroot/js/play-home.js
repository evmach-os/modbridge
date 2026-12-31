// Tela Início do modo Jogar: os jogos deste computador, o que precisa de atenção, os amigos e o mod que liga com o jogo.

import * as rpc from './rpc.js';
import { state, on } from './state.js';
import { h, clear, errorMessage, basename } from './util.js';
import { setRow, section } from './ui.js';
import { gameArt } from './game-art.js';
import { shortState, isHere, selectGame } from './games.js';
import { loadConnectors } from './connectors.js';
import { openMod } from './mods-page.js';
import { go } from './pages.js';

export async function openPlayHomePage(page) {
  const root = h('div', { class: 'home' });
  let games = null;
  let failed = '';
  const button = (text, onclick, extra = '') => h('button', { type: 'button', class: `btn ${extra}`.trim(), text, onclick });
  const open = (card) => {
    selectGame(card.gameId);
    go('jogar');
  };

  const render = () => {
    clear(root);
    if (failed) root.append(h('p', { class: 'error-text', text: failed }));
    else if (!games) root.append(h('p', { class: 'muted', text: 'Procurando os jogos…' }));
    const here = (games || []).filter(isHere).map((card) => ({ card, state: shortState(card) }));
    const order = { ok: 0, '': 1, warn: 2 };
    const shown = [...here].sort((a, b) => order[a.state[1]] - order[b.state[1]]).slice(0, 3);
    const waiting = here.filter((x) => x.state[1] === 'warn');
    const rt = state.runtime || {};
    const active = rt.activeProject;
    if (games) {
      root.append(here.length ? h('div', { class: 'cards' }, shown.map(({ card, state: [text] }, index) => h('div', { class: 'card pictured' },
        h('div', { class: 'card-art', html: gameArt(card.art) }), h('h3', { text: card.displayName }), h('p', { text }),
        h('div', { class: 'card-foot' }, button('Jogar', () => open(card), index ? '' : 'primary')))))
        : h('div', { class: 'acts' }, h('p', { class: 'muted', text: 'Nenhum jogo encontrado neste computador ainda.' }), button('Ver os jogos', () => go('jogar'), 'primary')));
    }

    root.append(...[
      waiting.length ? section('Precisa de você', waiting.map(({ card, state: [text] }) => setRow(card.displayName, text, button('Resolver', () => open(card))))) : null,
      section('Amigos', setRow('Jogar com amigos', 'Abra uma sala ou cole um convite', button('Abrir', () => go('amigos')))),
      section('Mod ligado', active
        ? setRow(rt.activeProjectName || basename(active), 'Liga sozinho quando o jogo conectar', button('Ajustar', async () => { if (await openMod(active)) go('opcoes'); }))
        : setRow('Nenhum', 'Um mod dá companhia, voz ou regras novas ao jogo', button('Ver os prontos', () => go('prontos')))),
    ].filter(Boolean));
  };
  render();
  Promise.all([rpc.request('games/status'), loadConnectors()]).then(([data]) => { games = data.games; }, (error) => { failed = errorMessage(error); }).then(() => { if (page.active) render(); });
  const off = ['runtime', 'games'].map((event) => on(event, render));
  await page.show({ title: 'Início', intro: 'De onde você parou.', body: root });
  off.forEach((stop) => stop());
}
