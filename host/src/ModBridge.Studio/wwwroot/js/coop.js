// "Jogar com amigos": abrir uma sala, entrar com um convite, jogadores, regras, conversa, loot e "Ir até o host".

import * as rpc from './rpc.js';
import { SIZES, sizeHint, canHelpHost, choicesFor, chosen, describePlayer, describeProgress, describeRules, describeRoom, describeShared, describeTogether, topicsFor, dividesCombat, extraLife, lifeOf } from './coop-rules.js';
import { confirmDialog, promptDialog, toast } from './dialogs.js';
import { h, clear, errorMessage } from './util.js';
import { select, setRow, tabs, toggleRow, more } from './ui.js';
import { go } from './pages.js';
import { goToVersion } from './updates.js';

let open = false;
let state = null;
let body = null;
let choice = null;   // as abas Abrir sala e Entrar
let parts = null;   // as partes que se atualizam sozinhas, sem apagar o que está sendo digitado
let addresses = [];
let mode = 'host';   // aba: abrir uma sala ou entrar numa
let pasted = { text: '', busy: false, room: null, error: '' };   // o convite colado e o que `coop/peek` disse dele

rpc.on('coop/changed', (next) => {
  const asked = (s) => (s && s.room ? s.room.joinAsks.length + s.room.visitAsks.length : 0);
  if (!open && asked(next) > asked(state)) {
    toast('Um amigo está pedindo para entrar ou para vir até você.', 'info', 15000, [{ label: 'Ver', onClick: () => go('amigos') }]);
  }

  const before = state;
  state = next;
  if (open) render(before);
});

// O botão "Abrir o jogo" da sala.
async function launch() {
  try {
    const result = await rpc.request('games/launch', { gameId: state.game });
    toast(result.message, result.success ? 'info' : 'warning', 9000);
  } catch (error) {
    toast(errorMessage(error), 'error', 9000);
  }
}

const thisGame = () => state.games.find((g) => g.id === state.game);

// Um link aberto fora daqui (navegador) só preenche o convite: entrar é um clique da pessoa.
async function takeLink() {
  const { invite } = await rpc.request('coop/opened');
  if (!invite) return;
  if (state.room || state.busy) {
    toast('Você abriu um convite, mas já está numa sala. Saia dela e abra o link de novo.', 'warning', 12000);
    return;
  }

  mode = 'guest';
  choice.set(mode);
  look(invite);
  rebuild();
}

rpc.on('coop/linkOpened', () => { if (open && body) takeLink().catch(() => {}); });

rpc.on('coop/invited', ({ text }) => toast(text, 'info', 12000));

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

const button = (text, onclick, extra = '') => h('button', { type: 'button', class: `btn ${extra}`, text, onclick });

export async function openCoopPage(page) {
  if (open) return;
  open = true;
  body = h('div', { class: 'coop' });
  choice = tabs({ options: [['host', 'Abrir sala'], ['guest', 'Entrar']], value: mode, label: 'Sala', onChange: (id) => { mode = id; rebuild(); } });
  parts = null;
  try {
    state = await rpc.request('coop/state');
    if (state.busy === 'joining') mode = 'guest';
    render(null);
    takeLink().catch(() => {});
    rpc.request('coop/addresses').then((r) => {
      addresses = r.addresses;
      if (open && !state.room) rebuild();
    }).catch(() => {});
    await page.show({
      title: 'Jogar com amigos',
      actions: choice,
      body,
    });
  } catch (error) {
    toast(errorMessage(error), 'error');
  } finally {
    open = false;
    body = null;
    parts = null;
    pasted = { text: '', busy: false, room: null, error: '' };
  }
}

function render(before) {
  const kind = (s) => (s ? `${s.room ? (s.room.isHost ? 'host' : 'guest') : 'none'}|${s.busy || ''}|${s.unavailable || ''}|${s.ended || ''}|${s.game}|${JSON.stringify(s.support)}` : '');
  if (!parts || kind(before) !== kind(state)) rebuild();
  else if (parts.update) parts.update();
}

