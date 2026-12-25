// "Animação de vídeo…" e "Movimentos…" do painel Blender: o motor-llm extrai o movimento de um vídeo, neste computador, e ele entra no
// esqueleto escolhido no Blender aberto. RPCs blender/motion* (README). O vídeo é escolhido só aqui, pelo usuário: a IA nunca abre um.

import * as rpc from './rpc.js';
import { h, clear, errorMessage, basename } from './util.js';
import * as dialogs from './dialogs.js';

const VIDEO_FILTER = [{ name: 'Vídeos (mp4, webm)', extensions: ['mp4', 'webm'] }];
const GLB_FILTER = [{ name: 'Modelo 3D (.glb)', extensions: ['glb'] }];
const TIPS = 'Melhor vídeo: uma pessoa só, de corpo inteiro, com a câmera parada. Mãos, pessoa cortada pela imagem e câmera em movimento saem piores.';

function field(label, input, hint) {
  return h('label', { class: 'field' }, h('span', { class: 'field-label', text: label }), input, hint ? h('span', { class: 'field-hint', text: hint }) : null);
}

function smallButton(text, onclick, { title = '', disabled = false } = {}) {
  return h('button', { type: 'button', class: 'btn small', text, title, disabled, onclick });
}

function check(text, checked, title = '') {
  const input = h('input', { type: 'checkbox', checked });
  return { input, el: h('label', { class: 'ag-check', title }, input, text) };
}

function seconds(value) {
  return `${value.toLocaleString('pt-BR', { maximumFractionDigits: 1 })} s`;
}

function number(input) {
  return input.value.trim() === '' ? 0 : Number(input.value.replace(',', '.'));
}

/** Os esqueletos da cena (vazio sem Blender, ou com ele ocupado). */
async function armatures(connected) {
  if (!connected) return [];
  try {
    return (await rpc.request('blender/operation', { op: 'listar_armaduras' })).armaduras || [];
  } catch {
    return [];
  }
}

/** A lista de esqueletos, com o selecionado no Blender (ou o último personagem) já marcado. */
function armaturePicker(list, { optional = false } = {}) {
  const select = h('select', { class: 'input' },
    optional ? h('option', { value: '', text: 'Não aplicar agora (fica em "Movimentos")' }) : null,
    list.map((a) => h('option', { value: a.nome, text: `${a.nome} (${a.ossos} ossos${a.personagem ? ', personagem' : ''}${a.selecionada ? ', selecionado' : ''})` })));
  const best = list.find((a) => a.selecionada) || list.filter((a) => a.personagem).pop() || (list.length === 1 ? list[0] : null);
  if (best) select.value = best.nome;
  else if (!optional && list.length) select.value = list[0].nome;
  return select;
}

