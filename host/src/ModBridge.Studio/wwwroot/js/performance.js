// Desempenho: quanto o ModBridge, o conector e o jogo gastam. Quem mede é o `modbridge medir`, num processo à parte; aqui só se mostra.

import * as rpc from './rpc.js';
import { confirmDialog, toast } from './dialogs.js';
import { h, clear, errorMessage, plural } from './util.js';
import { more, section, setRow, toggleRow } from './ui.js';
import { gameName } from './game-filter.js';
import { lineChart } from './line-chart.js';
import { compare, number, overLimits, told } from './performance-rules.js';

const KEEP = 60;
const when = (ms) => new Date(ms).toLocaleString('pt-BR', { dateStyle: 'short', timeStyle: 'short' });

const PARTS = [['modBridge', 'ModBridge'], ['ai', 'IA'], ['game', 'Jogo'], ['others', 'Outras partes abertas'], ['meter', 'O próprio medidor']];

function table(head, rows) {
  return h('div', { class: 'perf-table' }, h('table', null, h('thead', null, h('tr', null, head.map((t) => h('th', { text: t, attrs: { scope: 'col' } })))),
    h('tbody', null, rows.map((cells) => h('tr', null, cells.map((t, i) => h(i ? 'td' : 'th', { text: t, attrs: i ? {} : { scope: 'row' } })))))));
}

const range = (r, unit, places) => (r ? `${number(r.mean, places)}${unit} (pior ${number(r.worst, places)}${unit})` : 'não medido');

function details(result) {
  const parts = PARTS.filter(([id]) => result.parts[id]).map(([id, name]) => {
    const p = result.parts[id];
    return [name, range(p.cpuPercent, '%', 2), range(p.memoryMb, ' MB', 0), range(p.gpuPercent, '%', 0)];
  });
  const processes = Object.entries(result.processes || {}).map(([name, p]) => [name, range(p.cpuPercent, '%', 2), range(p.memoryMb, ' MB', 0), range(p.gpuPercent, '%', 0)]);
  const head = ['', 'Processador', 'Memória', 'Placa de vídeo'];
  return more('Ver por parte', table(['Parte', ...head.slice(1)], parts), processes.length ? table(['Dentro do ModBridge', ...head.slice(1)], processes) : null);
}

async function copy(text, done) {
  try {
    await navigator.clipboard.writeText(text);
    toast(done, 'success');
  } catch (error) {
    toast(`Não foi possível copiar: ${errorMessage(error)}`, 'error');
  }
}

const copyResult = (result) => copy(`${result.sentences.join('\n')}\n\n${JSON.stringify(result, null, 1)}`, 'Resultado copiado. Ele não tem dados pessoais.');

function resultView(result) {
  return [h('p', { class: 'muted', text: `${when(result.at)}, ${plural(Math.round(result.seconds), 'segundo')}` }),
    h('ul', { class: 'perf-said' }, result.sentences.map((text) => h('li', { text }))),
    h('div', { class: 'acts' }, h('button', { type: 'button', class: 'btn', text: 'Copiar resultado', onclick: () => copyResult(result) })), details(result)];
}