function rebuild() {
  clear(body);
  choice.hidden = Boolean(state.room);
  if (state.room) pasted = { text: '', busy: false, room: null, error: '' };
  parts = state.room ? roomView() : startView();
  if (parts.update) parts.update();
}

// ---------------------------------------------------------------- sem sala

function saveSettings(patch) {
  state.settings = { ...state.settings, ...patch };
  return call('coop/save', state.settings);
}

// O que cada um divide do próprio mundo. Aparece antes e durante a sala, e muda na hora.
function progressFields() {
  if (!state.support || !state.support.progress) return [];
  const s = state.settings;
  const base = state.support.hostBase;
  const s0 = base ? 'O que um abre vale para todos, e o item que um pega, cada um recebe. Quem entra recebe o que o host já abriu'
    : 'O que você abre vale no mundo dos amigos, e o que eles abrem vale no seu';
  const s1 = base ? 'Quem entra recebe também o que o host já fez, sem perder o próprio progresso'
    : 'Só o que acontecer com a sala aberta. Itens e experiência continuam de cada um';
  return [
    toggleRow('Dividir portas, atalhos e alavancas', s0, s.shareWorld, (on) => saveSettings({ shareWorld: on })),
    toggleRow('Dividir chefes e lugares de descanso', s1, s.shareMilestones, (on) => saveSettings({ shareMilestones: on })),
  ];
}

// Os avisos dentro do jogo. Vale para qualquer jogo, e muda na hora.
const noticesRow = () => toggleRow('Mostrar no jogo os avisos menos importantes',
  'Item pego, porta aberta, ponto de descanso. Desligado, ficam só aqui na janela. Quedas, mortes, chefes e pedidos aparecem sempre',
  state.settings.allNotices, (on) => saveSettings({ allNotices: on }));

const saveOptions = (patch) => saveSettings({ options: { ...state.settings.options, ...patch } });

// De quem é o avanço na história: quem hospeda escolhe, antes ou com a sala aberta.
function advanceRow() {
  if (!canHelpHost(state.support)) return '';
  return setRow('História', 'Nos dois casos, cada um recebe os próprios itens', select({
    options: [['Together', 'Avança para todos'], ['HelpHost', 'Avança só para mim']], value: state.settings.options.advance || 'Together', label: 'História',
    onChange: (v) => saveOptions({ advance: v }),
  }));
}

// O que mais este jogo divide. Só se sabe com ele aberto; karma e reputação são regra da sala, e só quem hospeda muda.
function topicRows(topics, isHost) {
  const off = () => state.settings.topicsOff || [];
  const rule = (key, label) => toggleRow(label, 'O que um faz muda o de todos', Boolean(state.settings.options[key]), (on) => saveOptions({ [key]: on }));
  return [
    ...topicsFor(topics, state.support).map((t) => toggleRow(t.label, '', !off().includes(t.id),
      (on) => saveSettings({ topicsOff: on ? off().filter((x) => x !== t.id) : [...off(), t.id] }))),
    isHost && topics.includes('karma') ? rule('shareKarma', 'Compartilhar o karma') : '',
    isHost && topics.includes('reputation') ? rule('shareReputation', 'Compartilhar a reputação') : '',
  ];
}

// Quem hospeda leva todos de volta a um capítulo. Só aparece quando o jogo diz que há um para onde voltar.
function goBackRow() {
  const pick = h('select', { class: 'input', attrs: { 'aria-label': 'Capítulo' } });
  const row = setRow('Voltar a um capítulo', 'A sala inteira volta ao começo dele, e cada um leva o que tem', h('span', { class: 'coop-row' }, pick, button('Voltar', async () => {
    const to = pick.selectedOptions[0];
    if (!to) return;
    const sure = await confirmDialog({
      title: `Voltar ao ${to.textContent}`, okLabel: 'Voltar', danger: true,
      message: `Todos na sala voltam ao começo do ${to.textContent}. O que a história já tinha dali em diante é feito de novo. Guardamos antes uma cópia do seu save.`,
    });
    if (sure) call('coop/goBack', { key: to.value });
  })));
  row.hidden = true;
  let shown = '';
  return {
    row,
    update(all) {
      // Só quando muda: refazer a lista fecharia a que está aberta.
      const now = JSON.stringify(all);
      if (now === shown) return;
      shown = now;
      const before = pick.value;
      row.hidden = !all.length;
      clear(pick);
      pick.append(...all.map((r) => h('option', { value: r.key, text: r.name })));
      pick.value = all.some((r) => r.key === before) ? before : (all.length ? all[all.length - 1].key : '');
    },
  };
}