/** O vídeo com o ponto sobre a pessoa. O ponto vale para o quadro em que o trecho começa. */
function videoStage({ onStart, onEnd }) {
  const video = h('video', { attrs: { muted: '', playsinline: '', preload: 'auto' } });
  video.muted = true;
  const mark = h('span', { class: 'bl-motion-mark' });
  const frame = h('div', { class: 'bl-motion-frame', title: 'Clique sobre a pessoa a seguir' }, video, mark);
  const time = h('input', { type: 'range', min: '0', max: '0', step: '0.01', value: '0', attrs: { 'aria-label': 'Posição no vídeo' } });
  const clock = h('span', { class: 'mono muted' });
  const problem = h('p', { class: 'field-hint', text: 'Não deu para mostrar este vídeo aqui, mas o motor ainda pode lê-lo. Sem o ponto, ele segue a maior pessoa.' });
  const about = h('p', { class: 'field-hint' });
  const forget = h('button', { type: 'button', class: 'link-btn', text: 'tirar o ponto', onclick: () => setPoint(null) });
  let point = null;

  function setPoint(next) {
    point = next;
    mark.hidden = forget.hidden = !next;
    if (next) {
      mark.style.left = `${next.x * 100}%`;
      mark.style.top = `${next.y * 100}%`;
    }
    about.textContent = next ? 'O motor segue a pessoa do ponto, a partir do início do trecho.' : 'Clique sobre a pessoa a seguir. Sem ponto, vale a maior da imagem.';
  }

  const play = smallButton('Tocar', () => (video.paused ? video.play().catch(() => {}) : video.pause()));
  video.addEventListener('play', () => { play.textContent = 'Pausar'; });
  video.addEventListener('pause', () => { play.textContent = 'Tocar'; });
  video.addEventListener('loadedmetadata', () => {
    if (Number.isFinite(video.duration)) time.max = String(video.duration);
    tick();
  });
  video.addEventListener('timeupdate', tick);
  video.addEventListener('error', () => {
    if (!video.getAttribute('src')) return;
    problem.hidden = false;
    frame.hidden = controls.hidden = about.hidden = forget.hidden = true;
  });
  time.addEventListener('input', () => { video.pause(); video.currentTime = Number(time.value); });
  frame.addEventListener('click', (event) => {
    const box = video.getBoundingClientRect();
    if (!box.width || !box.height) return;
    video.pause();
    // O trecho passa a começar no quadro em que a pessoa foi marcada.
    onStart(video.currentTime);
    const inside = (v) => Math.min(1, Math.max(0, v));
    setPoint({ x: inside((event.clientX - box.left) / box.width), y: inside((event.clientY - box.top) / box.height) });
  });

  function tick() {
    time.value = String(video.currentTime);
    clock.textContent = seconds(video.currentTime);
  }

  const controls = h('div', { class: 'row gap' }, play, time, clock,
    smallButton('Começar aqui', () => { setPoint(null); onStart(video.currentTime); }),
    smallButton('Terminar aqui', () => onEnd(video.currentTime)));
  const el = h('div', { class: 'bl-motion-stage' }, frame, controls, h('div', { class: 'row gap' }, about, forget), problem);
  el.hidden = true;
  return {
    el,
    point: () => point,
    clearPoint: () => setPoint(null),
    show(url) {
      setPoint(null);
      el.hidden = false;
      frame.hidden = controls.hidden = about.hidden = !url;
      problem.hidden = !!url;
      if (url) video.src = url;
    },
    close() {
      video.pause();
      video.removeAttribute('src');
      video.load();
    },
  };
}

