// Painel "Criar mod": da conversa ao mod funcionando no jogo. À esquerda, a conversa e os passos da IA; à direita, a pergunta, o
// cartão a aprovar ou o andamento do mod aberto (código, ensaio, jogo, "funcionou?" e versões). RPCs mod/* (README, Ponte JS ↔ .NET).
// Nada roda sem clique: depois de uma correção, ensaiar e rodar são botões.

import * as rpc from './rpc.js';
import { state, on } from './state.js';
import { icons } from './icons.js';
import { h, clear, dirname, plural, storageGet, storageSet } from './util.js';
import * as dialogs from './dialogs.js';
import * as editor from './editor.js';
import * as panels from './panels.js';
import * as project from './project.js';
import { composer, stepLog, reportError } from './agent-ui.js';
import { withConsent } from './mod-safety.js';
import { recommendationText } from './mod-models.js';

const WORKING = {
  conversa: 'A IA está lendo o pedido…',
  criacao: 'Criando o projeto…',
  codigo: 'A IA está escrevendo e compilando…',
  ensaio: 'Ensaiando no jogo simulado…',
  inicio: 'Iniciando no jogo…',
  versao: 'Trocando a versão…',
};
const FOLDER_KEY = 'mb.newProjectParent';

let ui = null;
let current = null;
/** Uma ação esperando resposta (antes de o .NET avisar que começou). */
let pending = false;
let shownDirectory = null;

export function buildModPanel() {
  const log = stepLog('Descreva o mod: "quero um vendedor de poções que só aparece à noite". A IA pergunta o que faltar (até três perguntas) '
    + 'e mostra um cartão com o que o mod faz e o que não dá para fazer naquele jogo. Você aprova antes de ela escrever.');
  const game = h('select', { class: 'input', title: 'Jogo do mod', attrs: { 'aria-label': 'Jogo do mod' } }, h('option', { value: '', text: 'Qualquer jogo' }));
  const box = composer({ key: 'mod', placeholder: 'Que mod você quer?', extras: [game], onSend: send, onStop: stop });
  const view = h('div', { class: 'md-view' });
  const status = h('span', { class: 'md-status', attrs: { role: 'status' } });
  const newBtn = h('button', { type: 'button', class: 'btn small', text: 'Novo mod', onclick: () => act('mod/new') });
  const backBtn = h('button', { type: 'button', class: 'btn small', onclick: () => act('mod/cancel') });
  const el = h('div', { class: 'panel-view ag-panel' },
    h('div', { class: 'ag-left' }, log.el, box.el),
    h('div', { class: 'ag-right' }, h('div', { class: 'ag-bar' }, status, h('span', { class: 'ag-spacer' }), backBtn, newBtn), view));
  const tools = h('div', { class: 'tools' },
    h('button', { type: 'button', class: 'icon-btn', title: 'Limpar o registro', html: icons.trash, onclick: () => log.clear() }));

  ui = { log, box, game, view, status, newBtn, backBtn };
  rpc.on('mod/step', (step) => log.add(step));
  rpc.on('mod/changed', (next) => {
    current = next;
    render();
  });
  rpc.on('mod/files', async (change) => {
    await project.onExternalChanges(change);
    editor.scheduleProjectDiagnostics();
  });
  on('project', () => {
    const directory = state.project ? state.project.directory : null;
    if (directory !== shownDirectory) {
      shownDirectory = directory;
      refresh();
    }
  });
  on('settings', () => { if (current) refresh(); });
  render();
  return { el, tools, onShow: refresh };
}

async function refresh() {
  try {
    current = await rpc.request('mod/state');
  } catch (error) {
    reportError(ui.log, error);
  }

  render();
}

/** Um pedido mod/* que devolve o estado. Devolve falso se falhou ou se o usuário não aceitou o aviso. */
async function act(method, params) {
  if (pending) return false;
  pending = true;
  render();
  try {
    const next = await withConsent(() => rpc.request(method, params));
    if (next) current = next;
    return !!next;
  } catch (error) {
    reportError(ui.log, error);
    return false;
  } finally {
    pending = false;
    await refresh();
  }
}