// As cópias feitas antes de o progresso dos amigos entrar num save, para voltar atrás.
function saveCopies() {
  const list = h('ul', { class: 'coop-list' });
  const box = more('Cópias dos seus saves', [h('p', { class: 'muted', text: 'Feitas antes de o progresso dos amigos entrar. Para restaurar, feche o jogo.' }), list]);
  box.hidden = true;
  const show = ({ copies }) => {
    box.hidden = !copies.length;
    clear(list);
    list.append(...copies.map((c) => h('li', {}, h('strong', { text: c.gameName }),
      h('span', { class: 'coop-grow muted', text: new Date(c.atMs).toLocaleString('pt-BR', { dateStyle: 'short', timeStyle: 'short' }), title: c.folder }),
      button('Restaurar', async () => {
        const sure = await confirmDialog({
          title: 'Restaurar o save', okLabel: 'Restaurar', danger: true,
          message: `O save de ${c.gameName} volta a ser o de ${new Date(c.atMs).toLocaleString('pt-BR')}. O de agora também fica guardado numa cópia.`,
        });
        if (!sure) return;
        try {
          show(await rpc.request('coop/restoreSave', { game: c.game, id: c.id }));
          toast('Save restaurado.', 'info');
        } catch (error) {
          toast(errorMessage(error), 'error', 9000);
        }
      }))));
  };
  rpc.request('coop/saveCopies').then((r) => { if (open) show(r); }).catch(() => {});
  return box;
}

const LOOK_HINT = 'Os amigos veem você assim. Se alguém já estiver com ela, você recebe outra';
const hasLooks = () => Boolean(state.looks && state.looks.length);

// Só nos jogos que oferecem aparências. A escolha é guardada por jogo e vale na hora, também com a sala aberta.
function lookPicker() {
  if (!hasLooks()) return null;
  const chosen = state.settings.looks || {};
  const el = select({
    options: [['', 'Escolher sozinho'], ...state.looks.map((l) => [l.id, l.name])], value: chosen[state.game] || '', label: 'Sua aparência',
    onChange: (v) => saveSettings({ looks: { ...state.settings.looks, [state.game]: v } }),
  });
  if (el.selectedIndex < 0) el.value = '';
  return el;
}

// Um visual guardado de outro personagem seu. Só nos jogos em que o corpo do amigo é o que ele criou.
const mySkins = () => (state.settings.skins || []).filter((s) => s.game === state.game).map((s) => s.name);

function skinRow() {
  const row = h('div', { class: 'coop-row' });
  let sig = '';
  const update = () => {
    const names = mySkins();
    const now = (state.settings.skin || {})[state.game] || '';
    // O jogo que já oferece aparências tem a escolha dele: as duas juntas confundem.
    row.hidden = hasLooks() || (!names.length && !state.canKeepSkin);
    if (sig === (sig = JSON.stringify([names, now, state.canKeepSkin, state.game]))) return;
    const wear = (name) => saveSettings({ skin: { ...state.settings.skin, [state.game]: name } });
    const pick = select({ options: [['', 'Meu personagem'], ...names.map((n) => [n, n])], value: names.includes(now) ? now : '', label: 'Aparecer como', onChange: wear });
    const keep = button('Guardar o visual de agora', async () => {
      const name = await promptDialog({ title: 'Guardar visual', label: 'Nome', okLabel: 'Guardar' });
      if (name && await call('coop/keepSkin', { name })) toast('Visual guardado. Ele pode ser usado com qualquer personagem deste jogo.', 'info');
      update();
    });
    keep.disabled = !state.canKeepSkin;
    row.replaceChildren(h('span', { class: 'coop-grow', text: 'Aparecer para os amigos como' }), pick, keep,
      now && names.includes(now) ? button('Apagar', async () => { await call('coop/dropSkin', { name: now }); update(); }) : '');
  };
  update();
  return { row, update };
}

