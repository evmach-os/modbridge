// Os mods que o ModBridge baixa (connectors/*): o que cada jogo tem, preparar, atualizar e voltar. Usado pela tela Jogar.
// As notas de uma versão vêm de fora: viram só texto, nunca HTML nem link.

import * as rpc from './rpc.js';
import { h, errorMessage } from './util.js';
import { setRow } from './ui.js';
import * as dialogs from './dialogs.js';
import { megabytes, parseNotes } from './update-notes.js';
import { connectorState } from './connector-rules.js';

let now = null;
const listeners = new Set();

const set = (next) => { now = next; listeners.forEach((listener) => listener()); };
rpc.on('connectors/changed', set);

/** Lê de novo; sem resposta, fica o que já se sabia. */
export const loadConnectors = () => rpc.request('connectors/state').then((next) => { now = next; }).catch(() => {});

/** Chama a cada mudança (progresso, versão nova). Devolve como parar. */
export function onConnectors(listener) {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

/** O conector de um jogo, ou nulo. */
export const connectorOf = (gameId) => (now ? now.games.find((g) => g.gameId === gameId) : null) || null;

/** Os jogos da lista que este ModBridge ainda não sabe mostrar: cartões só com o motivo. */
export const unknownGames = (known) => (now ? now.games : []).filter((g) => g.whyNot && !known.includes(g.gameId))
  .map((g) => ({ gameId: g.gameId, displayName: g.name, status: null, install: { state: 'needsModBridge', message: g.whyNot, targets: [] } }));

const button = (text, onclick, { primary = false, disabled = false } = {}) => h('button', { type: 'button', class: `btn${primary ? ' primary' : ''}`, text, disabled, onclick });

async function run(method, gameId) {
  try {
    const result = await rpc.request(method, { gameId });
    dialogs.toast(result.message, result.success ? 'success' : 'error', 7000);
    return result.success;
  } catch (error) {
    dialogs.toast(errorMessage(error), 'error', 8000);
    return false;
  }
}

const progress = (con) => {
  const downloading = con.phase === 'downloading';
  const text = !downloading ? 'Pondo no lugar…' : con.total ? `Baixando: ${megabytes(con.done)} de ${megabytes(con.total)}` : 'Baixando…';
  return setRow('Preparando o mod', h('span', { attrs: { role: 'status' }, text }), [
    h('progress', { value: downloading ? con.done : null, max: con.total || 1, attrs: { 'aria-label': 'Download do mod' } }),
    downloading ? button('Cancelar', () => rpc.request('connectors/cancel', { gameId: con.gameId }).catch(() => {})) : null,
  ]);
};

const offline = () => (now && now.offline ? h('p', { class: 'muted small', text: `A lista de mods não foi conferida agora: ${now.offline}` }) : null);
const failed = (con) => (con.error && con.phase === 'idle' ? h('p', { class: 'error-text', attrs: { role: 'alert' }, text: con.error }) : null);

/** A tela de um jogo achado, sem o mod: o que vai ser baixado e um botão. `done()` depois que ele chega. */
export function prepareBody(con, inst, done, running) {
  const ready = !!con.offer;
  return [
    h('p', { text: inst.state === 'loaderMissing' ? inst.message : 'O jogo está neste computador. Falta o mod do ModBridge para ele.' }),
    failed(con),
    con.phase !== 'idle' ? progress(con) : ready ? null : h('p', { class: 'muted', text: con.whyNot || 'O mod ainda não está na lista.' }),
    offline(),
    con.phase !== 'idle' ? null : h('div', { class: 'play-launch' },
      ready ? button(`Preparar (${megabytes(con.size)})`, async () => { if (await run('connectors/prepare', con.gameId)) done(); }, { primary: true, disabled: running })
        : button('Procurar de novo', () => rpc.request('connectors/check').then(set).catch(() => {}), { primary: true, disabled: !!(now && now.checking) })),
    ready ? h('p', { class: 'muted small', text: running ? 'Feche o jogo antes.' : `Versão ${con.offer}. Só baixa o mod: nada muda no jogo até você instalar.` }) : null,
  ];
}

/** Num jogo que já tem o mod: a versão nova, o progresso ou a falha. */
export function connectorNote(con, inst, done, running) {
  if (!con) return null;
  if (con.phase !== 'idle') return progress(con);
  const state = connectorState(con, inst);
  return [
    failed(con),
    state !== 'update' ? null : setRow(`Mod ${con.offer} disponível`, running ? 'Feche o jogo para trocar. Até lá, o que está nele continua valendo' : 'O mod que está no jogo continua valendo até você trocar', [
      con.notes ? button('O que mudou', () => showNotes(con)) : null,
      button(`Atualizar (${megabytes(con.size)})`, async () => { await run('connectors/prepare', con.gameId); done(); }, { disabled: running }),
    ]),
  ];
}

const showNotes = (con) => dialogs.modal({
  title: `Mod ${con.offer}`, width: 620, cancelValue: false, buttons: [{ label: 'Fechar', value: false }],
  body: h('div', { class: 'update-notes' }, parseNotes(con.notes).map((part) => h('p', { class: `note-${part.kind}`, text: part.text }))),
});

/** Para "Detalhes e manutenção": a versão, procurar outra e voltar. Nulo se não há o que dizer. */
export function connectorDetails(con, done, running) {
  if (!con || con.phase !== 'idle' || (!con.installed && !con.development)) return null;
  const back = async () => {
    const ok = await dialogs.confirmDialog({
      title: `Voltar para o mod ${con.previous}?`, okLabel: 'Voltar', message: `O mod ${con.installed} fica guardado, e os seus saves e escolhas não mudam. Não precisa de internet.`,
    });
    if (ok) {
      await run('connectors/back', con.gameId);
      done();
    }
  };
  return [
    setRow('Versão do mod', con.development ? 'Compilado neste computador' : con.installed, con.development ? null
      : button(now.checking ? 'Conferindo…' : 'Ver se há versão nova', () => rpc.request('connectors/check').then(set).catch(() => {}), { disabled: now.checking })),
    con.previous ? setRow('Voltar para a versão anterior', running ? 'Feche o jogo antes' : `A ${con.previous} está guardada`, button('Voltar', back, { disabled: running })) : null,
    offline(),
  ];
}