/** A IA e o ensaio leem o disco: o que está só no editor ficaria de fora. */
async function saveFirst() {
  const dirty = editor.dirtyTabs().length;
  if (!dirty) return true;
  const save = await dialogs.confirmDialog({
    title: 'Salvar antes?',
    message: `Há ${plural(dirty, 'arquivo não salvo', 'arquivos não salvos')}. O mod é lido do disco.`,
    okLabel: 'Salvar tudo e continuar',
  });
  return save && (await editor.saveAll());
}

async function send({ prompt, profile, model }) {
  const s = current || {};
  if (s.directory) {
    if (!(await saveFirst())) return false;
    ui.log.add({ kind: 'user', text: prompt });
    return act('mod/fix', { text: prompt, profile, model });
  }

  ui.log.add({ kind: 'user', text: prompt });
  return s.question || s.card
    ? act('mod/answer', { text: prompt, profile, model })
    : act('mod/start', { request: prompt, game: ui.game.value, profile, model });
}

function answer(text) {
  ui.log.add({ kind: 'user', text });
  return act('mod/answer', { text });
}

async function stop() {
  try {
    current = await rpc.request('mod/stop');
  } catch (error) {
    reportError(ui.log, error);
  }

  render();
}

/** Ações do mod que podem chamar a IA: salva, confere o aceite do modelo online e manda o modelo escolhido. */
async function run(method) {
  if (!(await saveFirst())) return false;
  const choice = await ui.box.choice();
  return choice ? act(method, choice) : false;
}

async function pickFolder() {
  const folder = await rpc.request('dialog/pickFolder', { title: 'Onde criar o mod?', initialDirectory: parentFolder() || null });
  if (folder) storageSet(FOLDER_KEY, folder);
  render();
}

function parentFolder() {
  const recent = (state.settings.recentProjects || [])[0];
  return storageGet(FOLDER_KEY, recent ? dirname(recent) : '');
}

async function create() {
  if (pending) return;
  if (!parentFolder()) await pickFolder();
  const directory = parentFolder();
  const choice = directory && (await ui.box.choice());
  if (!choice) return;
  pending = true;
  render();
  let opened = false;
  try {
    opened = await project.openCreatedMod(() => rpc.request('mod/create', { directory, language: storageGet('mb.language', 'csharp') }));
  } finally {
    pending = false;
    await refresh();
  }

  if (opened) await act('mod/write', choice);
}

async function restore(version) {
  const ok = await dialogs.confirmDialog({
    title: 'Voltar a versão',
    message: `O código volta para a versão ${version.number} ("${version.title}"). O que está agora fica guardado na lista.`,
    okLabel: 'Voltar',
  });
  if (ok && (await saveFirst())) await act('mod/restore', { number: version.number });
}

async function worked() {
  if (!(await act('mod/worked'))) return;
  const info = state.project;
  if (info) await project.askActiveProject(info);
}

// ---------------------------------------------------------------- tela

function button(text, onclick, { primary = false, disabled = false, title = '' } = {}) {
  return h('button', { type: 'button', class: `btn small${primary ? ' primary' : ''}`, text, title, disabled, onclick });
}

function render() {
  const s = current || { games: [], versions: [] };
  const busy = pending || !!s.working;
  const talking = !s.directory;
  const first = talking && !s.question && !s.card;
  ui.box.set({
    busy: !!s.working && s.working !== 'criacao',
    blocked: s.enabled === false ? 'Desligado nas Configurações ("Criar mod conversando").' : pending && !s.working ? 'Um momento…' : null,
    placeholder: s.question ? 'Sua resposta (Ctrl+Enter envia)'
      : first ? 'Que mod você quer? (Ctrl+Enter envia)'
        : talking ? 'O que mudar no cartão? (Ctrl+Enter envia)'
          : 'O que você viu, ou o que quer mudar no mod? (Ctrl+Enter envia)',
  });

  if (ui.game.options.length !== s.games.length + 1) {
    const chosen = ui.game.value;
    clear(ui.game);
    ui.game.append(h('option', { value: '', text: 'Qualquer jogo' }), ...s.games.map((g) => h('option', { value: g.id, text: g.title })));
    ui.game.value = chosen;
  }

  ui.game.hidden = !first;
  ui.newBtn.hidden = first;
  ui.newBtn.disabled = busy;
  ui.backBtn.hidden = !(talking && s.openMod);
  ui.backBtn.textContent = `Voltar para "${s.openMod || ''}"`;
  ui.backBtn.disabled = busy;
  ui.status.textContent = s.working ? WORKING[s.working] || 'Trabalhando…'
    : s.playing ? 'Rodando no jogo' : talking ? '' : s.worked ? 'Funcionando' : '';

  clear(ui.view);
  if (s.directory) renderMod(s, busy);
  else if (s.question) renderQuestion(s.question, busy);
  else if (s.card) renderCard(s.card, busy);
  else renderIntro();
}

