// Painel "Blender": a IA modela no Blender aberto e o usuário acompanha. Achar/abrir o Blender, instalar o add-on, conversar
// (com a IA em uso no projeto), passos em tempo real, viewport, pausar, parar, desfazer, salvar e "Enviar ao jogo".
// RPCs blender/* (README, Ponte JS ↔ .NET). Python livre: desligado por padrão; ligado, cada código é mostrado antes.

import * as rpc from './rpc.js';
import { on } from './state.js';
import { icons } from './icons.js';
import { h, clear, errorMessage, storageGet, storageSet } from './util.js';
import * as dialogs from './dialogs.js';
import { composer, stepLog, reportError } from './agent-ui.js';
import * as mesh from './blender-mesh.js';
import * as motion from './blender-motion.js';

export const BLENDER_ICON =
  '<svg class="icon" viewBox="0 0 16 16" width="16" height="16" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linecap="round" '
  + 'stroke-linejoin="round" aria-hidden="true"><path d="M8 1.8 13.5 5v6L8 14.2 2.5 11V5z"/><path d="M2.5 5 8 8.2 13.5 5M8 8.2v6"/></svg>';

const GLB_FILTER = [{ name: 'Modelos 3D (glb, gltf, obj, fbx, stl)', extensions: ['glb', 'gltf', 'obj', 'fbx', 'stl'] }];
const BLEND_FILTER = [{ name: 'Blender (.blend)', extensions: ['blend'] }];
const BONES = ['cabeca', 'pescoco', 'peito', 'cintura', 'quadril', 'mao_direita', 'mao_esquerda'];

let hooks = { isActive: () => false };
let ui = null;
let current = null;
/** Ação de conexão em andamento (texto), para o botão não ser clicado duas vezes. */
let doing = null;
/** Esperando o usuário clicar em "Conectar ao Studio" dentro do Blender. */
let waiting = false;
let sending = null;
/** Geração 3D em andamento: {text, fraction}, ou nulo. Corre à parte: dá para continuar modelando. */
let generating = null;
/** Extração de movimento em andamento: {text, fraction}, ou nulo. Também corre à parte. */
let extracting = null;
let viewTimer = 0;

export function buildBlenderPanel(panelHooks) {
  hooks = { ...hooks, ...panelHooks };
  const log = stepLog('Conecte ao Blender e peça: "crie uma guerreira de cabelo ruivo com o traje técnico", "deixe-a mais alta", '
    + '"ponha um chapéu preto". Cada passo aparece no Blender e aqui, e dá para desfazer. '
    + 'Para um objeto detalhado, use "Gerar modelo 3D…".');
  const shareView = h('input', { type: 'checkbox', checked: storageGet('mb.blenderView', true) !== false, onchange: (e) => storageSet('mb.blenderView', e.target.checked) });
  // De propósito não é lembrado: volta desligado a cada abertura do Studio.
  const allowPython = h('input', { type: 'checkbox', checked: false, onchange: onPythonToggle });
  const box = composer({
    key: 'blender',
    placeholder: 'O que modelar? (Ctrl+Enter envia)',
    extras: [
      h('label', { class: 'ag-check', title: 'O modelo recebe a imagem do viewport (só os que enxergam). Num modelo online, ela sai do computador.' }, shareView, 'Mostrar o viewport à IA'),
      h('label', { class: 'ag-check', title: 'Deixa a IA propor código Python (bpy). Cada código aparece inteiro para você aprovar antes de rodar.' }, allowPython, 'Permitir Python'),
    ],
    onSend: send,
    onStop: stop,
  });
  const bar = h('div', { class: 'ag-bar bl-bar' });
  const view = h('div', { class: 'bl-view' });
  const actions = h('div', { class: 'bl-actions' });
  const avatars = h('div', { class: 'bl-avatars' });
  const el = h('div', { class: 'panel-view ag-panel' },
    h('div', { class: 'ag-left' }, bar, log.el, box.el),
    h('div', { class: 'ag-right' }, view, actions, avatars));
  const tools = h('div', { class: 'tools' },
    h('button', { type: 'button', class: 'icon-btn', title: 'Atualizar', html: icons.refresh, onclick: () => refresh(true) }));

  ui = { log, box, bar, view, actions, avatars, shareView, allowPython, image: null };
  rpc.on('blender/step', (step) => {
    log.add(step);
    if (step.kind === 'tool' || step.kind === 'done') scheduleView();
  });
  rpc.on('blender/changed', () => refresh(false));
  rpc.on('blender/pythonAsk', askPython);
  rpc.on('blender/meshAsk', (ask) => mesh.answerAsk(ask, ui.log));
  rpc.on('blender/meshAskClosed', mesh.closeAsk);
  rpc.on('blender/meshProgress', (p) => {
    generating = p;
    renderActions();
  });
  rpc.on('blender/motionProgress', (p) => {
    extracting = p;
    renderActions();
  });
  rpc.on('blender/sendProgress', (p) => {
    sending = p;
    renderActions();
    // As etapas do Blender já entram no registro por blender/step.
    if (!p.text.startsWith('Blender: ')) log.add({ kind: 'status', text: `${p.step} de ${p.total}: ${p.text}` });
  });
  on('games', () => { if (hooks.isActive()) refresh(false); });
  render();
  return { el, tools, onShow: () => refresh(true) };
}