function startView() {
  const s = state.settings;
  const blocked = Boolean(state.unavailable || state.busy);
  const name = h('input', { type: 'text', class: 'input', value: s.name, attrs: { maxlength: 32, placeholder: 'Jogador' }, onchange: () => saveSettings({ name: name.value }) });
  const avatar = lookPicker() || h('input', { type: 'text', class: 'input', value: s.avatar, attrs: { maxlength: 64, placeholder: 'Corpo padrão' }, onchange: () => saveSettings({ avatar: avatar.value }) });
  const pick = toggleRow('Escolher item por item ao abrir um baú', 'A lista aparece aqui na janela', !s.takeAll, (on) => saveSettings({ takeAll: !on }));
  const copy = toggleRow('Copiar os 3 saves mais novos antes', 'Nada é apagado. O que você ganha e perde na sala fica no seu save: prefira um só para jogar junto', s.copySaves, (on) => saveSettings({ copySaves: on }));
  const card = h('div', { attrs: { 'aria-live': 'polite' } });
  const combat = dividesCombat(state.support);

  body.append(
    h('p', { class: 'page-intro', text: 'De 2 a 8 pessoas, cada uma com o próprio jogo: por um link, na mesma rede, ou por Radmin VPN ou Hamachi.' }));
  if (state.unavailable) {
    body.append(h('div', { class: 'banner inset' }, h('span', { text: state.unavailable }), h('button', { type: 'button', class: 'btn', text: 'Abrir a tela Jogar', onclick: () => go('jogar') })));
  }

  const running = state.games.find((g) => g.open);
  const game = select({
    options: running ? [[running.id, `${running.name} (aberto)`]] : [['', 'Escolha o jogo'], ...state.games.map((g) => [g.id, g.name])],
    value: state.game, label: 'Jogo da sala', onChange: async (v) => { if (await saveSettings({ game: v })) rebuild(); },
  });
  game.disabled = Boolean(running);

  if (state.ended) body.append(h('p', { class: 'muted', text: `A última sala acabou: ${state.ended}` }));
  body.append(h('div', { class: 'two' },
    h('label', { class: 'field' }, h('span', { class: 'field-label', text: 'Seu nome' }), name),
    h('label', { class: 'field' }, h('span', { class: 'field-label', text: hasLooks() ? 'Sua aparência' : 'Seu avatar' }), avatar,
      h('span', { class: 'field-hint', text: hasLooks() ? LOOK_HINT : 'O nome de um avatar do ModBridge instalado em todos os computadores' }))));

  if (mode === 'host') {
    const hint = h('span', { text: sizeHint(s.maxPlayers) });
    const size = select({
      options: SIZES.map((o) => [String(o.value), o.text]), value: String(s.maxPlayers), label: 'Tamanho da sala',
      onChange: (v) => {
        hint.textContent = sizeHint(Number(v));
        saveSettings({ maxPlayers: Number(v) });
      },
    });
    const address = select({ options: [['', 'Escolher sozinho'], ...addresses.map((a) => [a.slice(a.lastIndexOf(': ') + 2), a])], value: s.address, label: 'Rede dos amigos', onChange: (v) => saveSettings({ address: v }) });
    if (address.value !== s.address) address.value = '';
    const open = button(state.busy === 'opening' ? 'Abrindo…' : 'Abrir sala', () => call('coop/host'), 'primary');
    open.disabled = blocked || !state.game;
    body.append(h('div', { class: 'sec' }, setRow('Jogo', running ? '' : 'Pode estar fechado: a sala espera cada um abrir o seu', game), setRow('Tamanho da sala', hint, size), ...fightFields(), advanceRow(), ...progressFields(), noticesRow(), combat ? pick : '', copy),
      more('Regras e rede', [h('p', { class: 'muted', text: `Quem abre a sala é o host${combat ? ': o jogo dele decide combate, itens, hora e clima' : ''}. O ModBridge abre uma porta só enquanto a sala existir, e o Windows pode pedir para liberar.` }),
        ...ruleFields(), setRow('Rede dos amigos', '', address), ...linkFields()]),
      saveCopies(),
      h('div', { class: 'acts end sec' }, open));
    return {};
  }

  const invite = h('input', { type: 'text', class: 'input', value: pasted.text, attrs: { placeholder: 'Cole o convite aqui', autocomplete: 'off', spellcheck: 'false' }, oninput: () => look(invite.value) });
  const join = button(state.busy === 'joining' ? 'Esperando o host e a ligação…' : 'Entrar na sala', () => {
    if (!invite.value.trim()) toast('Cole o convite que o host mandou.', 'warning');
    else enter(invite.value);
  }, 'primary');
  join.disabled = blocked;
  body.append(h('label', { class: 'field sec' }, h('span', { class: 'field-label', text: 'Convite ou link' }), invite), card,
    h('div', { class: 'sec' }, ...progressFields(), noticesRow(), combat ? pick : '', copy),
    h('p', { class: 'muted', text: 'Todos precisam da mesma versão do jogo, do ModBridge e dos mods. Se algo for diferente, a tela diz o quê.' }),
    more('Convites por link', linkFields()),
    diagnosis(),
    saveCopies(),
    h('div', { class: 'acts end sec' }, state.busy === 'joining' ? button('Desistir', () => call('coop/leave')) : '', join));
  return { update: () => showInvite(card) };
}

