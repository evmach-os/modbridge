// Abre todas as telas do Studio num Edge/Chrome sem janela, com o .NET simulado, e mede o que o olho reclama: conteúdo que sai do
// lugar, linhas desalinhadas e erros de JavaScript. Com --fotos <pasta>, também guarda uma imagem de cada tela.
//   node host/tests/ModBridge.Studio.Ui/screens.mjs [largura] [altura] [dark|light] [studio|jogar] [--fotos <pasta>] [--so a,b]

import fs from 'node:fs';
import http from 'node:http';
import os from 'node:os';
import path from 'node:path';
import { spawn } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { studioData } from './screens-data.mjs';

const HOST = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../..');
const SOURCE = path.join(HOST, 'src/ModBridge.Studio/wwwroot');

/** O Monaco não está no repositório: o build o baixa. Sem ele, as telas do Studio não abrem. */
export function builtRoot() {
  return ['Debug', 'Release'].map((c) => path.join(HOST, 'src/ModBridge.Studio/bin', c, 'net10.0-windows/wwwroot'))
    .find((root) => fs.existsSync(path.join(root, 'monaco/vs/loader.js'))) || null;
}

export function browserPath() {
  const roots = [process.env['ProgramFiles(x86)'], process.env.ProgramFiles, process.env.LOCALAPPDATA].filter(Boolean);
  return [process.env.MODBRIDGE_BROWSER, ...roots.flatMap((r) => [path.join(r, 'Microsoft/Edge/Application/msedge.exe'), path.join(r, 'Google/Chrome/Application/chrome.exe')])]
    .find((file) => file && fs.existsSync(file)) || null;
}

const nav = (label) => `[...document.querySelectorAll('#sidenav button')].find((b) => b.querySelector('.nav-label').textContent === ${JSON.stringify(label)})?.click()`;
const button = (text, root = '.page') => `[...document.querySelectorAll(${JSON.stringify(root + ' button')})].find((b) => b.offsetParent && b.textContent.trim().startsWith(${JSON.stringify(text)}))?.click()`;
const game = (id) => `document.querySelector('[data-focus="game-${id}"]')?.click()`;
const tab = (id) => `document.querySelector('[data-focus="tab-${id}"]')?.click()`;
const panel = (id) => `document.querySelector('.panel-tab[data-panel="${id}"]')?.click()`;

const closeDialog = "[...document.querySelectorAll('.modal')].at(-1)?.querySelector('.modal-header .icon-btn')?.click()";

const update = (moment) => `testNotify('updates/changed', 'updates/state${moment ? ` (${moment})` : ''}')`;
/** O aviso de versão nova, em cada momento; o último passo o tira do caminho das outras telas. */
const UPDATE = [
  ['versao-nova', nav('Jogar'), update('nova')], ['versao-mudancas', button('O que mudou', '#update-bar')], ['versao-baixando', closeDialog, update('baixando')],
  ['versao-esperando', update('esperando')], ['versao-parou', update('parou')], ['versao-pronta', update('pronto')],
  ['versao-convite', update(), "import('/js/updates.js').then((m) => { m.goToVersion('0.7.0', { reason: 'coop', invite: 'modbridge://convite/x' }); })"], ['versao-fim', closeDialog],
];

const connector = (moment) => `testNotify('connectors/changed', 'connectors/state${moment ? ` (${moment})` : ''}')`;
/** O mod de um jogo: preparar, baixar, sem internet, versão nova, voltar e o que pede um ModBridge mais novo. */
const CONNECTORS = [
  ['preparar', nav('Jogar'), game('darksouls3')], ['preparar-baixando', connector('baixando')], ['preparar-pondo', connector('pondo')], ['preparar-sem-internet', connector('sem internet')],
  ['mod-versao', connector(), game('re4'), tab('checks')],
  ['mod-mudancas', button('O que mudou', '.play-body')], ['mod-pede-mais', closeDialog, game('jogonovo')],
];

/** Alguns segundos do ao vivo, com um engasgo. */
const PERFORMANCE = ['', '', ' (engasgo)', '', '', ''].map((n) => `testNotify('performance/now', 'performance/now${n}')`);

