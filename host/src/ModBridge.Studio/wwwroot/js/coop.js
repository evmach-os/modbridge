// "Jogar com amigos": abrir uma sala, entrar com um convite, jogadores, regras, conversa, loot e "Ir até o host".

import * as rpc from './rpc.js';
import { modal, confirmDialog, toast } from './dialogs.js';
import { h, clear, errorMessage } from './util.js';
import { openGamesDialog } from './games.js';

let open = false;
let state = null;
let body = null;
let parts = null;   // as partes que se atualizam sozinhas, sem apagar o que está sendo digitado
let addresses = [];

rpc.on('coop/changed', (next) => {
  const asked = (s) => (s && s.room ? s.room.joinAsks.length + s.room.visitAsks.length : 0);
  if (!open && asked(next) > asked(state)) {
    toast('Um amigo está pedindo para entrar ou para vir até você.', 'info', 15000, [{ label: 'Ver', onClick: openCoopDialog }]);
  }

  const before = state;
  state = next;
  if (open) render(before);
});

async function call(method, params = {}) {
  try {
    const before = state;
    state = await rpc.request(method, params);
    if (open) render(before);
    return true;
  } catch (error) {
    toast(errorMessage(error), 'error', 9000);
    return false;
  }
}

const button = (text, onclick, extra = '') => h('button', { type: 'button', class: `btn small ${extra}`, text, onclick });

export async function openCoopDialog() {
  if (open) return;
  open = true;
  body = h('div', { class: 'form coop' });
  parts = null;
  try {
    state = await rpc.request('coop/state');
    render(null);
    rpc.request('coop/addresses').then((r) => {
      addresses = r.addresses;
      if (open && !state.room) rebuild();
    }).catch(() => {});
    await modal({ title: 'Jogar com amigos', body, width: 780, buttons: [{ label: 'Fechar', value: true, primary: true }] });
  } catch (error) {
    toast(errorMessage(error), 'error');
  } finally {
    open = false;
    body = null;
    parts = null;
  }
}

function render(before) {
  const kind = (s) => (s ? `${s.room ? (s.room.isHost ? 'host' : 'guest') : 'none'}|${s.busy || ''}|${s.unavailable || ''}|${s.ended || ''}` : '');
  if (!parts || kind(before) !== kind(state)) rebuild();
  else if (parts.update) parts.update();
}

function rebuild() {
  clear(body);
  parts = state.room ? roomView() : startView();
  if (parts.update) parts.update();
}

// ---------------------------------------------------------------- sem sala

function saveSettings(patch) {
  state.settings = { ...state.settings, ...patch };
  return call('coop/save', state.settings);
}

function startView() {
  const s = state.settings;
  const blocked = Boolean(state.unavailable || state.busy);
  const name = h('input', { type: 'text', class: 'input', value: s.name, attrs: { maxlength: 32, placeholder: 'Jogador' }, onchange: () => saveSettings({ name: name.value }) });
  const avatar = h('input', { type: 'text', class: 'input', value: s.avatar, attrs: { maxlength: 64, placeholder: 'corpo padrão' }, onchange: () => saveSettings({ avatar: avatar.value }) });
  const invite = h('input', { type: 'text', class: 'input', attrs: { 'aria-label': 'Convite', placeholder: 'Cole o convite aqui', autocomplete: 'off', spellcheck: 'false' } });
  const address = h('select', { class: 'input', onchange: () => saveSettings({ address: address.value }) },
    h('option', { value: '', text: 'Escolher sozinho' }),
    ...addresses.map((a) => {
      const at = a.lastIndexOf(': ');
      return h('option', { value: a.slice(at + 2), text: a });
    }));
  address.value = s.address;
  if (address.value !== s.address) address.value = '';
  const copy = h('input', { type: 'checkbox', onchange: () => saveSettings({ copySaves: copy.checked }) });
  copy.checked = s.copySaves;
  const pick = h('input', { type: 'checkbox', onchange: () => saveSettings({ takeAll: !pick.checked }) });
  pick.checked = !s.takeAll;

  const hostBtn = button(state.busy === 'opening' ? 'Abrindo…' : 'Abrir sala', () => call('coop/host'), 'primary');
  const joinBtn = button(state.busy === 'joining' ? 'Esperando o host aceitar…' : 'Entrar', () => {
    if (!invite.value.trim()) {
      toast('Cole o convite que o host mandou.', 'warning');
      return;
    }

    call('coop/join', { invite: invite.value });
  }, 'primary');
  hostBtn.disabled = joinBtn.disabled = blocked;

  body.append(
    h('p', { class: 'muted', text: 'De 2 a 4 pessoas, cada uma com o próprio jogo, na mesma rede ou por Radmin VPN ou Hamachi. Quem abre a sala é o host: o jogo dele decide combate, loot, hora e clima.' }),
    state.unavailable ? h('p', { class: 'coop-lag' }, `${state.unavailable} `, h('button', { type: 'button', class: 'link-btn inline', text: 'Jogos e mods…', onclick: () => openGamesDialog() })) : '',
    state.ended ? h('p', { class: 'muted', text: `A última sala acabou: ${state.ended}` }) : '',
    h('div', { class: 'coop-options' },
      h('label', { class: 'field' }, h('span', { class: 'field-label', text: 'Seu nome' }), name),
      h('label', { class: 'field' }, h('span', { class: 'field-label', text: 'Seu avatar para os amigos' }), avatar,
        h('span', { class: 'field-hint', text: 'O nome de um avatar do ModBridge instalado em todos os computadores.' }))),
    h('div', { class: 'coop-start' },
      h('div', {}, h('h3', { text: 'Abrir uma sala' }),
        h('label', { class: 'field' }, h('span', { class: 'field-label', text: 'Rede dos amigos' }), address),
        h('p', { class: 'muted', text: 'O ModBridge abre uma porta só enquanto a sala existir. O Windows pode pedir para liberar.' }),
        h('div', { class: 'coop-row' }, hostBtn)),
      h('div', {}, h('h3', { text: 'Entrar com um convite' }), invite,
        h('p', { class: 'muted', text: 'Os dois precisam da mesma versão do jogo, do ModBridge e dos mesmos mods. Se algo for diferente, a tela diz o quê.' }),
        h('div', { class: 'coop-row' }, joinBtn))),
    h('label', { class: 'check' }, pick, h('span', { text: 'Escolher item por item ao abrir um corpo ou baú (a lista aparece aqui, no Studio)' })),
    h('h3', { text: 'Seu save' }),
    h('p', { text: 'Recomendado: use um save só para o co-op (no jogo, "Salvar" num novo antes de entrar). O que você ganha e perde na sala fica no seu save.' }),
    h('label', { class: 'check' }, copy, h('span', { text: 'Copiar os 3 saves mais novos antes de entrar (nada é apagado)' })));
  return {};
}