// O que vale para os convites por link, para quem convida e para quem entra.
function linkFields() {
  const s = state.settings;
  const server = h('input', { type: 'text', class: 'input', value: s.server || '', attrs: { maxlength: 200, placeholder: 'https://', 'aria-label': 'Servidor de convites', spellcheck: 'false' }, onchange: async () => {
    const typed = server.value.trim();
    await saveSettings({ server: typed });
    server.value = state.settings.server;
    if (typed && !server.value) toast('Esse endereço não serve: ele precisa começar com https://', 'warning');
  } });
  return [setRow('Servidor de convites', 'Apresenta as duas casas. Vazio, os convites são só por rede local ou VPN', server),
    toggleRow('Não mostrar meu endereço de internet aos amigos', 'Tudo passa pelo servidor de passagem, com um pouco mais de atraso', s.relayOnly, (on) => saveSettings({ relayOnly: on })),
    toggleRow('Abrir neste ModBridge os links de convite', 'O navegador pergunta antes, e você ainda confirma aqui', s.openLinks, (on) => saveSettings({ openLinks: on }))];
}

// Para mandar a quem ajuda: o .NET já tira nomes, endereços e convites.
function diagnosis() {
  const text = h('pre', { class: 'coop-diagnosis', attrs: { tabindex: '0', 'aria-label': 'Diagnóstico da ligação' } });
  const load = async () => { text.textContent = (await rpc.request('coop/diagnosis')).text; };
  const box = more('Diagnóstico da ligação', [
    h('p', { class: 'muted', text: 'Mostra por onde os computadores se falam e onde parou. Sem nomes, endereços nem o convite.' }), text,
    h('div', { class: 'coop-row' }, button('Copiar', async () => {
      await load();
      await navigator.clipboard.writeText(text.textContent);
      toast('Diagnóstico copiado.', 'info');
    }), button('Atualizar', () => load().catch(() => {})))]);
  load().catch(() => {});
  box.addEventListener('toggle', () => { if (box.open) load().catch(() => {}); });
  return box;
}

let lookTimer = 0;

// Espera a pessoa terminar de colar ou digitar e pergunta ao host como é a sala, sem entrar nela.
function look(text) {
  clearTimeout(lookTimer);
  const mine = pasted = { text, busy: Boolean(text.trim()), room: null, error: '' };
  if (parts && parts.update) parts.update();
  if (!mine.busy) return;
  lookTimer = setTimeout(async () => {
    try {
      mine.room = await rpc.request('coop/peek', { invite: text });
    } catch (error) {
      mine.error = errorMessage(error);
    }

    mine.busy = false;
    if (open && pasted === mine && parts && parts.update) parts.update();
  }, 400);
}