async function refresh(withView) {
  try {
    current = await rpc.request('blender/state');
    generating = current.mesh;
    extracting = current.motion;
  } catch (error) {
    reportError(ui.log, error);
  }

  render();
  if (withView) scheduleView();
}

// ---------------------------------------------------------------- conexão

async function act(label, method, params) {
  if (doing) return;
  doing = label;
  render();
  try {
    current = await rpc.request(method, params);
  } catch (error) {
    dialogs.errorDialog('Blender', errorMessage(error));
  } finally {
    doing = null;
    waiting = false;
    render();
    scheduleView();
  }
}

async function chooseBlender() {
  const picked = await rpc.request('dialog/pickFile', { title: 'Escolha o blender.exe', filters: [{ name: 'Blender', extensions: ['exe'] }] });
  if (picked && picked.path) await act('Conferindo…', 'blender/choose', { path: picked.path });
}

async function openFile() {
  const picked = await rpc.request('dialog/pickFile', { title: 'Abrir um .blend', filters: BLEND_FILTER });
  if (picked && picked.path) await act('Abrindo o Blender…', 'blender/open', { file: picked.path });
}

function connectOpen() {
  waiting = true;
  act('No Blender: tecla N no viewport › ModBridge › "Conectar ao Studio".', 'blender/connect');
}

async function installAddon(install) {
  const ok = await dialogs.confirmDialog({
    title: 'Instalar o add-on no Blender',
    message: `O add-on "ModBridge ao vivo" entra no Blender ${install.version} (extensões do usuário). Ele só aceita conexões deste computador, `
      + 'com uma chave nova por sessão. É preciso para conectar a um Blender que você já abriu; o que o Studio abre não precisa.',
    okLabel: 'Instalar',
  });
  if (ok) await act('Instalando o add-on…', 'blender/installAddon');
}

function button(text, onclick, { title = '', disabled = false, primary = false } = {}) {
  return h('button', { type: 'button', class: `btn small${primary ? ' primary' : ''}`, text, title, disabled, onclick });
}

