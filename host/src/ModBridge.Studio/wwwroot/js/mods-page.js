// Tela Mods (modo jogar): os mods da pessoa, o que cada um faz e em que jogo liga. Ajustar abre as Opções dele, sem editor.

import * as rpc from './rpc.js';
import { state, on, emit } from './state.js';
import { h, clear, errorMessage, samePath, basename } from './util.js';
import { gameName, galleryGames } from './game-filter.js';
import { setRow, section, select } from './ui.js';
import * as dialogs from './dialogs.js';
import { switchMode } from './commands.js';
import { go } from './pages.js';
import { openProject } from './project.js';

/** Em que jogos este mod liga sozinho (a escolha do jogo ou, sem ela, o projeto ativo). */
export function modGames(mod, runtime, games) {
  const rt = runtime || {};
  return games.filter((id) => {
    const chosen = (rt.gameMods || {})[id];
    return samePath(chosen === undefined ? rt.activeProject || '' : chosen, mod.directory);
  });
}

/** O projeto do mod vira o aberto (as Opções, a Memória e a IA são dele). */
export async function openMod(directory) {
  if (state.mode === 'studio') return openProject(directory);
  try {
    state.project = await rpc.request('project/open', { directory });
    emit('project', state.project);
    return true;
  } catch (error) {
    dialogs.toast(errorMessage(error), 'error');
    return false;
  }
}

/** Qual mod liga num jogo. "" = nenhum; a escolha vale só para ele. `failed`: o que fazer se não der para gravar. */
export function modPicker(gameId, mods, label, failed) {
  // Um pronto diz em que jogos serve; nos da pessoa o jogo é um palpite pelo código, então ficam na lista, por último.
  const serves = (m) => !m.games.length || m.games.includes(gameId);
  const fit = [...mods.filter(serves), ...mods.filter((m) => !serves(m) && !m.ready)];
  const rt = state.runtime || {};
  const chosen = (rt.gameMods || {})[gameId];
  const value = chosen === undefined ? (rt.activeProject || '') : chosen;
  const options = [['', 'Nenhum'], ...fit.map((m) => [m.directory, m.name])];
  if (value && !options.some(([id]) => samePath(id, value))) options.push([value, (mods.find((m) => samePath(m.directory, value)) || { name: basename(value) }).name]);
  const current = (options.find(([id]) => samePath(id, value)) || options[0])[0];
  return select({
    options, value: current, label,
    onChange: async (directory) => {
      try {
        state.runtime = await rpc.request('games/setMod', { gameId, directory });
        emit('runtime', state.runtime);
      } catch (error) {
        dialogs.toast(errorMessage(error), 'error');
        failed();
      }
    },
  });
}

export async function openModsPage(page) {
  const grid = h('div', { class: 'cards' });
  const each = h('div');
  let mods = null;

  const open = async (mod, target) => {
    if (await openMod(mod.directory)) go(target);
  };

  const card = (mod) => {
    const rt = state.runtime || {};
    const running = rt.agentState === 'running' && samePath(rt.agentProject || '', mod.directory);
    const uses = modGames(mod, rt, galleryGames());
    const button = (text, onclick, disabled, primary) => h('button', { type: 'button', class: `btn${primary ? ' primary' : ''}`, text, disabled, onclick });
    return h('div', { class: 'card' },
      h('h3', { text: mod.name }),
      h('div', { class: 'card-text' },
        mod.description ? h('p', { text: mod.description }) : null,
        h('p', { text: uses.length ? `Liga com: ${uses.map(gameName).join(', ')}` : mod.games.length ? `Para ${mod.games.map(gameName).join(', ')}` : 'Para qualquer jogo' })),
      h('div', { class: 'card-foot' },
        h('span', { class: `tag${running ? ' ok' : ''}`, text: running ? 'ligado agora' : mod.ready ? `pronto ${mod.version}` : 'seu' }),
        h('span', { class: 'acts' }, mod.character ? button('Personagem', () => open(mod, 'personagem')) : null, button('Memória', () => open(mod, 'memoria')), button('Ajustar', () => open(mod, 'opcoes'), !mod.optionCount && !mod.requiresAi, true))));
  };

  const render = () => {
    clear(grid);
    if (!mods) grid.append(h('p', { class: 'muted', text: 'Procurando os seus mods…' }));
    else if (!mods.length) grid.append(h('p', { class: 'muted', text: 'Nenhum mod ainda. Escolha um pronto para começar.' }));
    else grid.append(...mods.map(card));
    clear(each);
    if (mods && mods.length) each.append(section('Mod de cada jogo', galleryGames().map((id) => setRow(gameName(id), '', modPicker(id, mods, gameName(id), render)))));
  };
  render();
  rpc.request('mods/list').then((list) => { mods = list; render(); }).catch((error) => {
    clear(grid);
    grid.append(h('p', { class: 'error-text', text: errorMessage(error) }));
  });
  const off = on('runtime', render);
  await page.show({
    title: 'Mods',
    intro: 'O que acontece dentro dos jogos. O mod de cada jogo se escolhe na tela Jogar.',
    actions: state.mode === 'jogar' ? h('button', { type: 'button', class: 'btn inverse', text: 'Criar mods no Studio', onclick: () => switchMode('studio') }) : h('button', { type: 'button', class: 'btn inverse', text: 'Criar mod', onclick: () => go('criar') }),
    body: [grid, each],
  });
  off();
}
