// Tela Exemplos: a linguagem no alto (vale para a tela toda e fica lembrada), o jogo num campo de escolha e um cartão por
// exemplo. O que só existe em outra linguagem não some calado: o rodapé diz quantos são e leva até lá.

import * as rpc from './rpc.js';
import { state, on } from './state.js';
import { h, clear } from './util.js';
import { tabs, aiMissing } from './ui.js';
import { gameFilter, filterItems, gameName, ALL, GENERIC } from './game-filter.js';
import { LANGUAGES, languageName, preferredLanguage, setPreferredLanguage } from './language.js';
import { aiActive } from './ai-choice.js';
import { useExample } from './project.js';
import { go } from './pages.js';

/** Os exemplos na linguagem escolhida, cada um só com as versões dela; `others`: quantos só existem em outra, por linguagem. */
export function byLanguage(examples, language) {
  const shown = [];
  const others = {};
  for (const example of examples) {
    const versions = example.versions.filter((v) => v.language === language);
    if (versions.length) shown.push({ ...example, versions });
    else {
      const first = example.versions[0].language;
      others[first] = (others[first] || 0) + 1;
    }
  }

  return { shown, others };
}

export async function openExamplesPage(page) {
  const examples = await rpc.request('examples/list');
  const grid = h('div', { class: 'cards' });
  const count = h('span', { class: 'muted', attrs: { 'aria-live': 'polite' } });
  const foot = h('p', { class: 'gallery-foot' });
  const languages = tabs({ options: LANGUAGES, value: preferredLanguage(), label: 'Linguagem', onChange: setPreferredLanguage });
  const filter = gameFilter({ items: examples, connected: state.session && state.session.game, onChange: () => render() });

  const render = () => {
    const language = languages.value();
    const { shown, others } = byLanguage(filterItems(examples, filter.value()), language);
    clear(grid);
    grid.append(...shown.map(exampleCard));
    count.textContent = `${shown.length} ${shown.length === 1 ? 'exemplo' : 'exemplos'} em ${languageName(language)}`;
    clear(foot);
    const rest = Object.entries(others);
    if (!shown.length && !rest.length) foot.append(emptyText(filter.value()));
    for (const [id, amount] of rest) {
      foot.append(h('span', null, `${amount === 1 ? 'Mais 1 só existe' : `Mais ${amount} só existem`} em ${languageName(id)}. `,
        h('button', { type: 'button', class: 'link-btn inline', text: `Ver em ${languageName(id)}`, onclick: () => { languages.set(id); setPreferredLanguage(id); } })), ' ');
    }
  };
  render();
  const off = [on('ai', render), on('language', (id) => { languages.set(id); render(); })];
  await page.show({
    title: 'Exemplos',
    actions: languages,
    body: [h('div', { class: 'page-head gallery-bar' }, filter.el, count), grid, foot],
  });
  off.forEach((stop) => stop());
}

function emptyText(choice) {
  if (choice === ALL) return 'Nenhum exemplo veio nesta cópia do ModBridge.';
  return choice === GENERIC ? 'Nenhum exemplo serve em qualquer jogo.' : `Nenhum exemplo para ${gameName(choice)} ainda.`;
}

/** O nome sem o que já aparece em outro lugar do cartão ou da tela ("Minecraft 3 — ", " (Lua)"). */
export function cleanName(name) {
  return name.replace(/^[^—]{0,24}\d+ — /, '').replace(/ \((Lua|TypeScript)\)$/, '');
}

function exampleCard(example) {
  let version = example.versions[0];
  const title = h('h3');
  const text = h('p');
  const tag = h('span', { class: 'tag' });
  const open = h('button', { type: 'button', class: 'btn', text: 'Abrir cópia', onclick: () => useExample(version.id, cleanName(version.name)) });
  const need = aiMissing(() => go('ia'));
  const update = () => {
    const blocked = version.requiresAi && !aiActive(state.ai);
    title.textContent = cleanName(version.name);
    text.textContent = version.summary || version.description || '';
    tag.textContent = `${example.groupName}${version.requiresAi ? ', usa a IA' : ''}`;
    open.disabled = blocked;
    need.hidden = !blocked;
  };
  const choice = example.versions.length > 1 ? tabs({
    options: example.versions.map((v) => [v.id, v.label]), value: version.id, label: 'Versão', small: true,
    onChange: (id) => { version = example.versions.find((v) => v.id === id); update(); },
  }) : null;
  update();
  return h('div', { class: 'card' }, title, h('div', { class: 'card-text' }, text, need), h('div', { class: 'card-foot' }, tag, choice, open));
}