function renderIntro() {
  ui.view.append(
    h('h3', { text: 'Como funciona' }),
    h('ol', { class: 'md-how' },
      h('li', { text: 'Você descreve o mod e aprova o cartão.' }),
      h('li', { text: 'A IA parte do exemplo mais parecido, escreve e compila.' }),
      h('li', { text: 'O ensaio roda no jogo simulado, sem encostar no seu save.' }),
      h('li', { text: 'Você roda no jogo. Se der erro, a IA corrige, e você roda de novo.' })),
    h('p', { class: 'muted', text: recommendationText() }));
}

function renderQuestion(question, busy) {
  ui.view.append(
    h('p', { class: 'muted', text: `Pergunta ${question.number} de até ${question.max}` }),
    h('p', { class: 'md-question', text: question.text }),
    h('div', { class: 'md-actions' }, question.options.map((o) => button(o, () => answer(o), { disabled: busy }))),
    h('p', { class: 'muted', text: question.options.length ? 'Ou escreva outra resposta ao lado.' : 'Escreva a resposta ao lado.' }));
}

function cardBody(card) {
  return [
    h('p', { text: card.summary }),
    h('h4', { text: 'O que ele faz' }),
    h('ul', null, card.does.map((d) => h('li', { text: d }))),
    card.cannotDo.length ? h('h4', { text: `O que não dá para fazer no ${card.gameTitle}` }) : null,
    card.cannotDo.length ? h('ul', { class: 'md-limits' }, card.cannotDo.map((l) => h('li', null, l.what, l.why ? h('span', { class: 'muted', text: ` (${l.why})` }) : null))) : null,
  ];
}

function languageField(busy) {
  const select = dialogs.languageSelect(storageGet('mb.language', 'csharp'));
  select.disabled = busy;
  select.addEventListener('change', () => {
    storageSet('mb.language', select.value);
    render();
  });
  return h('label', { class: 'field' }, h('span', { class: 'field-label', text: 'Linguagem' }), select);
}

function renderCard(card, busy) {
  const folder = parentFolder();
  ui.view.append(...[
    h('div', { class: 'md-title' }, h('h3', { text: card.name }), h('span', { class: 'badge', text: card.gameTitle })),
    ...cardBody(card),
    h('p', { class: 'muted', text: card.exampleName && storageGet('mb.language', 'csharp') === 'csharp' ? `Parte do exemplo "${card.exampleName}".` : card.exampleName ? 'Parte de um projeto vazio: o exemplo parecido é em C#.' : 'Parte de um projeto vazio: nenhum exemplo se parece.' }),
    h('p', { class: 'muted', text: card.live ? 'Conferido com o jogo conectado agora.' : `Conferido com o que o ModBridge sabe fazer no ${card.gameTitle}.` }),
    card.canBuild
      ? h('div', { class: 'md-folder' },
        h('span', { class: 'ellipsis', title: folder, text: folder ? `Pasta: ${folder}` : 'Nenhuma pasta escolhida' }),
        h('button', { type: 'button', class: 'link-btn', text: 'Trocar…', disabled: busy, onclick: () => pickFolder().catch((e) => reportError(ui.log, e)) }))
      : h('p', { class: 'cd-bad', text: `O ModBridge ainda não funciona no ${card.gameTitle}: este mod não pode ser montado.` }),
    card.canBuild ? languageField(busy) : null,
    h('div', { class: 'md-actions' },
      button('Criar este mod', create, { primary: true, disabled: busy || !card.canBuild })),
    h('p', { class: 'muted', text: 'Para mudar algo, escreva ao lado.' }),
  ].filter(Boolean));
}