/** [nome, passos...]: cada passo é JavaScript da página. */
const SCREENS = {
  studio: [
    ...UPDATE,
    ...CONNECTORS,
    ['inicio', nav('Início')], ['exemplos', nav('Exemplos')], ['exemplos-lua', nav('Exemplos'), button('Lua')], ['prontos', nav('Prontos')],
    ['jogar-cyberpunk', nav('Jogar'), tab('config'), game('cyberpunk')], ['jogar-darksouls3', nav('Jogar'), game('darksouls3')], ['jogar-re4', nav('Jogar'), game('re4')], ['jogar-jogo-antigo', nav('Jogar'), game('jogo-antigo')], ['jogar-jogo-antigo-teclas', `[...document.querySelectorAll('.page details')].find((d) => d.textContent.startsWith('Comandos')).open = true`, button('F'), `window.dispatchEvent(new KeyboardEvent('keydown', { key: 'v', keyCode: 86, cancelable: true }))`], ['jogar-minecraft', nav('Jogar'), game('minecraft')], ['jogar-skyrim', nav('Jogar'), game('skyrim')], ['jogar-vrchat', nav('Jogar'), game('vrchat')],
    ['amigos', nav('Amigos')], ['amigos-entrar', nav('Amigos'), button('Entrar')],
    ['amigos-sala', nav('Amigos'), "testNotify('coop/changed', 'coop/state (sala)')"], ['amigos-campanha', nav('Amigos'), "testNotify('coop/changed', 'coop/state (campanha)')"], ['ia', nav('IA')],
    ['audio', nav('Áudio')], ['audio-jogo', nav('Áudio'), button('Som do jogo')], ['audio-voz', nav('Áudio'), button('Voz')], ['ajustes', nav('Ajustes')], ['atualizacoes', button('Atualizações')], ['diagnostico', button('Diagnóstico')], ['desempenho', button('Desempenho'), ...PERFORMANCE], ['desempenho-resultado', "testNotify('performance/ended', 'performance/ended')"], ['desempenho-comparar', button('Comparar')],
    ['ajustes-editor', nav('Ajustes'), button('Editor')], ['mods', nav('Mods')], ['criar', nav('Criar com IA')], ['programar', button('Programar')], ['blender', nav('Blender')],
    ['editor', nav('Início'), button('Abrir', '.page-body')],
    ['memoria', nav('Projeto'), button('Opções', '#toolbar'), button('Memória')], ['exportar', button('Exportar')], ['importar', closeDialog, button('Importar')],
    ['atualizar', closeDialog, nav('Projeto'), button('Ver o que mudou', '#copy-banner')], ['comparar', button('Comparar', '.modal')],
    ['substituir', closeDialog, closeDialog, nav('Prontos'), button('Substituir o atual')],
    ['opcoes', closeDialog, nav('Projeto'), button('Opções', '#toolbar')],
    ...['console', 'problems', 'events', 'ai', 'plans', 'learning'].map((id) => [`painel-${id}`, nav('Projeto'), panel(id)]),
  ],
  jogar: [
    ...UPDATE,
    ...CONNECTORS,
    ['inicio', nav('Início')], ['jogar-cyberpunk', nav('Jogar'), tab('config'), game('cyberpunk')], ['jogar-darksouls3', nav('Jogar'), game('darksouls3')], ['jogar-re4', nav('Jogar'), game('re4')],
    ['jogar-mods', tab('mods')], ['jogar-amigos', tab('amigos')], ['jogar-verificacoes', tab('checks')], ['jogar-registro', tab('log')], ['jogar-menu', "document.querySelector('.play-more').click()"],
    ['jogar-adicionar', "document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }))", button('Adicionar jogo')], ['jogar-jogo-antigo', closeDialog, tab('config'), game('jogo-antigo')], ['jogar-minecraft', nav('Jogar'), game('minecraft')], ['jogar-skyrim', nav('Jogar'), game('skyrim')], ['mods', nav('Mods')],
    ['prontos', nav('Mods'), button('Mods prontos')], ['opcoes', nav('Mods'), button('Ajustar')], ['personagem', nav('Mods'), button('Personagem')],
    ['memoria', nav('Mods'), button('Memória')], ['exportar', button('Exportar')], ['importar', closeDialog, button('Importar')], ['fechar', closeDialog],
    ['amigos', nav('Amigos')], ['ia', nav('IA')], ['audio', nav('Áudio')], ['audio-voz', nav('Áudio'), button('Voz')], ['ajustes', nav('Ajustes')], ['atualizacoes', button('Atualizações')], ['diagnostico', button('Diagnóstico')], ['desempenho', button('Desempenho'), ...PERFORMANCE], ['desempenho-resultado', "testNotify('performance/ended', 'performance/ended')"], ['desempenho-comparar', button('Comparar')],
  ],
};