// O motivo de não ter entrado fica na tela, e não só num aviso que some.
async function enter(invite) {
  const mine = pasted;
  mine.failed = '';
  try {
    const before = state;
    state = await rpc.request('coop/join', { invite, game: mine.room ? mine.room.gameId : null });
    if (open) render(before);
  } catch (error) {
    mine.failed = errorMessage(error);
    if (open && !state.room) rebuild();
    else toast(mine.failed, 'error', 9000);
  }
}

function showInvite(card) {
  clear(card);
  if (pasted.failed) card.append(h('p', { class: 'coop-lag', attrs: { role: 'alert' }, text: pasted.failed }));
  if (pasted.busy) {
    card.append(h('p', { class: 'muted', text: 'Olhando a sala…' }));
  } else if (pasted.error) {
    card.append(h('p', { class: 'coop-lag' }, `${pasted.error} `, h('button', { type: 'button', class: 'link-btn inline', text: 'Tentar de novo', onclick: () => look(pasted.text) })));
  } else if (pasted.room) {
    const room = describeRoom(pasted.room);
    card.append(h('div', { class: 'coop-card' },
      h('strong', { text: room.title }),
      h('p', { text: room.facts.join(', ') }),
      ...room.warnings.map((text) => h('p', { class: 'coop-lag', text })),
      pasted.room.roomVersion ? h('p', {}, button(`Usar o ModBridge ${pasted.room.roomVersion}`, () => goToVersion(pasted.room.roomVersion, { reason: 'coop', invite: pasted.room.link }))) : '',
      h('ul', { class: 'muted' }, ...room.rules.map((text) => h('li', { text })))));
  }
}

// ---------------------------------------------------------------- na sala