function renderBar() {
  const s = current;
  clear(ui.bar);
  if (!s) return;
  if (doing) {
    ui.bar.append(h('span', { class: 'bl-dot wait' }), h('span', { text: doing }));
    if (waiting) ui.bar.append(h('span', { class: 'ag-spacer' }), button('Cancelar', () => rpc.request('blender/disconnect').catch(() => {})));
    return;
  }

  if (s.connected) {
    ui.bar.append(
      h('span', { class: `bl-dot${s.paused ? ' wait' : ' on'}` }),
      h('span', { class: 'bl-status', text: `Blender ${s.version}${s.paused ? ' (pausado)' : ''}` }),
      h('span', { class: 'ag-spacer' }),
      button(s.paused ? 'Continuar' : 'Pausar', () => act(s.paused ? 'Continuando…' : 'Pausando…', 'blender/pause', { paused: !s.paused })),
      button('Parar', stop, { title: 'Para na hora o que estiver rodando no Blender' }),
      button('Desfazer', () => operation('desfazer'), { title: 'Desfaz a última operação no Blender (o Ctrl+Z dele)', disabled: s.busy }),
      button('Desconectar', () => act('Desconectando…', 'blender/disconnect'), { title: 'O Blender continua aberto' }));
    return;
  }

  const install = (s.installs || [])[0];
  if (!install) {
    ui.bar.append(h('span', { class: 'bl-dot' }),
      h('span', { text: 'Blender não encontrado. Instale com "winget install BlenderFoundation.Blender" ou' }),
      h('button', { type: 'button', class: 'link-btn', text: 'escolha o blender.exe…', onclick: chooseBlender }));
    return;
  }

  const outdated = install.addonVersion && s.addonVersion && install.addonVersion !== s.addonVersion;
  ui.bar.append(
    h('span', { class: 'bl-dot' }),
    h('span', { class: 'bl-status', text: `Blender ${install.version}`, title: install.path }),
    h('button', { type: 'button', class: 'link-btn', text: 'trocar…', onclick: chooseBlender }),
    h('span', { class: 'ag-spacer' }),
    button('Abrir o Blender', () => act('Abrindo o Blender…', 'blender/open', { file: null }), { primary: true }),
    button('Abrir um .blend…', openFile),
    install.addonVersion && !outdated
      ? button('Conectar a um aberto', connectOpen)
      : button(outdated ? 'Atualizar o add-on' : 'Instalar o add-on', () => installAddon(install)));
  if (!install.hasMpfb) {
    ui.bar.append(h('div', { class: 'bl-warn', text: 'Falta a extensão MPFB2 neste Blender: em Editar › Preferências › Obter extensões, procure "MPFB". Sem ela não dá para criar personagens.' }));
  }
}

// ---------------------------------------------------------------- pedido, Python e parada

async function send({ prompt, model }) {
  ui.log.add({ kind: 'user', text: prompt });
  current = { ...current, busy: true };
  render();
  try {
    current = await rpc.request('blender/run', { prompt, model, shareView: ui.shareView.checked, allowPython: ui.allowPython.checked });
    return true;
  } catch (error) {
    reportError(ui.log, error);
    await refresh(false);
    return false;
  } finally {
    render();
    scheduleView();
  }
}

async function stop() {
  try {
    current = await rpc.request('blender/stop');
  } catch (error) {
    reportError(ui.log, error);
  }

  render();
}

async function onPythonToggle(event) {
  if (!event.target.checked) return;
  event.target.checked = await dialogs.confirmDialog({
    title: 'Permitir Python livre?',
    message: 'Um código Python no Blender pode fazer tudo o que você faz no computador: ler, gravar e apagar arquivos, usar a internet. '
      + 'Com isto ligado, a IA pode propor código, e cada um aparece inteiro para você aprovar antes de rodar. A opção volta desligada na próxima abertura.',
    okLabel: 'Permitir com aprovação',
    danger: true,
  });
}

async function askPython({ id, code }) {
  const approved = await dialogs.modal({
    title: 'A IA quer rodar este código no Blender',
    body: h('div', null,
      h('p', { class: 'modal-message', text: 'Leia antes de aprovar. Se não entender o que ele faz, recuse: a IA tenta de outro jeito.' }),
      h('pre', { class: 'bl-code', text: code, attrs: { tabindex: '0' } })),
    buttons: [{ label: 'Recusar', value: false, primary: true }, { label: 'Rodar este código', value: true, danger: true }],
    cancelValue: false,
    width: 760,
  });
  ui.log.add({ kind: 'status', text: approved ? 'Você aprovou o código Python.' : 'Você recusou o código Python.', detail: code });
  rpc.request('blender/pythonAnswer', { id, approved: approved === true }).catch(() => {});
}

// ---------------------------------------------------------------- viewport

function scheduleView() {
  clearTimeout(viewTimer);
  viewTimer = setTimeout(capture, 250);
}

async function capture() {
  const connected = !!(current && current.connected);
  if (!connected) ui.image = null;
  if (connected && !current.paused && hooks.isActive()) {
    try {
      ui.image = (await rpc.request('blender/capture')).dataUrl;
    } catch {
      // Parado ou desconectado no meio: fica a imagem anterior.
    }
  }

  renderView();
}

function renderView() {
  clear(ui.view);
  const connected = !!(current && current.connected);
  if (ui.image && connected) {
    ui.view.append(h('img', { src: ui.image, alt: 'Viewport do Blender' }),
      h('button', { type: 'button', class: 'icon-btn bl-refresh', title: 'Atualizar a imagem', html: icons.refresh, onclick: () => scheduleView() }));
  } else {
    ui.view.append(h('p', { class: 'muted', text: connected ? 'Carregando o viewport…' : 'O viewport do Blender aparece aqui.' }));
  }
}

