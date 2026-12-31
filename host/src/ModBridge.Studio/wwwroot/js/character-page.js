// Tela Personagem: quem anda com a pessoa num jogo e como se comporta. O projeto diz que opções são (seção "character" do manifesto), e aqui
// elas ganham cara de escolha de personagem; o nome e a iniciativa são os mesmos das Opções.

import * as rpc from './rpc.js';
import { state } from './state.js';
import { h, errorMessage, debounce } from './util.js';
import { select, section, toggleRow } from './ui.js';
import { go } from './pages.js';

/** As opções que esta tela mostra no lugar das Opções. */
export const isCharacterOption = (character, option) => [character.look, character.speech, ...character.switches].includes(option.key);

const portrait = (coat, hair, path) => `<svg viewBox="0 0 200 200" preserveAspectRatio="xMidYMid slice" aria-hidden="true"><rect width="200" height="200" fill="#26304a"/><path d="M0 200V90h40V50h34v60h46V30h40v80h40v90z" fill="#3a4568"/><path d="M36 200c2-46 26-62 64-62s62 16 64 62z" fill="${coat}"/><path d="M86 118h28v26c-8 10-20 10-28 0z" fill="#b98063"/><ellipse cx="100" cy="92" rx="30" ry="36" fill="#cf9678"/><path d="${path}" fill="${hair}"/></svg>`;

const capital = (text) => text.charAt(0).toUpperCase() + text.slice(1);

export async function openCharacterPage(page) {
  const back = state.mode === 'studio' ? 'inicio' : 'mods';
  if (!state.project) {
    go(back);
    return;
  }

  let data = await rpc.request('project/options');
  const who = data.character;
  if (!who) {
    await page.show({ title: 'Personagem', body: h('p', { class: 'muted', text: 'Este mod não tem um personagem para escolher.' }) });
    return;
  }

  const option = (key) => data.options.find((o) => o.key === key);
  const value = (key) => {
    const values = data.values || {};
    return Object.prototype.hasOwnProperty.call(values, key) ? values[key] : option(key).default;
  };
  const status = h('span', { class: 'tag', attrs: { 'aria-live': 'polite' }, text: data.running ? 'Cada mudança recarrega o mod' : 'As mudanças valem na próxima vez que ligar' });

  let saving = Promise.resolve();
  const save = (key, next) => {
    saving = saving.then(async () => {
      try {
        data = await rpc.request('project/saveOptions', { values: { [key]: next } });
        status.className = 'tag ok';
        status.textContent = data.running ? 'Salvo, e o mod recarregou' : 'Salvo';
      } catch (error) {
        status.className = 'tag warn';
        status.textContent = errorMessage(error);
      }
    });
    return saving;
  };

  const games = await rpc.request('games/status').catch(() => null);
  const built = games?.games.find((g) => g.gameId === who.game)?.dllGame?.built || [];
  const from = (id) => {
    if (!who.people[id].ours) return 'Aparência do próprio jogo';
    return built.includes(id) ? 'Modelo do ModBridge' : 'Modelo do ModBridge. Instale ou atualize o mod no jogo';
  };

  const cards = option(who.look).choices.filter((c) => who.people[c.value]).map((choice) => {
    const person = who.people[choice.value];
    return h('button', {
      type: 'button',
      class: 'who-card',
      attrs: { 'aria-pressed': String(value(who.look) === choice.value) },
      onclick: (event) => {
        cards.forEach((card) => card.setAttribute('aria-pressed', String(card === event.currentTarget)));
        save(who.look, choice.value);
      },
    },
    h('span', { html: portrait(person.coat, person.hair, person.path) }),
    h('span', { class: 'who-name', text: person.name }),
    h('span', { class: 'who-from', text: from(choice.value) }));
  });

  let typed = null;
  const saveName = () => {
    if (typed === null) return saving;
    const next = typed;
    typed = null;
    return save('nome', next || null);
  };
  const later = debounce(saveName, 700);
  const name = h('input', {
    type: 'text', class: 'input', spellcheck: false, value: value('nome') || '', placeholder: 'Vazio: escolhe um nome', maxLength: 24,
    attrs: { 'aria-label': 'Nome' }, oninput: () => { typed = name.value.trim(); later(); },
  });
  const field = (title, control) => h('label', { class: 'field' }, h('span', { class: 'field-label', text: title }), control);
  const speech = who.speech && option(who.speech);
  // A ajuda de uma opção da lista comum começa pelo nome do jogo, que aqui já está no título.
  const row = (key) => (option(key) ? toggleRow(option(key).label, option(key).help.replace(/^[^:.]{1,40}: (.)/, (all, first) => first.toUpperCase()), value(key) === true, (on) => save(key, on)) : null);
  const initiative = option('iniciativa');
  const alone = 'só quando peço';

  await page.show({
    title: who.title,
    actions: status,
    body: h('div', null, section(who.title,
      h('div', { class: 'who', attrs: { role: 'group', 'aria-label': 'Aparência' } }, cards),
      h('p', { class: 'muted', text: 'Os rostos aqui são ilustrações.' }),
      h('div', { class: 'two' },
        field('Nome, igual em todos os jogos', name),
        speech ? field('Jeito de falar', select({
          options: speech.choices.map((c) => [c.value, capital(c.label || c.value)]), value: value(speech.key), label: 'Jeito de falar', onChange: (next) => save(speech.key, next),
        })) : null)),
      section('Na história',
        who.switches.map(row),
        initiative ? toggleRow('Agir por conta própria de vez em quando', 'Puxa assunto e vai até você quando a vida está baixa. Vale em todos os jogos', value('iniciativa') !== alone,
          (on) => save('iniciativa', on ? initiative.default : alone)) : null),
      h('p', { class: 'muted', text: who.note })),
  });
  await saveName();
}