function roomView() {
  const isHost = state.room.isHost;
  const people = h('ul', { class: 'coop-list', attrs: { 'aria-live': 'polite' } });
  const asks = h('ul', { class: 'coop-list', attrs: { 'aria-live': 'assertive' } });
  const loot = h('div', {});
  const rules = more('Regras da sala', []);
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
    const about = h('p', { class: 'muted', attrs: { 'aria-live': 'polite' }, text: 'Para quem está em outra casa. Não precisa de conta: a pessoa clica, e você aprova.' });
    const copy = button('Copiar link do convite', async () => {
      copy.disabled = true;
      const problem = await copyLink();
      copy.disabled = false;
      if (!problem) return;
      about.className = 'coop-lag';
      about.textContent = `${problem} O convite por código, logo abaixo, funciona sem esse servidor.`;
    }, 'primary');
    body.append(h('h2', { text: 'Convite por link' }), h('div', { class: 'coop-row' }, copy), about);

    const invite = h('input', { type: 'text', class: 'input', value: state.room.invite, attrs: { readonly: 'readonly', 'aria-label': 'Convite' } });
    body.append(h('h2', { text: 'Convite por código (rede local ou VPN)' }),
      h('div', { class: 'coop-row' }, invite, button('Copiar', async () => {
        invite.select();
        await navigator.clipboard.writeText(state.room.invite);
        toast('Convite copiado: mande só para quem vai jogar.', 'info');
      }), state.canInvite ? button('Convidar pela Steam', async () => {
        if (await call('coop/invite')) toast('A lista de amigos da Steam abriu dentro do jogo. Volte a ele e escolha quem chamar.', 'info', 12000);
      }) : ''),
      h('p', { class: 'muted', text: `Vale só para esta sala (porta ${state.room.port}). Você ainda aprova cada um que entrar.` }));
  }

  const shared = h('ul', { class: 'coop-list', attrs: { 'aria-live': 'polite' } });
  const sharedNote = h('p', { class: 'muted' });
  const missing = h('span', {});
  const start = button('Abrir o jogo', launch, 'primary');
  const waiting = h('div', { class: 'banner inset', attrs: { 'aria-live': 'polite' } }, missing, start);
  const linkNote = h('p', { class: 'coop-lag', attrs: { 'aria-live': 'polite' } });
  const skins = skinRow();
  const goBack = goBackRow();
  const topics = h('div', {});
  const compared = h('p', { class: 'muted', attrs: { 'aria-live': 'polite' } });
  const scenes = h('p', { class: 'coop-lag', attrs: { 'aria-live': 'polite' } });
  const numbers = h('ul', { class: 'coop-list' });
  const behind = h('span', {});
  const recover = h('div', { class: 'banner inset', attrs: { 'aria-live': 'polite' } }, behind, button('Gravar o que falta', () => call('coop/recoverProgress')));
  for (const el of [compared, scenes, numbers, recover]) el.hidden = true;
  body.append(linkNote, waiting, asks, h('h2', { text: 'Jogadores' }), people, status, hasLooks() ? setRow('Sua aparência', LOOK_HINT, lookPicker()) : '', skins.row, noticesRow(), loot,
    ...(state.support.progress ? [h('h2', { text: 'Progresso dividido' }), compared, scenes, recover, isHost ? advanceRow() : '', ...progressFields(), topics, goBack.row, numbers, shared, sharedNote] : []),
    h('h2', { text: 'Conversa' }), chat,
    h('div', { class: 'coop-row' }, text, button('Enviar', send)));
  body.append(isHost ? more('Regras da sala', [...fightFields(), ...ruleFields()]) : rules, diagnosis());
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
      const me = room.players.find((p) => p.self);
      linkNote.hidden = !state.links.problem;
      linkNote.textContent = state.links.problem || '';
      skins.update();
      waiting.hidden = !room.missing;
      missing.textContent = room.missing || '';
      start.hidden = !me || me.stage !== 'Closed' || !(thisGame() && thisGame().launch);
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

      if (room.progress && changed('progress', room.progress)) {
        const p = room.progress;
        goBack.update(p.returns || []);
        if (changed('topics', p.topics || [])) topics.replaceChildren(...topicRows(p.topics || [], isHost));
        compared.hidden = !p.comparison;
        compared.textContent = p.comparison ? p.comparison.text : '';
        const waitingFor = describeTogether(p.together);
        scenes.hidden = !waitingFor.length;
        scenes.textContent = waitingFor.join(' ');
        recover.hidden = !p.missing;
        behind.textContent = `O save carregado é de antes: falta${p.missing === 1 ? ' 1 coisa' : `m ${p.missing} coisas`} que a sala já fez.`;
        const extra = describeShared(p);
        numbers.hidden = !extra.length;
        numbers.replaceChildren(...extra.map((x) => h('li', {}, h('strong', { text: x.title }), h('span', { class: 'coop-grow muted', text: x.text }))));
        clear(shared);
        shared.append(...p.items.map((item) => {
          const d = describeProgress(item);
          return h('li', {}, h('strong', { text: d.title }), h('span', { class: 'coop-grow muted', text: d.who }), h('span', { class: d.wrong ? 'coop-bad' : 'muted', text: d.result }));
        }));
        sharedNote.className = p.problem ? 'coop-lag' : 'muted';
        sharedNote.textContent = p.problem || (p.copy ? `Antes de mudar o seu save, guardamos uma cópia em ${p.copy}`
          : !p.ready ? 'Esperando o jogo dizer como está o seu mundo.' : p.items.length ? '' : 'Nada ainda. O que cada um fizer a partir de agora aparece aqui.');
      }

      if (!isHost && changed('rules', [room.options, state.support])) {
        rules.lastChild.replaceChildren(h('ul', { class: 'muted' }, ...describeRules(room.options, state.support).map((line) => h('li', { text: line }))));
      }

      if (changed('lines', room.lines)) {
        clear(chat);
        chat.append(...room.lines.map((l) => h('div', {}, l.who ? h('strong', { text: `${l.who}: ` }) : '', h('span', { class: l.who ? '' : 'muted', text: l.text }))));
        chat.scrollTop = chat.scrollHeight;
      }

      visit.disabled = !room.playing || Boolean(room.visitRefused);
      visit.title = room.visitRefused || 'Leva você e a sua companheira para perto do host';
      status.textContent = [
        isHost || !room.playing || !dividesCombat(state.support) ? '' : room.inRegion ? 'Você está na região do host: combate e loot divididos.' : 'Fora da região do host: aqui você joga sozinho.',
        isHost || !room.playing || !room.visitRefused ? '' : `Ir até o host: ${room.visitRefused}`,
        room.problem ? `${room.playing ? 'O jogo recusou' : 'Ainda não deu para entrar na partida'}: ${room.problem}` : '',
      ].filter(Boolean).join(' ');
    },
  };
}