/** Uma operação do painel. Devolve o resultado, ou nulo se falhou (já avisado). O erro "existe" sobe para quem chamou. */
async function operation(op, args) {
  try {
    const result = await rpc.request('blender/operation', { op, args: args || {} });
    scheduleView();
    return result;
  } catch (error) {
    if (error.code === 'existe') throw error;
    dialogs.errorDialog('Blender', errorMessage(error));
    return null;
  }
}

// ---------------------------------------------------------------- arquivos

/** Salva com um nome novo. Um .blend que já existe só é substituído depois de confirmar. */
async function saveBlend() {
  const picked = await rpc.request('dialog/saveFile', { title: 'Salvar o .blend', defaultName: 'personagem.blend', filters: BLEND_FILTER });
  if (!picked || !picked.path) return;
  let done = null;
  try {
    done = await operation('salvar', { caminho: picked.path });
  } catch {
    const ok = await dialogs.confirmDialog({
      title: 'Substituir o arquivo?',
      message: `${picked.path} já existe. O conteúdo atual dele será perdido.`,
      okLabel: 'Substituir',
      danger: true,
    });
    if (ok) done = await operation('salvar', { caminho: picked.path, confirmado: true });
  }

  if (done) dialogs.toast(`Salvo em ${picked.path}`, 'success');
}

function field(label, input) {
  return h('label', { class: 'field' }, h('span', { class: 'field-label', text: label }), input);
}

/** Malha de fora presa a um osso. Autor, licença e permissão vão para os créditos do avatar. */
async function importMesh() {
  const picked = await rpc.request('dialog/pickFile', { title: 'Importar um modelo 3D', filters: GLB_FILTER });
  if (!picked || !picked.path) return;
  const bone = h('select', { class: 'input' }, h('option', { value: '', text: 'Solto na cena (não vai para o jogo)' }),
    BONES.map((b) => h('option', { value: b, text: b.replace('_', ' ') })));
  const author = h('input', { type: 'text', class: 'input' });
  const license = h('input', { type: 'text', class: 'input', placeholder: 'ex.: CC BY 4.0' });
  const free = h('input', { type: 'checkbox' });
  const ok = await dialogs.modal({
    title: 'Importar modelo',
    body: h('div', null, field('Prender em', bone), field('Autor do modelo', author), field('Licença', license),
      h('label', { class: 'ag-check' }, free, 'A licença permite distribuir'),
      h('p', { class: 'modal-detail', text: 'Sem autor, licença e permissão, o avatar fica marcado como "não distribuir".' })),
    buttons: [{ label: 'Importar', value: true, primary: true }, { label: 'Cancelar', value: false }],
    cancelValue: false,
    width: 460,
  });
  if (ok) {
    await operation('importar_malha', {
      caminho: picked.path, osso: bone.value, autor: author.value.trim(), licenca: license.value.trim(), redistribuir: free.checked,
    });
  }
}

// ---------------------------------------------------------------- enviar ao jogo

async function sendToGame() {
  const scene = await operation('estado');
  if (!scene) return;
  const people = scene.personagens || [];
  if (!people.length) {
    dialogs.errorDialog(`Enviar para o ${current.game}`, 'Não há personagem na cena: peça à IA para criar um.');
    return;
  }

  const who = h('select', { class: 'input' }, people.map((p) => h('option', { value: p.nome, text: p.nome })));
  who.value = people[people.length - 1].nome;
  const name = h('input', { type: 'text', class: 'input', value: who.value });
  const neutral = h('p', { class: 'modal-detail', text: 'Este personagem está sem roupa escolhida: vai com o macacão neutro.' });
  const sync = () => {
    neutral.hidden = !!(people.find((p) => p.nome === who.value) || {}).roupa;
  };
  who.addEventListener('change', () => { name.value = who.value; sync(); });
  sync();
  const draft = h('input', { type: 'checkbox' });
  const ok = await dialogs.modal({
    title: `Enviar para o ${current.game}`,
    body: h('div', null, field('Personagem', who), field('Nome na lista de aparência', name),
      h('label', { class: 'ag-check' }, draft, 'Rascunho (texturas menores, mais rápido)'),
      neutral,
      current.gameRunning ? h('p', { class: 'bl-warn', text: 'O jogo está aberto. O avatar será gerado e guardado, mas só entra no jogo depois de fechá-lo e clicar em "Copiar para o jogo".' }) : null,
      h('p', { class: 'modal-detail', text: 'Gera o .nif e as texturas e acrescenta o avatar ao ModBridge.esp. Mandar de novo com o mesmo nome atualiza o avatar.' })),
    buttons: [{ label: 'Enviar', value: true, primary: true }, { label: 'Cancelar', value: false }],
    cancelValue: false,
    width: 480,
  });
  if (!ok) return;
  await runSend(`Enviar para o ${current.game}`, 'blender/send', { character: who.value, name: name.value, draft: draft.checked });
}