/** Roda na página. "SAI": passa do pai sem que ele role; "DESALINHA": itens de uma linha com centros de 3 a 13 px de diferença. */
function measure() {
  const found = new Set();
  const visible = (e) => {
    const r = e.getBoundingClientRect();
    return r.width > 0 && r.height > 0 && getComputedStyle(e).visibility !== 'hidden';
  };
  const name = (e) => `${typeof e.className === 'string' && e.className ? `.${e.className.trim().split(/\s+/).join('.')}` : e.tagName.toLowerCase()} "${(e.textContent || e.value || '').trim().slice(0, 40)}"`;
  for (const e of document.querySelectorAll('#app *, #modal-root *')) {
    if (e.closest('.monaco-editor, svg, #workbench.covered') || !visible(e)) continue;
    const style = getComputedStyle(e);
    const r = e.getBoundingClientRect();
    const parent = e.parentElement;
    // Barra que rola de propósito (abas, menu em linha) ainda conta: se a parte cortada não rola até aparecer, é transbordo.
    if (!['absolute', 'fixed'].includes(style.position) && !/auto|scroll/.test(getComputedStyle(parent).overflowX)) {
      const over = r.right - parent.getBoundingClientRect().right;
      if (over > 2) found.add(`SAI ${Math.round(over)}px ${name(e)}`);
    }

    if (/^(inline-)?flex$/.test(style.display) && style.flexDirection === 'row') {
      const rows = [...e.children].filter(visible).map((c) => c.getBoundingClientRect()).map((c) => (c.top + c.bottom) / 2);
      const off = Math.max(...rows) - Math.min(...rows);
      if (rows.length > 1 && off > 2.5 && off < 14 && style.alignItems !== 'flex-start' && style.alignItems !== 'baseline') found.add(`DESALINHA ${Math.round(off)}px ${name(e)}`);
    }
  }

  const page = document.querySelector('#page-host:not([hidden])');
  if (page && page.scrollWidth > page.clientWidth + 1) found.add(`ROLA PARA O LADO ${page.scrollWidth - page.clientWidth}px`);
  return [...found].slice(0, 30);
}

/** Entra antes da página: faz as vezes do WebView2. */
function fakeHost(data) {
  window.testErrors = [];
  const report = (text) => window.testErrors.push(String(text).slice(0, 400));
  addEventListener('error', (e) => report(`${e.message} ${e.filename}:${e.lineno}`));
  addEventListener('unhandledrejection', (e) => { if (!/simulado/.test(String(e.reason && e.reason.message))) report((e.reason && e.reason.stack) || e.reason); });
  const original = console.error;
  console.error = (...args) => { if (!args.some((a) => /simulado/.test(String(a && a.message)))) report(args.map((a) => (a && a.stack) || a).join(' ')); original(...args); };
  const listeners = [];
  const webview = {
    addEventListener: (type, listener) => listeners.push(listener),
    postMessage: (message) => {
      if (message.id === undefined) return;
      const known = message.method in data;
      setTimeout(() => listeners.forEach((l) => l({ data: known ? { id: message.id, result: data[message.method] } : { id: message.id, error: { message: `simulado: ${message.method}` } } })), 2);
    },
  };
  window.testNotify = (method, key) => listeners.forEach((l) => l({ data: { method, params: data[key] } }));
  window.chrome = window.chrome || {};
  Object.defineProperty(window.chrome, 'webview', { value: webview });
}

const wait = (ms) => new Promise((resolve) => { setTimeout(resolve, ms); });

/** Troca respostas do .NET simulado; `app/init` só nos campos dados. */
const withChange = (data, { 'app/init': init = {}, ...rest }) => ({ ...data, ...rest, 'app/init': { ...data['app/init'], ...init } });