export async function openPerformancePage(page) {
  let seconds = [];
  let state = { recording: false, registerOn: true, hasRegister: false };
  let kept = [];
  let chosen = new Set();
  let begun = 0;
  let here = true;

  const status = h('p', { class: 'muted', attrs: { 'aria-live': 'polite' }, text: 'Começando a medir…' });
  const tiles = h('div', { class: 'perf-tiles' });
  const frames = lineChart({ title: 'Tempo por quadro do jogo', unit: ' ms', series: [['worstMs', 'Pior do segundo'], ['meanMs', 'Média']], marks: [16, 20], least: 24 });
  const processor = lineChart({ title: 'Processador usado pelo ModBridge', unit: '%', places: 2, series: [['cpuPercent', 'ModBridge']], marks: [], least: 1 });
  const numbers = h('div');
  const numbersBox = more('Ver o último minuto em números', numbers);
  const last = h('div');
  const history = h('div');
  const register = h('div');
  const record = h('button', { type: 'button', class: 'btn primary', text: 'Gravar' });

  const call = async (method, params) => {
    try {
      state = await rpc.request(method, params);
      return true;
    } catch (error) {
      toast(errorMessage(error), 'error');
      return false;
    }
  };

  const tile = (name, value, hint, over) => h('div', { class: `perf-tile${over ? ' over' : ''}` }, h('span', { class: 'perf-name', text: name }), h('strong', { text: value }), h('span', { class: 'perf-hint', text: over ? `Passou do limite: ${over}` : hint }));

  const renderNow = () => {
    const now = seconds.at(-1);
    clear(tiles);
    if (!now) return;
    const over = overLimits(now);
    const game = now.game ? gameName(now.game) : 'Nenhum jogo ligado';
    tiles.append(
      tile('ModBridge, processador', told(now.cpuPercent, '%', 2), 'Até 2%, também num de 8 núcleos', over.percent && 'num processador de 8 núcleos seria mais de 2%'),
      tile('ModBridge, memória', told(now.memoryMb, ' MB', 0), 'Menos de 256 MB, contando esta tela', over.memory && '256 MB, contando esta tela'),
      tile('Resposta do bridge', told(now.answerMs, ' ms', 2), 'Até 8 ms', over.answer && '8 ms'),
      tile('Conector, por quadro', told(now.connectorMs, ' ms', 2), game),
      tile('Jogo, processador', told(now.gameCpuPercent, '%', 1), game),
      tile('Jogo, placa de vídeo', told(now.gameGpuPercent, '%', 0), now.scene || game));
    status.textContent = state.recording ? `Gravando há ${plural(Math.round((Date.now() - begun) / 1000), 'segundo')}. Você pode sair desta tela, ou fechar a janela e jogar.` : 'Ao vivo, uma vez por segundo. Esta tela aberta também gasta; para conferir os limites, grave com a janela fechada.';
    frames.root.hidden = !seconds.some((s) => s.frames > 0);
    frames.set(seconds);
    processor.set(seconds);
    if (numbersBox.open) {
      clear(numbers);
      numbers.append(table(['Há', 'Pior quadro', 'Média', 'ModBridge', 'Memória', 'Resposta'], seconds.map((s, i) => [`${seconds.length - 1 - i} s`, told(s.worstMs, ' ms'), told(s.meanMs, ' ms'), told(s.cpuPercent, '%', 2), told(s.memoryMb, ' MB', 0), told(s.answerMs, ' ms', 2)]).reverse()));
    }
  };

  const renderState = () => {
    record.textContent = state.recording ? 'Parar e ver o resultado' : 'Gravar';
    clear(register);
    register.append(section('Quadros lentos',
      toggleRow('Registrar sozinho', 'Em todo jogo com conector: os 10 piores quadros de cada minuto, de 16 ms ou mais', state.registerOn, async (on) => { await call('performance/register', { on }); renderState(); }),
      setRow('Registro de hoje', state.hasRegister ? 'Para passar a quem vai otimizar. Não tem dados pessoais' : 'Nenhum jogo foi registrado hoje', h('span', { class: 'acts' },
        h('button', { type: 'button', class: 'btn', text: 'Copiar o registro de hoje', disabled: !state.hasRegister, onclick: async () => {
          try {
            const { text } = await rpc.request('performance/today');
            if (text) await copy(text, 'Registro copiado.');
          } catch (error) {
            toast(errorMessage(error), 'error');
          }
        } }),
        h('button', { type: 'button', class: 'btn', text: 'Abrir a pasta', onclick: () => call('performance/folder') })))));
  };

  const name = (one) => one.result.games.map((g) => gameName(g.game)).join(', ') || 'Sem jogo';
  const showComparison = () => {
    const [a, b] = kept.filter((k) => chosen.has(k.id)).map((k) => k.result);
    const { before, after, rows, differs } = compare(a, b);
    clear(last);
    last.append(section('Comparação', differs.length ? h('p', { class: 'perf-warning', text: `Não são medidas iguais: mudou ${differs.join(', ')}.` }) : null,
      table(['', when(before.at), when(after.at), 'Diferença'], rows.map((r) => [r.name, told(r.before, r.unit, r.places), told(r.after, r.unit, r.places),
        r.before === null || r.after === null ? '' : `${r.after > r.before ? '+' : ''}${number(r.after - r.before, r.places)}${r.unit}`]))));
    last.scrollIntoView({ block: 'nearest' });
  };

  const renderHistory = () => {
    clear(history);
    const button = h('button', { type: 'button', class: 'btn', text: 'Comparar', disabled: chosen.size !== 2, onclick: showComparison });
    history.append(section('Histórico', kept.length ? null : h('p', { class: 'muted', text: 'Nenhuma gravação ainda.' }),
      ...kept.map((one) => setRow(when(one.result.at), `${name(one)}, ${plural(Math.round(one.result.seconds), 'segundo')}`, h('span', { class: 'acts' },
        h('button', { type: 'button', class: 'btn', text: 'Ver', onclick: () => showResult(one.result) }),
        h('button', { type: 'button', class: 'btn', text: 'Apagar', onclick: async () => {
          if (!(await confirmDialog({ title: 'Apagar esta gravação?', message: when(one.result.at), okLabel: 'Apagar', danger: true }))) return;
          if (await call('performance/forget', { id: one.id })) await loadHistory();
        } }),
        h('label', { class: 'perf-pick' }, h('input', { type: 'checkbox', checked: chosen.has(one.id), onchange: (e) => {
          if (e.target.checked) chosen.add(one.id);
          else chosen.delete(one.id);
          // Só duas: a escolhida há mais tempo sai.
          if (chosen.size > 2) chosen = new Set([...chosen].slice(-2));
          renderHistory();
        } }), 'Escolher')))),
      kept.length > 1 ? h('div', { class: 'acts' }, button, h('span', { class: 'muted', text: 'Escolha duas gravações' })) : null));
  };

  const loadHistory = async () => {
    try {
      const all = await rpc.request('performance/history');
      const fresh = kept.length === 0;
      kept = all.filter((k) => k.result && k.result.parts && Array.isArray(k.result.games) && Array.isArray(k.result.sentences) && k.result.answers);
      chosen = fresh ? new Set(kept.slice(0, 2).map((k) => k.id)) : new Set([...chosen].filter((id) => kept.some((k) => k.id === id)));
      renderHistory();
    } catch (error) {
      toast(errorMessage(error), 'error');
    }
  };

  const showResult = (result) => {
    clear(last);
    last.append(section('Resultado', ...resultView(result)));
    last.scrollIntoView({ block: 'nearest' });
  };

  const live = async () => {
    if (await call('performance/live')) renderState();
    else status.textContent = 'Não foi possível medir.';
  };

  record.addEventListener('click', async () => {
    record.disabled = true;
    const stop = state.recording;
    if (!stop) begun = Date.now();
    await call(stop ? 'performance/stop' : 'performance/record');
    record.disabled = false;
    renderState();
    renderNow();
  });

  const offNow = rpc.on('performance/now', (now) => {
    if (state.recording) begun = Date.now() - now.seconds * 1000;
    seconds = [...seconds, now].slice(-KEEP);
    if (!document.hidden) renderNow();
  });
  const offEnded = rpc.on('performance/ended', async ({ result, error }) => {
    if (error) toast(error, 'error');
    if (result) showResult(result);
    await loadHistory();
    if (!error && here && !document.hidden) await live();
    else if (error) status.textContent = 'A medida parou.';
  });
  // Janela escondida ou minimizada: ninguém está vendo, e medir também gasta.
  const seen = () => {
    if (document.hidden) call('performance/leave');
    else live();
  };
  document.addEventListener('visibilitychange', seen);

  frames.root.hidden = true;
  renderState();
  live();
  loadHistory();
  await page.show({
    title: 'Desempenho',
    intro: 'Quanto o ModBridge, o conector e o jogo gastam. Tudo fica no seu computador.',
    actions: [record],
    body: h('div', { class: 'perf' }, status, tiles, h('div', { class: 'perf-charts' }, frames.root, processor.root), numbersBox, last, history, register),
  });
  here = false;
  document.removeEventListener('visibilitychange', seen);
  offNow();
  offEnded();
  rpc.request('performance/leave').catch(() => {});
}