async function runSend(title, method, params) {
  sending = { step: 0, total: 5, text: 'Começando…' };
  current = { ...current, busy: true };
  render();
  try {
    finishSend(await rpc.request(method, params));
  } catch (error) {
    reportError(ui.log, error);
    dialogs.errorDialog(title, errorMessage(error));
    await refresh(false);
  } finally {
    sending = null;
    render();
  }
}

async function sendItem() {
  const scene = await operation('estado');
  if (!scene) return;
  const items = scene.itens || [];
  const selected = scene.selecionados || [];
  if (!items.length) {
    dialogs.errorDialog(`Enviar objeto para o ${current.game}`, 'Não há objeto solto na cena: crie, importe ou gere um modelo primeiro.');
    return;
  }

  const which = h('select', { class: 'input' },
    selected.length > 1 ? h('option', { value: '*', text: `Os ${selected.length} selecionados, juntos` }) : null,
    items.map((name) => h('option', { value: name, text: name })));
  which.value = selected.length > 1 ? '*' : selected[0] || items[items.length - 1];
  const suggest = () => (which.value === '*' ? selected[0] : which.value).replace(/[._]\d+$/, '').slice(0, 32);
  const title = h('input', { type: 'text', class: 'input', maxlength: 60, value: suggest() });
  which.addEventListener('change', () => { title.value = suggest(); });
  const weight = h('input', { type: 'number', class: 'input', min: 0, max: 1000, step: 0.1, value: 1 });
  const material = h('select', { class: 'input' }, ['madeira', 'metal', 'pedra', 'tecido', 'vidro'].map((m) => h('option', { value: m, text: m })));
  const ok = await dialogs.modal({
    title: `Enviar objeto para o ${current.game}`,
    body: h('div', null, field('Objeto (os filhos vão junto)', which), field('Nome no jogo', title), field('Peso', weight),
      field('Material (som e brilho)', material),
      current.gameRunning ? h('p', { class: 'bl-warn', text: 'O jogo está aberto. O objeto será gerado e guardado, mas só entra no jogo depois de fechá-lo e clicar em "Copiar para o jogo".' }) : null,
      h('p', { class: 'modal-detail', text: 'Vira um item que se pega, larga e empurra, do tamanho que tem no Blender (1 unidade = 1 metro). Mandar de novo com o mesmo nome atualiza o item.' })),
    buttons: [{ label: 'Enviar', value: true, primary: true }, { label: 'Cancelar', value: false }],
    cancelValue: false,
    width: 480,
  });
  if (!ok) return;
  await runSend(`Enviar objeto para o ${current.game}`, 'blender/sendItem', {
    objects: which.value === '*' ? selected : [which.value], title: title.value, weight: Number(weight.value) || 0, material: material.value,
  });
}

async function removeItem(item) {
  const ok = await dialogs.confirmDialog({
    title: 'Tirar o objeto',
    message: `"${item.title}" sai do ModBridge.esp e os arquivos dele são apagados. As cópias que já estão num save somem.`,
    okLabel: 'Tirar',
    danger: true,
  });
  if (ok) await avatarAction('blender/removeItem', { name: item.name });
}

function editButton(name, item, editable, why) {
  return button('Editar no Blender', () => act('Abrindo para editar…', 'blender/edit', { name, item }), {
    disabled: !editable || current.busy || !!doing,
    title: editable ? 'Abre num Blender novo; depois de editar, envie de novo' : why,
  });
}

