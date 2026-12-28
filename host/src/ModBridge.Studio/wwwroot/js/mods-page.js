// Tela Mods (modo jogar): os mods da pessoa, o que cada um faz e em que jogo liga. Ajustar abre as Opções dele, sem editor.

import * as rpc from './rpc.js';
import { state, on, emit } from './state.js';
import { h, clear, errorMessage, samePath } from './util.js';
import { gameName } from './game-filter.js';
import * as dialogs from './dialogs.js';
import { go } from './pages.js';

/** Em que jogos este mod liga sozinho (a escolha do jogo ou, sem ela, o projeto ativo). */
export function modGames(mod, runtime, games) {
  const rt = runtime || {};
  return games.filter((id) => {
    const chosen = (rt.gameMods || {})[id];
    return samePath(chosen === undefined ? rt.activeProject || '' : chosen, mod.directory);
  });
}

const GAMES = ['cyberpunk', 'darksouls3', 'minecraft', 'skyrim', 'vrchat'];

export async function openModsPage(page) {
  const grid = h('div', { class: 'cards' });
  let mods = null;

  /** O projeto do mod vira o aberto (as Opções, a Memória e a IA são dele). */
  const open = async (mod, target) => {
    try {
      state.project = await rpc.request('project/open', { directory: mod.directory });
      emit('project', state.project);
      go(target);
    } catch (error) {
      dialogs.toast(errorMessage(error), 'error');
    }
  };

  const card = (mod) => {
    const rt = state.runtime || {};
    const running = rt.agentState === 'running' && samePath(rt.agentProject || '', mod.directory);
    const uses = modGames(mod, rt, GAMES);
    const button = (text, onclick, disabled) => h('button', { type: 'button', class: 'btn', text, disabled, onclick });
    return h('div', { class: 'card' },
      h('h3', { text: mod.name }),
      h('div', { class: 'card-text' },
        mod.description ? h('p', { text: mod.description }) : null,
        h('p', { text: uses.length ? `Liga com: ${uses.map(gameName).join(', ')}` : mod.games.length ? `Para ${mod.games.map(gameName).join(', ')}` : 'Para qualquer jogo' })),
      h('div', { class: 'card-foot' },
        h('span', { class: `tag${running ? ' ok' : ''}`, text: running ? 'ligado agora' : mod.ready ? `pronto ${mod.version}` : 'seu' }),
        h('span', { class: 'acts' }, mod.character ? button('Personagem', () => open(mod, 'personagem')) : null, button('Memória', () => open(mod, 'memoria')), button('Ajustar', () => open(mod, 'opcoes'), !mod.optionCount && !mod.requiresAi))));
  };

  const render = () => {
    clear(grid);
    if (!mods) grid.append(h('p', { class: 'muted', text: 'Procurando os seus mods…' }));
    else if (!mods.length) grid.append(h('p', { class: 'muted', text: 'Nenhum mod ainda. Escolha um pronto para começar.' }));
    else grid.append(...mods.map(card));
  };
  render();
  rpc.request('mods/list').then((list) => { mods = list; render(); }).catch((error) => {
    clear(grid);
    grid.append(h('p', { class: 'error-text', text: errorMessage(error) }));
  });
  const off = on('runtime', render);
  await page.show({
    title: 'Mods',
    intro: 'O mod de cada jogo se escolhe na tela Jogar.',
    actions: h('button', { type: 'button', class: 'btn primary', text: 'Ver os prontos', onclick: () => go('prontos') }),
    body: grid,
  });
  off();
}