// Devolve o que deu errado, em uma frase.
async function copyLink() {
  try {
    const { url } = await rpc.request('coop/link');
    await navigator.clipboard.writeText(url);
    toast('Link copiado: mande só para quem vai jogar.', 'info');
    return '';
  } catch (error) {
    return errorMessage(error);
  }
}

function ask(text, method, peer) {
  return h('li', {}, h('strong', { class: 'coop-grow', text }),
    button('Aceitar', () => call(method, { peer, accept: true }), 'primary'), button('Recusar', () => call(method, { peer, accept: false })));
}

function player(p, isHost) {
  const lag = p.self ? '' : !p.connected ? 'sem resposta' : `${p.rttMs} ms${p.loss > 0.02 ? `, ${Math.round(p.loss * 100)}% de perda` : ''}`;
  return h('li', {}, h('strong', { text: p.self ? `${p.name} (você)` : p.name }),
    h('span', { class: `coop-grow ${p.problem ? 'coop-lag' : 'muted'}`, text: p.problem || describePlayer(p) }),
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
  return h('div', {}, h('h2', { text: `Sua cópia: ${o.name || 'loot'}` }), h('ul', { class: 'coop-list' }, ...rows.map((r) => r.el)),
    h('div', { class: 'coop-row' }, button('Pegar os marcados', () => {
      const items = rows.filter((r) => r.check.checked).map((r) => r.item);
      if (items.length) call('coop/take', { key: o.object.key, id: o.object.id, items });
    }, 'primary')));
}

const saveRule = (patch) => saveSettings({ options: { ...state.settings.options, ...patch } });
const choiceRow = (c) => setRow(c.label, c.hint, select({ options: c.options.map((x) => [x.value, x.text]), value: chosen(c, state.settings.options), label: c.label, onChange: (v) => saveRule({ [c.key]: v }) }));

// Quem o inimigo ataca e a dificuldade: à vista, sem abrir as outras regras.
const fightFields = () => choicesFor(state.support).filter((c) => c.fight).map(choiceRow);

// As regras que têm efeito no jogo aberto. Valem ao abrir a sala e podem mudar com ela aberta.
function ruleFields() {
  const save = saveRule;
  const o = state.settings.options;
  const check = (key, label, hint = '') => toggleRow(label, hint, o[key], (on) => save({ [key]: on }));
  const number = (key, label, hint, min, max, step) => {
    const input = h('input', { type: 'number', class: 'input', min, max, step, value: o[key], attrs: { 'aria-label': label }, onchange: () => save({ [key]: Math.min(max, Math.max(min, Number(input.value) || min)) }) });
    return setRow(label, hint, input);
  };
  const visit = check('askBeforeVisit', 'Perguntar antes de alguém vir até mim');
  if (!dividesCombat(state.support)) return [visit];
  const life = () => {
    const label = 'Vida extra dos inimigos';
    const input = h('input', { type: 'number', class: 'input', min: -50, max: 400, step: 5, value: extraLife(o.foeLife), placeholder: 'Automática', attrs: { 'aria-label': label }, onchange: () => save({ foeLife: lifeOf(input.value) }) });
    return setRow(label, 'Em %, igual para todos. Vazio: cresce com o número de pessoas, e mais nos chefes', input);
  };
  return [...choicesFor(state.support).filter((c) => !c.fight).map(choiceRow),
    check('friendlyFire', 'Fogo amigo'), visit,
    number('playerDamage', 'Dano dos convidados', '1 é o normal', 0.1, 5, 0.1), number('enemyDamage', 'Dano dos inimigos nos convidados', '1 é o normal', 0, 5, 0.1),
    ...(state.support && state.support.foeHealth ? [life()] : []),
    number('fallenSeconds', 'Tempo caído até desistir', 'Em segundos', 10, 600, 5)];
}