/** Age no jogo aberto: largar um objeto ou trocar a aparência. */
async function live(title, method, name) {
  try {
    const result = await rpc.request(method, { name });
    dialogs.toast(result.message, 'success', 6000);
  } catch (error) {
    dialogs.errorDialog(title, errorMessage(error));
  }
}

function finishSend(result) {
  current = result.state;
  ui.log.add({ kind: 'done', text: result.message, ok: result.installed });
  dialogs.toast(result.message, result.installed ? 'success' : 'warning', 9000);
  render();
}

async function avatarAction(method, params) {
  try {
    finishSend(await rpc.request(method, params));
  } catch (error) {
    dialogs.errorDialog('Avatares', errorMessage(error));
  }
}

async function removeAvatar(name) {
  const ok = await dialogs.confirmDialog({
    title: 'Tirar o avatar',
    message: `"${name}" sai da lista de aparência e os arquivos dele são apagados. Se a companheira estiver com ele, volta à aparência padrão.`,
    okLabel: 'Tirar',
    danger: true,
  });
  if (ok) await avatarAction('blender/removeAvatar', { name });
}

function startMesh() {
  generating = { text: 'Começando', fraction: null };
  renderActions();
}

function failMesh(error) {
  reportError(ui.log, error);
  refresh(false);
}

function generateMesh() {
  mesh.generate({ connected: !!(current && current.connected), onStart: startMesh, onEnd: finishMesh, onError: failMesh });
}

function openGenerated() {
  mesh.openGenerated({ connected: !!(current && current.connected), busy: !!generating, onState: finishMesh, onStart: startMesh, onError: failMesh });
}

function extractMotion() {
  motion.extract({
    connected: canOperate(),
    onStart: () => {
      extracting = { text: 'Começando', fraction: null };
      renderActions();
    },
    onEnd: finishMesh,
    onError: failMesh,
  });
}

function openMotions() {
  motion.openMotions({ connected: canOperate(), onState: finishMesh, onError: failMesh });
}

function canOperate() {
  return !!(current && current.connected && !current.busy);
}

function finishMesh(next) {
  current = next;
  generating = next.mesh;
  extracting = next.motion;
  render();
  scheduleView();
}

function renderActions() {
  const s = current;
  clear(ui.actions);
  if (generating) {
    const bar = h('progress', { max: 1, attrs: { 'aria-label': 'Gerando o modelo 3D' } });
    // Sem número do gerador, a barra fica indeterminada.
    if (generating.fraction != null) bar.value = generating.fraction;
    ui.actions.append(h('div', { class: 'bl-mesh-run' }, bar,
      h('span', { class: 'bl-progress', text: `Modelo 3D: ${generating.text}`, title: generating.text }),
      button('Cancelar a geração', () => rpc.request('blender/meshCancel').catch((error) => reportError(ui.log, error)))));
  }

  if (extracting) {
    const bar = h('progress', { max: 1, attrs: { 'aria-label': 'Extraindo o movimento' } });
    if (extracting.fraction != null) bar.value = extracting.fraction;
    ui.actions.append(h('div', { class: 'bl-mesh-run' }, bar,
      h('span', { class: 'bl-progress', text: `Animação de vídeo: ${extracting.text}`, title: extracting.text }),
      button('Cancelar a extração', () => rpc.request('blender/motionCancel').catch((error) => reportError(ui.log, error)))));
  }

  if (sending) {
    ui.actions.append(
      h('progress', { max: sending.total, value: sending.step, attrs: { 'aria-label': 'Enviando para o jogo' } }),
      h('span', { class: 'bl-progress', text: sending.text, title: sending.text }),
      button('Cancelar', stop));
    return;
  }

  const disabled = !s || !s.connected || s.busy;
  ui.actions.append(...[
    button('Salvar .blend…', saveBlend, { disabled }),
    button('Importar modelo…', importMesh, { disabled }),
    button('Gerar modelo 3D…', generateMesh, { disabled: !s || !!generating, title: 'Um objeto a partir de uma descrição ou imagem, pelo motor-llm' }),
    button('Gerados…', openGenerated, { disabled: !s, title: 'Modelos prontos: aperfeiçoar, importar ou salvar em arquivo' }),
    button('Animação de vídeo…', extractMotion, { disabled: !s || !!extracting, title: 'O movimento de uma pessoa num vídeo vai para o esqueleto do personagem, pelo motor-llm' }),
    button('Movimentos…', openMotions, { disabled: !s, title: 'Movimentos prontos: aplicar, tocar, apagar ou salvar em arquivo' }),
    h('span', { class: 'ag-spacer' }),
    s && s.game ? button(`Enviar objeto para o ${s.game}…`, sendItem, { disabled, title: 'Um objeto solto vira um item do jogo' }) : null,
    s && s.game ? button(`Enviar para o ${s.game}…`, sendToGame, { disabled, primary: true, title: 'O personagem vira uma aparência da companheira' }) : null].filter(Boolean));
}