// ---------------------------------------------------------------- na sala

function roomView() {
  const isHost = state.room.isHost;
  const people = h('ul', { class: 'coop-list', attrs: { 'aria-live': 'polite' } });
  const asks = h('ul', { class: 'coop-list', attrs: { 'aria-live': 'assertive' } });
  const loot = h('div', {});
  const chat = h('div', { class: 'coop-chat', attrs: { role: 'log' } });
  const status = h('p', { class: 'muted' });
  const visit = button('Ir até o host', () => call('coop/visit'));
  const text = h('input', { type: 'text', class: 'input', attrs: { maxlength: 300, 'aria-label': 'Mensagem', placeholder: 'Mensagem para a sala' } });
  const send = () => {
    if (text.value.trim()) call('coop/chat', { text: text.value });
    text.value = '';
  };
  text.addEventListener('keydown', (e) => {
    if (e.key === 'Enter') {
      e.preventDefault();
      send();
    }
  });

  if (isHost) {
    const invite = h('input', { type: 'text', class: 'input', value: state.room.invite, attrs: { readonly: 'readonly', 'aria-label': 'Convite' } });
    body.append(h('h3', { text: 'Convite' }),
      h('div', { class: 'coop-row' }, invite, button('Copiar', async () => {
        invite.select();
        await navigator.clipboard.writeText(state.room.invite);
        toast('Convite copiado: mande só para quem vai jogar.', 'info');
      }, 'primary')),
      h('p', { class: 'muted', text: `Vale só para esta sala (porta ${state.room.port}). Você ainda aprova cada um que entrar.` }));
  }

  body.append(asks, h('h3', { text: 'Jogadores' }), people, status, loot,
    h('h3', { text: 'Conversa' }), chat,
    h('div', { class: 'coop-row' }, text, button('Enviar', send)));
  if (isHost) body.append(optionsView());
  body.append(h('div', { class: 'coop-row' }, isHost ? '' : visit, button(isHost ? 'Encerrar a sala' : 'Sair da sala', async () => {
    const sure = !isHost || state.room.players.length < 2
      || await confirmDialog({ title: 'Encerrar a sala', message: 'A sala acaba para todos.', okLabel: 'Encerrar', danger: true });
    if (sure) call('coop/leave');
  })));

  const seen = {};
  const changed = (key, value) => {
    const sig = JSON.stringify(value);
    if (seen[key] === sig) return false;
    seen[key] = sig;
    return true;
  };

  return {
    update() {
      const room = state.room;
      if (changed('people', room.players)) {
        clear(people);
        people.append(...room.players.map((p) => player(p, isHost)));
      }

      if (changed('asks', [room.joinAsks, room.visitAsks])) {
        clear(asks);
        asks.append(...room.joinAsks.map((a) => ask(`${a.name} quer entrar (${a.detail})`, 'coop/approve', a.peer)),
          ...room.visitAsks.map((a) => ask(`${a.name} quer vir até você`, 'coop/answerVisit', a.peer)));
      }

      if (changed('loot', room.offers)) {
        clear(loot);
        loot.append(...room.offers.map(offer));
      }

      if (changed('lines', room.lines)) {
        clear(chat);
        chat.append(...room.lines.map((l) => h('div', {}, l.who ? h('strong', { text: `${l.who}: ` }) : '', h('span', { class: l.who ? '' : 'muted', text: l.text }))));
        chat.scrollTop = chat.scrollHeight;
      }

      visit.disabled = Boolean(room.visitRefused);
      visit.title = room.visitRefused || 'Leva você e a sua companheira para perto do host';
      status.textContent = [
        isHost ? '' : room.inRegion ? 'Você está na região do host: combate e loot divididos.' : 'Fora da região do host: aqui você joga sozinho.',
        isHost || !room.visitRefused ? '' : `Ir até o host: ${room.visitRefused}`,
        room.problem ? `O jogo recusou: ${room.problem}` : '',
      ].filter(Boolean).join(' ');
    },
  };
}