/** "Animação de vídeo…". onStart/onEnd avisam o painel; o andamento chega por blender/motionProgress. */
export async function extract({ connected, onStart, onEnd, onError }) {
  let status;
  try {
    status = await rpc.request('blender/motionStatus');
  } catch (error) {
    dialogs.errorDialog('Animação de vídeo', errorMessage(error));
    return;
  }

  const ready = status.models.filter((m) => m.isReady);
  if (!status.supported || !ready.length) {
    dialogs.errorDialog('Animação de vídeo', status.notice);
    return;
  }

  const rigs = await armatures(connected);
  let path = '';
  const start = h('input', { type: 'number', class: 'input', value: '0', min: '0', step: '0.1' });
  const end = h('input', { type: 'number', class: 'input', value: '', min: '0', step: '0.1', placeholder: 'até o fim' });
  const round = (t) => String(Math.round(t * 100) / 100);
  const stage = videoStage({ onStart: (t) => { start.value = round(t); }, onEnd: (t) => { end.value = round(t); } });
  start.addEventListener('input', stage.clearPoint);     // a pessoa pode estar em outro lugar no novo início

  const model = h('select', { class: 'input' }, h('option', { value: '', text: 'O padrão do motor' }),
    ready.map((m) => h('option', { value: m.id, text: `${m.name}${m.tracksHands ? ' (com as mãos)' : ''}`, title: [m.description, m.license].filter(Boolean).join(' · ') })));
  const name = h('input', { type: 'text', class: 'input', attrs: { maxlength: 60 }, placeholder: 'o nome do arquivo' });
  const fps = h('select', { class: 'input' }, [24, 30, 60].map((n) => h('option', { value: String(n), text: `${n} por segundo` })));
  fps.value = '30';
  const smooth = h('input', { type: 'range', min: '0', max: '1', step: '0.05', value: '0.3' });
  const inPlace = check('No lugar', false, 'O personagem anda sem sair do lugar');
  const feet = check('Firmar os pés no chão', true, 'Corrige pé que escorrega ou afunda');
  const loop = check('Repetir', false, 'Emenda o fim no começo');
  const target = armaturePicker(rigs, { optional: true });
  const fileName = h('span', { class: 'muted ellipsis', text: 'nenhum vídeo' });
  const longest = Math.max(0, ...ready.map((m) => m.maxSeconds || 0));

  await dialogs.modal({
    title: 'Animação de vídeo',
    width: 680,
    body: ({ setError }) => h('div', { class: 'bl-mesh' },
      h('div', { class: 'row gap' }, h('button', {
        type: 'button', class: 'btn', text: 'Escolher vídeo…',
        onclick: async () => {
          try {
            const picked = await rpc.request('dialog/pickFile', { title: 'Vídeo de uma pessoa em movimento', filters: VIDEO_FILTER });
            if (!picked || !picked.path) return;
            const { url } = await rpc.request('blender/motionVideo', { path: picked.path });
            path = picked.path;
            fileName.textContent = basename(path);
            start.value = '0';
            end.value = '';
            stage.show(url);
          } catch (error) {
            setError(errorMessage(error));
          }
        },
      }), fileName),
      stage.el,
      h('div', { class: 'bl-mesh-grid' }, field('Início (s)', start), field('Fim (s)', end), field('Quadros', fps)),
      longest ? h('p', { class: 'field-hint', text: `Um trecho contínuo vai até ${seconds(longest)}.` }) : null,
      h('div', { class: 'row gap bl-motion-checks' }, inPlace.el, feet.el, loop.el),
      h('div', { class: 'bl-mesh-grid' }, field('Suavizar', smooth), field('Nome da animação', name), ready.length > 1 ? field('Modelo', model) : null),
      field('Aplicar em', target, rigs.length
        ? 'Entra como uma animação nova: a pose de descanso e as outras animações ficam como estão.'
        : connected ? 'Não há esqueleto na cena, ou o Blender está ocupado: aplique depois, em "Movimentos".'
          : 'O Blender está desconectado ou ocupado: o movimento fica em "Movimentos", para aplicar depois.'),
      h('p', { class: 'field-hint', text: `${TIPS} Nada sai do computador.` })),
    buttons: [
      {
        label: 'Extrair', primary: true, value: true,
        validate: () => {
          const [from, to] = [number(start), number(end)];
          if (!path) return 'Escolha um vídeo.';
          if (!(from >= 0) || !(to >= 0)) return 'O início e o fim são em segundos, a partir de 0.';
          if (to && to <= from) return 'O fim precisa vir depois do início.';
          const point = stage.point();
          const order = {
            videoPath: path, model: model.value, startSeconds: from, seconds: to ? to - from : 0, fps: Number(fps.value),
            personX: point ? point.x : null, personY: point ? point.y : null,
            inPlace: inPlace.input.checked, fixFeet: feet.input.checked, smoothing: Number(smooth.value), loop: loop.input.checked, name: name.value.trim(),
          };
          onStart();
          // O diálogo fecha já: a extração continua no painel, com andamento e Cancelar.
          rpc.request('blender/motionExtract', { order, apply: !!target.value, armature: target.value }).then((result) => {
            onEnd(result.state);
            dialogs.toast(result.message, result.ok ? 'success' : 'info', 8000);
          }).catch((error) => {
            onError(error);
            dialogs.errorDialog('Animação de vídeo', errorMessage(error));
          });
          return true;
        },
      },
      { label: 'Cancelar', value: false },
    ],
    cancelValue: false,
  });
  stage.close();
  rpc.request('blender/motionVideo', { path: null }).catch(() => {});
}