export async function runScreens({ width = 1280, height = 820, theme = 'dark', mode = 'studio', photos = null, only = null, change = {}, list = SCREENS[mode], read = null } = {}) {
  const built = builtRoot();
  const types = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.ttf': 'font/ttf', '.woff2': 'font/woff2', '.json': 'application/json' };
  const server = http.createServer((request, response) => {
    const file = [SOURCE, built].filter(Boolean).map((root) => path.join(root, decodeURIComponent(new URL(request.url, 'http://x').pathname))).find((f) => fs.existsSync(f) && fs.statSync(f).isFile());
    response.writeHead(file ? 200 : 404, { 'content-type': types[path.extname(file || '')] || 'application/octet-stream' });
    if (file) fs.createReadStream(file).pipe(response);
    else response.end();
  });
  await new Promise((resolve) => { server.listen(0, '127.0.0.1', resolve); });
  const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'modbridge-telas-'));
  // Num terminal de administrador, o navegador se reabriria sem o privilégio, e este processo acabaria na hora.
  const browser = spawn(browserPath(), ['--headless=new', '--do-not-de-elevate', '--disable-gpu', '--no-first-run', '--remote-debugging-port=0', `--user-data-dir=${profile}`, 'about:blank'], { stdio: ['ignore', 'ignore', 'pipe'] });
  try {
    const address = await new Promise((resolve, reject) => {
      let text = '';
      browser.stderr.on('data', (chunk) => {
        text += chunk;
        const found = text.match(/ws:\/\/\S+/);
        if (found) resolve(found[0]);
      });
      browser.on('exit', () => reject(new Error(`o navegador fechou: ${text.slice(0, 300)}`)));
    });
    const targets = await (await fetch(`http://${new URL(address).host}/json`)).json();
    const socket = new WebSocket(targets.find((t) => t.type === 'page').webSocketDebuggerUrl);
    await new Promise((resolve) => { socket.onopen = resolve; });
    const pending = new Map();
    let next = 0;
    socket.onmessage = ({ data }) => {
      const message = JSON.parse(data);
      pending.get(message.id)?.(message.result || message);
      pending.delete(message.id);
    };
    const cdp = (method, params = {}) => new Promise((resolve) => {
      pending.set(++next, resolve);
      socket.send(JSON.stringify({ id: next, method, params }));
    });
    const run = async (expression) => {
      const result = await cdp('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true });
      if (result.exceptionDetails) throw new Error(result.exceptionDetails.exception?.description || result.exceptionDetails.text);
      return result.result?.value;
    };

    await cdp('Page.enable');
    await cdp('Emulation.setDeviceMetricsOverride', { width, height, deviceScaleFactor: 1, mobile: false });
    await cdp('Page.addScriptToEvaluateOnNewDocument', { source: `(${fakeHost})(${JSON.stringify(withChange(studioData({ host: HOST, mode, theme }), change))})` });
    await cdp('Page.navigate', { url: `http://127.0.0.1:${server.address().port}/index.html` });
    for (let i = 0; i < 150 && !(await run("!!document.querySelector('.page') && !document.querySelector('#boot')")); i++) await wait(100);

    const report = {};
    for (const [name, ...steps] of list) {
      if (only && !only.includes(name) && !(name === 'editor' && only.some((o) => /painel|opcoes|memoria|exportar|importar|atualizar|comparar|substituir/.test(o)))) continue;
      for (const step of steps) {
        await run(`(() => { ${step} })()`);
        await wait(220);
      }

      if (name === 'editor') await wait(700);
      if (photos) {
        const shot = await cdp('Page.captureScreenshot', { format: 'png' });
        fs.mkdirSync(photos, { recursive: true });
        fs.writeFileSync(path.join(photos, `${name}.png`), Buffer.from(shot.data, 'base64'));
      }

      await run("document.querySelectorAll('.page details').forEach((d) => { d.dataset.was = d.open; d.open = true; })");
      await wait(60);
      report[name] = { page: await run("document.querySelector('.page h1')?.textContent || (document.querySelector('#page-host').hidden ? 'editor' : '')"), issues: await run(`(${measure})()`), read: read && await run(read) };
      await run("document.querySelectorAll('.page details').forEach((d) => { d.open = d.dataset.was === 'true'; })");
    }

    const errors = await run('window.testErrors');
    socket.close();
    return { screens: report, errors };
  } finally {
    browser.kill();
    server.close();
    await wait(300);
    try {
      fs.rmSync(profile, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 });
    } catch {
      // o navegador ainda solta os arquivos dele: a pasta é temporária
    }
  }
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const args = process.argv.slice(2);
  const take = (flag) => { const i = args.indexOf(flag); return i < 0 ? null : args.splice(i, 2)[1]; };
  const photos = take('--fotos');
  const only = take('--so');
  const [width, height, theme, mode] = args;
  const { screens, errors } = await runScreens({ width: Number(width) || 1280, height: Number(height) || 820, theme, mode, photos, only: only && only.split(',') });
  for (const [name, { page, issues }] of Object.entries(screens)) console.log(`${issues.length ? 'X ' : 'ok'} ${name} (${page})${issues.map((i) => `\n     ${i}`).join('')}`);
  errors.forEach((e) => console.log(`ERRO ${e}`));
  process.exit(errors.length || Object.values(screens).some((s) => s.issues.length) ? 1 : 0);
}
