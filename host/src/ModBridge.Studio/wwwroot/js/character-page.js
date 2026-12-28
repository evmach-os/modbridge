// Tela Personagem: quem anda com a pessoa no Cyberpunk 2077 e como se comporta. São as opções cyberpunk* do mod, com cara de
// escolha de personagem; o nome e a iniciativa são os mesmos das Opções.

import * as rpc from './rpc.js';
import { state } from './state.js';
import { h, errorMessage, debounce } from './util.js';
import { select, section, toggleRow } from './ui.js';
import { go } from './pages.js';

const LOOK = 'cyberpunkAparencia';
const PEOPLE = {
  iris: ['Íris', '#1c1f27', '#dfe3ea', 'M64 104c-10-66 82-66 72 0l-8 4c0-14-2-22-6-30-14 6-30 6-44 0-4 8-6 16-6 30zM88 44c0-16 24-16 24 0l14-6c14 20 14 44 8 62-4-22-10-38-22-46z'],
  kael: ['Kael', '#15171c', '#d9bd86', 'M70 80c0-36 60-36 60 0-4-8-8-12-12-14-12 8-30 4-38 0-4 4-8 8-10 14z'],
  moradora: ['Moradora da cidade', '#7a2f45', '#2f7fd6', 'M66 92c-4-46 72-46 68 0l-8-18c-18 4-34 4-52 0zM56 52a14 14 0 1 0 28 0 14 14 0 1 0-28 0zM116 52a14 14 0 1 0 28 0 14 14 0 1 0-28 0z'],
  mercenario: ['Mercenário', '#22252b', '#15171b', 'M68 128V88c0-44 64-44 64 0v40c-20 8-44 8-64 0zM78 84v12h44V84z'],
};

/** Modelos nossos: entram no jogo quando o mod é instalado. */
const OURS = ['iris', 'kael'];

/** O mod tem o personagem do Cyberpunk? */
export const hasCharacter = (options) => (options || []).some((o) => o.key === LOOK);

/** As opções que esta tela mostra no lugar das Opções. */
export const isCharacterOption = (option) => option.key.startsWith('cyberpunk');

const portrait = (coat, hair, path) => `<svg viewBox="0 0 200 200" preserveAspectRatio="xMidYMid slice" aria-hidden="true"><rect width="200" height="200" fill="#26304a"/><path d="M0 200V90h40V50h34v60h46V30h40v80h40v90z" fill="#3a4568"/><path d="M36 200c2-46 26-62 64-62s62 16 64 62z" fill="${coat}"/><path d="M86 118h28v26c-8 10-20 10-28 0z" fill="#b98063"/><ellipse cx="100" cy="92" rx="30" ry="36" fill="#cf9678"/><path d="${path}" fill="${hair}"/></svg>`;

const capital = (text) => text.charAt(0).toUpperCase() + text.slice(1);

export async function openCharacterPage(page) {
  const back = state.mode === 'studio' ? 'inicio' : 'mods';
  if (!state.project) {
    go(back);
    return;
  }

  let data = await rpc.request('project/options');
  if (!hasCharacter(data.options)) {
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
  const cyberpunk = games?.games.find((g) => g.gameId === 'cyberpunk')?.cyberpunk;
  const from = (who) => {
    if (!OURS.includes(who)) return 'Aparência do próprio jogo';
    return cyberpunk?.people?.includes(who) ? 'Modelo do ModBridge' : 'Modelo do ModBridge. Instale ou atualize o mod no jogo';
  };

  const cards = option(LOOK).choices.filter((c) => PEOPLE[c.value]).map((choice) => {
    const [name, ...look] = PEOPLE[choice.value];
    return h('button', {
      type: 'button',
      class: 'who-card',
      attrs: { 'aria-pressed': String(value(LOOK) === choice.value) },
      onclick: (event) => {
        cards.forEach((card) => card.setAttribute('aria-pressed', String(card === event.currentTarget)));
        save(LOOK, choice.value);
      },
    },
    h('span', { html: portrait(...look) }),
    h('span', { class: 'who-name', text: name }),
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
  const speech = option('cyberpunkFala');
  const row = (key, title, hint) => (option(key) ? toggleRow(title, hint, value(key) === true, (on) => save(key, on)) : null);
  const initiative = option('iniciativa');
  const alone = 'só quando peço';

  await page.show({
    title: 'Personagem no Cyberpunk 2077',
    actions: [status, h('button', { type: 'button', class: 'btn', text: 'Outras opções', onclick: () => go('opcoes') })],
    body: h('div', null,
      h('div', { class: 'who', attrs: { role: 'group', 'aria-label': 'Aparência' } }, cards),
      h('p', { class: 'muted', text: 'Os rostos aqui são ilustrações.' }),
      h('div', { class: 'two' },
        field('Nome, igual em todos os jogos', name),
        speech ? field('Jeito de falar', select({
          options: speech.choices.map((c) => [c.value, capital(c.label || c.value)]), value: value(speech.key), label: 'Jeito de falar', onChange: (next) => save(speech.key, next),
        })) : null),
      section('Na história',
        row('cyberpunkCenas', 'Sair de cena nas partes da história', 'Some nas conversas e cenas importantes e volta depois'),
        row('cyberpunkSurpresas', 'Não comentar o que você ainda não viu', 'Também não finge amizade antiga com personagens do jogo'),
        row('cyberpunkCombate', 'Ajudar no combate', 'Só ataca quem já está lutando com você'),
        initiative ? toggleRow('Agir por conta própria de vez em quando', 'Puxa assunto e vai até você quando a vida está baixa. Vale em todos os jogos', value('iniciativa') !== alone,
          (on) => save('iniciativa', on ? initiative.default : alone)) : null),
      h('p', { class: 'muted', text: 'Neste jogo ainda não dá para coletar itens nem mudar a hora ou o clima.' })),
  });
  await saveName();
}