/** "Movimentos…": os prontos no motor (aplicar, salvar) e as animações que já estão no Blender (tocar, parar, apagar). */
export async function openMotions({ connected, onState, onError }) {
  let status;
  try {
    status = await rpc.request('blender/motionStatus');
  } catch (error) {
    dialogs.errorDialog('Movimentos', errorMessage(error));
    return;
  }

  const rigs = await armatures(connected);
  const target = armaturePicker(rigs);
  const inPlace = check('No lugar', false, 'O personagem anda sem sair do lugar');
  await dialogs.modal({
    title: 'Movimentos',
    width: 720,
    body: ({ close, setError }) => {
      const applied = h('div', { class: 'bl-mesh' });
      const run = async (op, args) => {
        try {
          await rpc.request('blender/operation', { op, args: args || {} });
          setError('');
          await showApplied();
        } catch (error) {
          setError(errorMessage(error));
        }
      };

      async function showApplied() {
        if (!connected) return;
        const { animacoes } = await rpc.request('blender/operation', { op: 'listar_animacoes' });
        clear(applied);
        applied.append(h('div', { class: 'bl-avatar' }, h('b', { text: 'No Blender' }), h('span', { class: 'ag-spacer' }),
          smallButton('Parar a prévia', () => run('parar_animacao'), { disabled: !animacoes.length })));
        if (!animacoes.length) applied.append(h('p', { class: 'muted', text: 'Nenhuma animação de vídeo nesta cena.' }));
        for (const a of animacoes) {
          applied.append(h('div', { class: 'bl-avatar' },
            h('span', { class: 'ellipsis', text: a.nome }),
            h('span', { class: 'muted', text: `${a.armadura} · quadros ${a.inicio} a ${a.fim}` }),
            a.em_uso ? h('span', { class: 'badge native', text: 'em uso' }) : null,
            h('span', { class: 'ag-spacer' }),
            smallButton('Tocar', () => run('tocar_animacao', { animacao: a.nome })),
            smallButton('Apagar', () => run('apagar_animacao', { animacao: a.nome }), { title: 'Tira do Blender (Desfazer traz de volta). O movimento continua no motor.' })));
        }
      }

      showApplied().catch((error) => setError(errorMessage(error)));
      return h('div', { class: 'bl-mesh' },
        status.notice ? h('p', { class: 'field-hint', text: status.notice }) : null,
        rigs.length ? h('div', { class: 'row gap' }, field('Aplicar em', target), inPlace.el) : null,
        status.supported && !status.ready.length ? h('p', { class: 'muted', text: 'Ainda não há movimentos prontos: use "Animação de vídeo…".' }) : null,
        status.ready.map((m) => h('div', { class: 'bl-avatar' },
          h('span', { class: 'ellipsis', text: m.name, title: m.taskId }),
          h('span', { class: 'muted', text: `${seconds(m.seconds)} · ${m.fps} por segundo` }),
          m.warning ? h('span', { class: 'badge bl-nodist', text: 'confiança baixa', title: m.warning }) : null,
          h('span', { class: 'ag-spacer' }),
          smallButton('Aplicar', async (event) => {
            const pressed = event.currentTarget;
            pressed.disabled = true;
            try {
              const result = await rpc.request('blender/motionApply', { taskId: m.taskId, armature: target.value, inPlace: inPlace.input.checked });
              onState(result.state);
              dialogs.toast(result.message, result.ok ? 'success' : 'info', 8000);
              await showApplied();
            } catch (error) {
              onError(error);
              setError(errorMessage(error));
            } finally {
              pressed.disabled = false;
            }
          }, { disabled: !rigs.length, title: rigs.length ? '' : connected ? 'Não há esqueleto na cena' : 'O Blender está desconectado ou ocupado' }),
          smallButton('Salvar em arquivo…', async () => {
            try {
              const picked = await rpc.request('dialog/saveFile', { title: 'Salvar o movimento', defaultName: `${m.name.replace(/[\\/:*?"<>|]/g, '_') || 'movimento'}.glb`, filters: GLB_FILTER });
              if (!picked || !picked.path) return;
              dialogs.toast((await rpc.request('blender/motionSave', { taskId: m.taskId, path: picked.path })).message, 'success');
            } catch (error) {
              setError(errorMessage(error));
            }
          }))),
        applied);
    },
    buttons: [{ label: 'Fechar', value: null, primary: true }],
  });
}