function renderAvatars() {
  const s = current;
  clear(ui.avatars);
  if (!s || !s.game) return;
  const mine = (s.avatars || []).filter((a) => !a.bundled);
  const items = s.items || [];
  ui.avatars.append(h('div', { class: 'bl-avatar' },
    h('b', { text: `Aparências no ${current.game}` }),
    s.gameRunning ? h('span', { class: 'bl-warn', text: 'jogo aberto' }) : null,
    h('span', { class: 'ag-spacer' }),
    button('Usar a do jogo', () => live('Aparência', 'avatar/appearance', 'default'), { title: 'Descarrega a skin: a companheira volta à aparência padrão do jogo' }),
    mine.length || items.length ? button('Copiar para o jogo', () => avatarAction('blender/installAvatars'), {
      disabled: s.gameRunning || s.busy,
      title: s.gameRunning ? 'Feche o jogo primeiro' : 'Copia os seus avatares, os seus objetos e o ModBridge.esp',
    }) : null));
  for (const a of [...mine, ...(s.avatars || []).filter((x) => x.bundled)]) {
    const credits = a.avatar && a.avatar.credits;
    ui.avatars.append(h('div', { class: 'bl-avatar' },
      h('span', { class: 'mono', text: a.name }),
      h('span', { class: a.bundled ? 'badge' : 'badge native', text: a.bundled ? 'do ModBridge' : 'seu' }),
      credits && !credits.allowRedistribution ? h('span', { class: 'badge bl-nodist', text: 'não distribuir', title: 'A origem do modelo não permite, ou não foi informada.' }) : null,
      credits ? h('span', { class: 'muted ellipsis', text: (credits.authors || []).join(', ') || 'origem não informada', title: credits.text }) : null,
      h('span', { class: 'ag-spacer' }),
      editButton(a.name, false, a.editable, a.bundled ? 'Este exemplo veio de um modelo pronto, sem cena do Blender' : 'A cena não foi guardada: envie de novo com o mesmo nome'),
      button('Usar', () => live('Aparência', 'avatar/appearance', a.name), { title: 'Põe esta aparência na companheira, com o jogo aberto' }),
      a.bundled ? null : h('button', { type: 'button', class: 'icon-btn small', title: 'Tirar da lista', html: icons.close, disabled: s.busy, onclick: () => removeAvatar(a.name) })));
  }

  if (!items.length) return;
  ui.avatars.append(h('div', { class: 'bl-avatar' }, h('b', { text: `Objetos no ${current.game}` })));
  for (const item of items) {
    ui.avatars.append(h('div', { class: 'bl-avatar' },
      h('span', { text: item.title }),
      h('span', { class: 'mono muted ellipsis', text: `objeto:${item.name}`, title: 'Nome para usar nos scripts (SpawnEntityAsync)' }),
      h('span', { class: 'muted', text: item.sizeM.map((m) => `${Math.round(m * 100)}`).join(' × ') + ' cm' }),
      h('span', { class: 'ag-spacer' }),
      editButton(item.name, true, item.editable, 'A cena não foi guardada: envie de novo com o mesmo nome'),
      button('Dropar na minha frente', () => live('Dropar na minha frente', 'avatar/drop', item.name), { title: 'Larga uma cópia na frente do jogador, com o jogo aberto' }),
      h('button', { type: 'button', class: 'icon-btn small', title: 'Tirar da lista', html: icons.close, disabled: s.busy, onclick: () => removeItem(item) })));
  }
}

function render() {
  const s = current;
  ui.box.set({ busy: !!(s && s.busy), blocked: s && s.connected ? null : 'Abra ou conecte o Blender para conversar com a IA.' });
  ui.allowPython.disabled = !!(s && s.busy);
  renderBar();
  renderActions();
  renderAvatars();
  renderView();
}
