// Tela Início do Studio: as três formas de começar, os projetos recentes e o que falta preparar.

import { state, on } from './state.js';
import { h, clear, basename, dirname } from './util.js';
import { icons } from './icons.js';
import { setRow, checkLine, section } from './ui.js';
import { go } from './pages.js';
import * as commands from './commands.js';
import * as panels from './panels.js';
import * as project from './project.js';

const card = (title, text, label, onClick, primary) => h('div', { class: 'card' },
  h('h3', { text: title }), h('p', { text }),
  h('div', { class: 'card-foot' }, h('button', { type: 'button', class: `btn${primary ? ' primary' : ''}`, text: label, onclick: onClick })));

export async function openHomePage(page) {
  const root = h('div', { class: 'home' });
  const render = () => {
    clear(root);
    const creation = state.settings.modCreationEnabled !== false;
    const recents = (state.settings.recentProjects || []).slice(0, 8);
    root.append(
      h('div', { class: 'cards' },
        creation ? card('Conversar com a IA', 'Descreva o mod. A IA pergunta, monta e ensaia antes de você jogar.', 'Criar conversando', () => panels.showModCreation(), true) : null,
        card('Partir de um exemplo', 'Prontos para abrir e mudar, em C#, Lua ou TypeScript.', 'Ver exemplos', () => go('exemplos')),
        card('Começar do zero', 'Um projeto vazio na linguagem que você escolher.', 'Novo projeto', () => commands.newProject(), !creation)),
      section('Recentes',
        recents.length
          ? recents.map((dir) => setRow(h('b', { text: basename(dir) }), dirname(dir), [
            h('button', { type: 'button', class: 'btn', text: 'Abrir', onclick: () => open(dir) }),
            h('button', { type: 'button', class: 'icon-btn', title: `Tirar ${basename(dir)} da lista`, html: icons.close, onclick: () => project.removeRecent(dir) }),
          ]))
          : h('p', { class: 'muted', text: 'Os projetos que você abrir aparecem aqui.' }),
      ),
      section('Preparação', ...preparation()));
  };
  const open = async (dir) => {
    if (await project.openProject(dir)) go('editor');
  };
  render();
  const off = ['settings', 'games', 'ai', 'runtime'].map((event) => on(event, render));
  await page.show({
    title: 'O que vamos criar?', intro: 'Comece conversando, de um exemplo ou do zero.', body: root,
    actions: [h('button', { type: 'button', class: 'btn', text: 'Abrir projeto', onclick: () => commands.openProject() }), h('button', { type: 'button', class: 'btn inverse', text: 'Novo projeto', onclick: () => commands.newProject() })],
  });
  off.forEach((stop) => stop());
}

/** Jogos, IA e projeto: o que está pronto e o que falta (com o caminho para resolver). */
function preparation() {
  const games = state.games || [];
  const connected = games.filter((g) => g.connected);
  const ready = games.filter((g) => g.state && g.state !== 'modNotInstalled');
  const ai = state.ai;
  const aiReady = !!(ai && ai.enabled && ai.available);
  const rt = state.runtime;
  const active = rt && rt.activeProject;
  const link = (text, id) => h('button', { type: 'button', class: 'link-btn', text, onclick: () => go(id) });
  const names = (list) => list.map((g) => g.displayName).join(', ');
  return [
    checkLine(ready.length > 0, 'Jogos', connected.length ? `${names(connected)}: conectado` : ready.length ? `${names(ready)}: mod instalado` : link('Instalar o mod num jogo', 'jogar')),
    checkLine(aiReady, 'IA', aiReady ? 'funcionando' : link('Ligar a IA', 'ia')),
    checkLine(!!active, 'Projeto que liga com o jogo', active ? rt.activeProjectName || basename(active) : link('Escolher um projeto pronto', 'prontos')),
  ];
}