function renderMod(s, busy) {
  const written = s.versions.length > 1;
  const inGame = s.playing || s.played;
  const step = (title, done, text, ...actions) => h('section', { class: `md-step${done ? ' done' : ''}` },
    h('h4', null, h('span', { class: 'md-mark', text: done ? '✓' : '·' }), title),
    text ? h('p', { class: 'muted', text }) : null,
    h('div', { class: 'md-actions' }, actions));

  ui.view.append(...[
    h('div', { class: 'md-title' }, h('h3', { text: s.card.name }), h('span', { class: 'badge', text: s.card.gameTitle })),
    s.active ? h('p', { class: 'bl-warn', text: 'Este mod é o projeto ativo e roda sozinho quando o jogo conecta. Para a IA mexer nele, tire-o de projeto ativo.' }) : null,
    h('details', null, h('summary', { text: 'O cartão' }), cardBody(s.card)),
    step('Código', written,
      written ? null : 'O projeto está criado. A IA ainda não escreveu o mod.',
      written ? null : button('Escrever com a IA', () => run('mod/write'), { primary: true, disabled: busy }),
      button('Ver no Programar', () => panels.showCoding(), { title: 'As propostas que não compilaram e o desfazer ficam lá' })),
    step('Ensaio', s.rehearsed, 'Roda alguns segundos no jogo simulado. O seu save não é tocado.',
      button(s.rehearsed ? 'Ensaiar de novo' : 'Ensaiar', () => run('mod/rehearse'), { primary: written && !s.rehearsed, disabled: busy || !written })),
    step(`No ${s.card.gameTitle}`, s.worked, s.playing ? 'Rodando agora. Se der erro, o mod para e a IA corrige.' : 'Roda no jogo aberto, com o seu mundo.',
      s.playing
        ? button('Parar', stop)
        : button(s.played ? 'Rodar de novo' : 'Rodar no jogo', () => run('mod/play'), { primary: s.rehearsed && !s.worked, disabled: busy || !written })),
    s.fixes ? h('p', { class: 'muted', text: `Correções automáticas: ${s.fixes} de ${s.maxFixes}.` }) : null,
    inGame && !s.worked && !s.working ? h('section', { class: 'md-ask' },
      h('h4', { text: 'Funcionou como você queria?' }),
      h('div', { class: 'md-actions' },
        button('Funcionou', worked, { primary: true, disabled: busy }),
        button('Não', () => {
          ui.log.add({ kind: 'status', text: 'Conte o que você viu no jogo e o que esperava ver.' });
          ui.box.focus();
        }, { disabled: busy }))) : null,
    s.report ? renderReport(s) : null,
    renderVersions(s, busy),
  ].filter(Boolean));
}

function renderReport(s) {
  const r = s.report;
  const events = Object.entries(r.events || {});
  return h('details', { open: r.errors.length > 0 },
    h('summary', { class: r.errors.length ? 'cd-bad' : '', text: `O que aconteceu ${s.reportFrom}: ${r.errors.length ? plural(r.errors.length, 'erro') : 'sem erros'}` }),
    r.tests.length ? h('p', { class: 'muted', text: `Testes: ${r.tests.join('; ')}.` }) : null,
    r.errors.length ? h('ul', { class: 'md-errors' }, r.errors.map((e) => h('li', { text: e }))) : null,
    events.length ? h('p', { class: 'muted', text: `Eventos: ${events.map(([type, n]) => `${type} (${n})`).join(', ')}.` }) : null,
    r.log.length ? h('pre', { class: 'ag-detail', text: r.log.join('\n') }) : null);
}

function renderVersions(s, busy) {
  return h('section', { class: 'md-versions' },
    h('h4', { text: 'Versões' }),
    s.versions.length && !s.currentVersion ? h('p', { class: 'muted', text: 'Há mudanças suas que ainda não são versão. Elas são guardadas antes de qualquer troca.' }) : null,
    s.versions.map((v) => h('div', { class: 'md-version' },
      h('b', { text: String(v.number) }),
      h('span', { class: 'ellipsis', title: v.title, text: v.title }),
      h('span', { class: 'muted', text: new Date(v.createdAt).toLocaleString('pt-BR', { dateStyle: 'short', timeStyle: 'short' }) }),
      v.number === s.currentVersion
        ? h('span', { class: 'badge', text: 'atual' })
        : button('Voltar para esta', () => restore(v), { disabled: busy }))));
}