function ask(text, method, peer) {
  return h('li', {}, h('strong', { class: 'coop-grow', text }),
    button('Aceitar', () => call(method, { peer, accept: true }), 'primary'), button('Recusar', () => call(method, { peer, accept: false })));
}

function player(p, isHost) {
  const lag = p.self ? '' : !p.connected ? 'sem resposta' : `${p.rttMs} ms${p.loss > 0.02 ? `, ${Math.round(p.loss * 100)}% de perda` : ''}`;
  const notes = [p.host ? 'host' : '', p.companion ? `com ${p.companion}` : '', p.downed ? 'caído' : `${Math.round(p.health * 100)}% de vida`, p.near ? '' : 'longe do host'];
  return h('li', {}, h('strong', { text: p.self ? `${p.name} (você)` : p.name }),
    h('span', { class: 'coop-grow muted', text: notes.filter(Boolean).join(' · ') }),
    h('span', { class: !p.connected ? 'coop-bad' : p.rttMs > 150 ? 'coop-lag' : 'muted', text: lag }),
    isHost && !p.self ? button('Tirar', async () => {
      if (await confirmDialog({ title: 'Tirar da sala', message: `Tirar ${p.name} da sala?`, okLabel: 'Tirar', danger: true })) call('coop/kick', { peer: p.id });
    }) : '');
}

function offer(o) {
  const rows = o.items.map((item) => {
    const check = h('input', { type: 'checkbox' });
    check.checked = true;
    return { item, check, el: h('li', {}, h('label', { class: 'check' }, check, h('span', { text: item.count > 1 ? `${item.count} ${item.name}` : item.name }))) };
  });
  return h('div', {}, h('h3', { text: `Sua cópia: ${o.name || 'loot'}` }), h('ul', { class: 'coop-list' }, ...rows.map((r) => r.el)),
    h('div', { class: 'coop-row' }, button('Pegar os marcados', () => {
      const items = rows.filter((r) => r.check.checked).map((r) => r.item);
      if (items.length) call('coop/take', { key: o.object.key, id: o.object.id, items });
    }, 'primary')));
}

function optionsView() {
  const save = (patch) => saveSettings({ options: { ...state.settings.options, ...patch } });
  const o = state.settings.options;
  const check = (key, label) => {
    const input = h('input', { type: 'checkbox', onchange: () => save({ [key]: input.checked }) });
    input.checked = o[key];
    return h('label', { class: 'check' }, input, h('span', { text: label }));
  };
  const number = (key, label, min, max, step) => {
    const input = h('input', { type: 'number', class: 'input', min, max, step, value: o[key], onchange: () => save({ [key]: Math.min(max, Math.max(min, Number(input.value) || min)) }) });
    return h('label', { class: 'field' }, h('span', { class: 'field-label', text: label }), input);
  };
  return h('details', {}, h('summary', { text: 'Regras da sala' }), h('div', { class: 'coop-options' },
    check('friendlyFire', 'Fogo amigo'), check('splitMoney', 'Dividir o ouro, em vez de cada um receber tudo'),
    check('askBeforeVisit', 'Perguntar antes de alguém vir até mim'), h('span', {}),
    number('playerDamage', 'Dano dos convidados (1 = normal)', 0.1, 5, 0.1), number('enemyDamage', 'Dano dos inimigos nos convidados (1 = normal)', 0, 5, 0.1),
    number('downedSeconds', 'Segundos caído até desistir', 10, 600, 5)));
}
