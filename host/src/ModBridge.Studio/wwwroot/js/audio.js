// Tela "Áudio": a IA ouve o microfone e o som do jogo, e a companheira fala. Aqui — e só aqui — cada uma é ligada.
// Mostra, por fonte, o volume de captação, o disparo com o medidor ao vivo, a sensibilidade da fala, o teste e o histórico
// (só em memória) do que foi ouvido ou descartado e por quê. O indicador da barra de status fica à vista enquanto o microfone estiver aberto.
// Protocolo (audio/*) no README.

import * as rpc from './rpc.js';
import { icons } from './icons.js';
import { modal, toast } from './dialogs.js';
import { h, clear, debounce, errorMessage } from './util.js';
import { formatBytes } from './ai.js';

let current = null; // AudioStateDto
let view = null; // o diálogo aberto
let editing = false; // há ajuste feito na tela ainda não gravado: um aviso do .NET não pode desfazê-lo
const indicator = h('span', { class: 'sb-audio', attrs: { role: 'status' } });

export function initAudio() {
  rpc.on('audio/changed', apply);
  rpc.on('audio/level', (l) => view && view.level(l));
  rpc.on('audio/heard', (item) => view && view.heard(item));
  rpc.request('audio/state').then(apply).catch((error) => console.warn('audio/state', error));
}

function apply(next) {
  current = editing && current ? { ...next, settings: current.settings } : next;
  renderIndicator();
  if (view) view.update();
}

// ---------------------------------------------------------------- indicador (barra de status)

export function audioIndicator() {
  renderIndicator();
  return indicator;
}

function renderIndicator() {
  clear(indicator);
  if (!current) return;
  const mic = current.microphone;
  const settings = current.settings.microphone;
  const open = mic.state === 'listening';
  const companion = current.settings.companion;
  if (!open && !settings.enabled && current.game.state !== 'listening' && !companion.enabled) return;

  if (open || settings.enabled) {
    const text = open ? (mic.testing ? 'Microfone em teste' : 'Microfone ouvindo') : mic.state === 'muted' ? 'Microfone mudo' : 'Microfone em espera';
    indicator.append(h('button', {
      type: 'button',
      class: `sb-item sb-button sb-mic mic-${open ? 'open' : mic.state}`,
      title: `${mic.reason || mic.device || text}\nClique para abrir a tela Áudio.`,
      onclick: () => openAudioDialog(),
    }, h('span', { class: 'btn-icon', html: icons.microphone }), document.createTextNode(text)));
  }

  if (settings.enabled) {
    indicator.append(h('button', {
      type: 'button',
      class: 'sb-item sb-button sb-mute',
      text: settings.muted ? 'Voltar a ouvir' : 'Silenciar',
      onclick: () => call('audio/mute', { muted: !current.settings.microphone.muted }),
    }));
  }

  if (current.game.state === 'listening') {
    indicator.append(h('button', { type: 'button', class: 'sb-item sb-button', text: 'Som do jogo ouvindo', onclick: () => openAudioDialog() }));
  }

  if (companion.enabled) {
    indicator.append(h('button', {
      type: 'button',
      class: 'sb-item sb-button sb-mute',
      title: current.voice.reason || 'A companheira fala em voz alta. O texto no jogo aparece sempre.',
      text: companion.muted ? 'Voltar a ouvir a companheira' : 'Silenciar a companheira',
      onclick: () => call('audio/voiceMute', { muted: !current.settings.companion.muted }),
    }));
  }
}

async function call(method, params) {
  try {
    const next = await rpc.request(method, params);
    if (next) apply(next);
    return true;
  } catch (error) {
    toast(errorMessage(error), 'error');
    return false;
  }
}

// ---------------------------------------------------------------- textos

const LEVEL = {
  silence: 'silêncio',
  noise: 'ruído ignorado',
  speech: 'fala',
  muted: 'mudo',
  waiting: 'esperando o dispositivo',
};

const REASON = {
  noise: 'ruído, não era fala',
  too_short: 'voz curta demais',
  no_speech: 'tecla apertada sem fala',
  vazia: 'nenhuma palavra entendida',
  sem_fala: 'a transcrição não achou fala',
  inventada: 'texto inventado pela transcrição',
  confianca_baixa: 'não deu para entender com certeza',
  echo: 'era o som do jogo saindo na caixa de som',
  own_voice: 'era a própria companheira falando',
  aside: 'só mostrou que estava ouvindo ("aham") enquanto ela falava',
  late: 'chegou tarde demais para transcrever',
  error: 'falha',
};

const SOURCES = {
  microphone: { title: 'Microfone', enable: 'A IA ouve o que eu falo' },
  game: { title: 'Som do jogo', enable: 'A IA ouve as falas do jogo' },
};

/** Tecla do navegador → código virtual do Windows (o mesmo `keyCode`), com nome para mostrar. */
function keyName(code) {
  if (code >= 0x30 && code <= 0x5a) return String.fromCharCode(code);
  if (code >= 0x70 && code <= 0x87) return `F${code - 0x6f}`;
  const names = { 0x04: 'Botão do meio', 0x05: 'Botão lateral 1', 0x06: 'Botão lateral 2', 0x09: 'Tab', 0x10: 'Shift', 0x11: 'Ctrl', 0x12: 'Alt', 0x14: 'Caps Lock', 0x20: 'Espaço' };
  return names[code] || `tecla ${code}`;
}

// ---------------------------------------------------------------- tela

export async function openAudioDialog() {
  if (view) return;
  try {
    current = await rpc.request('audio/state');
  } catch (error) {
    toast(errorMessage(error), 'error');
    return;
  }

  const body = h('div', { class: 'form audio-form' });
  view = buildView(body);
  view.update();
  rpc.request('audio/devices').then((list) => view && view.devices(list)).catch((error) => view && view.devicesFailed(errorMessage(error)));
  rpc.request('audio/outputs').then((list) => view && view.outputs(list)).catch((error) => view && view.outputsFailed(errorMessage(error)));
  call('audio/voiceRefresh');
  rpc.request('audio/history').then((list) => view && view.history(list)).catch(() => {});
  await modal({ title: 'Áudio', body, width: 860, buttons: [{ label: 'Fechar', value: true, primary: true }] });
  view = null;
  // Fechar a tela termina o teste: fora dela o dispositivo só abre com jogo e projeto.
  if (current.microphone.testing || current.game.testing) call('audio/test', { source: null });
  if (current.voice.state === 'speaking' && !current.settings.companion.enabled) call('audio/voiceTest', { text: '' });
}

function buildView(body) {
  const write = () => {
    editing = false;
    call('audio/save', current.settings);
  };
  const save = debounce(write, 250);
  const change = (source, patch, now = false) => {
    current.settings[source] = { ...current.settings[source], ...patch };
    if (now) {
      save.cancel();
      write();
    } else {
      editing = true;
      save();
    }
  };

  const cards = { microphone: sourceCard('microphone', change), game: sourceCard('game', change) };
  const voice = voiceSection(change);
  const models = modelSection();
  const log = historySection();
  body.append(
    h('p', { class: 'muted audio-intro', text: 'O que é ouvido fica neste computador: o áudio só existe na memória até virar texto, não é gravado e não sai pela internet. Tudo começa desligado, e só esta tela liga.' }),
    models.el,
    h('div', { class: 'audio-sources' }, cards.microphone.el, cards.game.el),
    voice.el,
    log.el);

  return {
    update() {
      cards.microphone.update();
      cards.game.update();
      models.update();
      voice.update();
    },
    outputs: (list) => voice.outputs(list),
    outputsFailed: (message) => voice.outputsFailed(message),
    level: (l) => cards[l.source].level(l),
    heard: (item) => log.add(item),
    history: (list) => log.fill(list),
    devices: (list) => cards.microphone.devices(list),
    devicesFailed: (message) => cards.microphone.devicesFailed(message),
  };
}

/** Controle deslizante com o valor ao lado. */
function slider({ label, hint, min, max, step, unit, get, set }) {
  const value = h('output', { class: 'audio-value' });
  const input = h('input', { type: 'range', min, max, step, attrs: { 'aria-label': label } });
  const show = () => { value.textContent = `${Number(input.value) > 0 && unit === 'dB' && max > 0 ? '+' : ''}${input.value} ${unit}`; };
  input.addEventListener('input', () => {
    show();
    set(Number(input.value));
  });
  return {
    el: h('label', { class: 'field' },
      h('span', { class: 'audio-label' }, h('span', { class: 'field-label', text: label }), value),
      input,
      hint ? h('span', { class: 'field-hint', text: hint }) : null),
    update() {
      if (document.activeElement !== input) input.value = get();
      show();
    },
  };
}

/** Medidor de −80 a 0 dB com a linha do disparo e o estado em palavras. */
function meter(get) {
  const fill = h('div', { class: 'audio-fill' });
  const line = h('div', { class: 'audio-trigger', title: 'Disparo' });
  const text = h('span', { class: 'audio-state' });
  const bar = h('div', { class: 'audio-meter', attrs: { role: 'meter', 'aria-label': 'Nível', 'aria-valuemin': -80, 'aria-valuemax': 0 } }, fill, line);
  const at = (db) => `${Math.max(0, Math.min(100, ((db + 80) / 80) * 100))}%`;
  return {
    el: h('div', { class: 'audio-meter-row' }, bar, text),
    trigger() { line.style.left = at(get().triggerDb); },
    idle(message) {
      fill.style.width = '0';
      bar.className = 'audio-meter';
      text.textContent = message;
    },
    level(l) {
      fill.style.width = at(l.rmsDb);
      bar.className = `audio-meter level-${l.state}`;
      bar.setAttribute('aria-valuenow', Math.round(l.rmsDb));
      text.textContent = l.limited ? `${LEVEL[l.state] || l.state} (alto demais: baixe o volume)` : LEVEL[l.state] || l.state;
    },
  };
}

function sourceCard(source, change) {
  const settings = () => current.settings[source];
  const status = () => current[source];
  const isMic = source === 'microphone';
  const enabled = h('input', { type: 'checkbox', onchange: () => change(source, { enabled: enabled.checked, muted: false }, true) });
  const statusText = h('p', { class: 'audio-status', attrs: { role: 'status' } });
  const bar = meter(settings);

  const gain = slider({
    label: 'Volume de captação', unit: 'dB', min: -30, max: 30, step: 1,
    get: () => settings().gainDb, set: (v) => change(source, { gainDb: v }),
  });
  const trigger = slider({
    label: 'Disparo', unit: 'dB', min: -80, max: 0, step: 1,
    hint: 'A linha no medidor. Abaixo dela o som é ignorado; acima, o detector decide se é fala.',
    get: () => settings().triggerDb,
    set: (v) => {
      change(source, { triggerDb: v });
      bar.trigger();
    },
  });
  const silence = slider({
    label: 'Silêncio que encerra a fala', unit: 'ms', min: 300, max: 2000, step: 100,
    get: () => settings().endSilenceMs, set: (v) => change(source, { endSilenceMs: v }),
  });
  const sensitivity = h('select', { class: 'input', onchange: () => change(source, { sensitivity: sensitivity.value }) },
    h('option', { value: 'low', text: 'Baixa: só fala clara' }),
    h('option', { value: 'medium', text: 'Média' }),
    h('option', { value: 'high', text: 'Alta: pega fala fraca e curta' }));

  const device = h('select', { class: 'input', onchange: () => change(source, { deviceId: device.value }, true) }, h('option', { value: '', text: 'Padrão do Windows' }));
  const deviceHint = h('span', { class: 'field-hint' });
  const echo = h('input', { type: 'checkbox', onchange: () => change(source, { cancelEcho: echo.checked }, true) });
  const talk = h('input', { type: 'checkbox', onchange: () => change(source, { pushToTalk: talk.checked }, true) });
  const key = h('button', {
    type: 'button',
    class: 'btn small',
    onclick: () => {
      key.textContent = 'Aperte uma tecla…';
      const done = (code) => {
        window.removeEventListener('keydown', onKey, true);
        window.removeEventListener('mousedown', onMouse, true);
        if (code) change(source, { talkKey: code }, true);
        key.textContent = keyName(settings().talkKey);
      };
      const onKey = (e) => {
        e.preventDefault();
        e.stopPropagation();
        done(e.key === 'Escape' ? 0 : e.keyCode);
      };
      const onMouse = (e) => {
        // Meio e laterais; o clique comum cancela.
        e.preventDefault();
        done({ 1: 0x04, 3: 0x05, 4: 0x06 }[e.button] || 0);
      };
      window.addEventListener('keydown', onKey, true);
      setTimeout(() => window.addEventListener('mousedown', onMouse, true));
    },
  });
  const test = h('button', { type: 'button', class: 'btn', onclick: () => call('audio/test', { source: status().testing ? null : source }) });

  const el = h('section', { class: 'audio-card' },
    h('h3', { text: SOURCES[source].title }),
    h('label', { class: 'check' }, enabled, h('span', { text: SOURCES[source].enable })),
    h('p', {
      class: 'field-hint',
      text: isMic
        ? 'Captura sozinho quando você fala, com um jogo conectado e um projeto que use a voz rodando. Prefira fones: com caixa de som, o jogo entra no microfone.'
        : 'Ouve só o jogo, nunca o resto do computador. Em jogo online isso pode incluir a voz de outras pessoas: avise-as ou deixe desligado. O que for ouvido aqui é só contexto, nunca uma ordem.',
    }),
    statusText,
    bar.el,
    isMic ? h('label', { class: 'field' }, h('span', { class: 'field-label', text: 'Dispositivo' }), device, deviceHint) : null,
    isMic ? h('div', { class: 'audio-talk' }, h('label', { class: 'check' }, talk, h('span', { text: 'Apertar para falar, com a tecla' })), key) : null,
    h('details', { class: 'more' }, h('summary', { text: 'Ajuste fino' }),
      gain.el,
      trigger.el,
      h('label', { class: 'field' }, h('span', { class: 'field-label', text: 'Sensibilidade da fala' }), sensitivity),
      silence.el,
      isMic ? h('label', { class: 'check' }, echo, h('span', { text: 'Descontar do microfone o que sai pela caixa de som (Windows 11)' })) : null),
    h('div', { class: 'audio-test' }, test));

  return {
    el,
    level(l) { bar.level(l); },
    devices(list) {
      clear(device);
      device.append(h('option', { value: '', text: 'Padrão do Windows' }), ...list.map((d) => h('option', { value: d.id, text: d.name })));
      const wanted = settings().deviceId;
      if (wanted && !list.some((d) => d.id === wanted)) device.append(h('option', { value: wanted, text: 'O escolhido (desconectado)' }));
      device.value = wanted;
      deviceHint.textContent = list.length ? '' : 'Nenhum microfone conectado.';
    },
    devicesFailed(message) { deviceHint.textContent = message; },
    update() {
      const s = settings();
      const st = status();
      enabled.checked = s.enabled;
      sensitivity.value = s.sensitivity;
      gain.update();
      trigger.update();
      silence.update();
      bar.trigger();
      if (isMic) {
        device.value = s.deviceId;
        talk.checked = s.pushToTalk;
        echo.checked = s.cancelEcho;
        key.textContent = keyName(s.talkKey);
      }

      const open = st.state === 'listening';
      statusText.textContent = open
        ? st.testing ? `Em teste: ${isMic ? 'fale algo e veja abaixo o que foi entendido' : 'o que o jogo disser aparece abaixo'}. Nada vai para a IA.` : `Ouvindo: ${st.device}.`
        : st.state === 'off' ? 'Desligado. O dispositivo está fechado.'
          : st.state === 'muted' ? 'Mudo. O dispositivo está fechado.'
            : `${st.reason || 'Em espera.'} O dispositivo está fechado.`;
      statusText.classList.toggle('open', open);
      if (!open) bar.idle('');
      test.textContent = st.testing ? 'Terminar o teste' : isMic ? 'Testar: fale algo' : 'Testar com o jogo';
    },
  };
}

/** "A companheira fala": a voz dela na saída de som. A voz e o modelo são escolhidos no motor-llm. */
function voiceSection(change) {
  const settings = () => current.settings.companion;
  const enabled = h('input', { type: 'checkbox', onchange: () => change('companion', { enabled: enabled.checked, muted: false }, true) });
  const stops = h('input', { type: 'checkbox', onchange: () => change('companion', { stopWhenISpeak: stops.checked }, true) });
  const soft = h('input', { type: 'checkbox', onchange: () => change('companion', { softInterrupt: soft.checked }, true) });
  const others = h('input', { type: 'checkbox', onchange: () => change('companion', { othersHear: others.checked }, true) });
  const directional = h('input', { type: 'checkbox', onchange: () => change('companion', { directional: directional.checked }, true) });
  const minimum = slider({
    label: 'Volume mínimo de longe', unit: '%', min: 0, max: 100, step: 5,
    hint: 'Quando a voz sai por este computador, ela não fica mais baixa que isto, por mais longe que a companheira esteja.',
    get: () => settings().minimumVolume, set: (v) => change('companion', { minimumVolume: v }),
  });
  const status = h('p', { class: 'audio-status', attrs: { role: 'status' } });
  const online = h('p', { class: 'audio-online' });
  const volume = slider({
    label: 'Volume da voz', unit: '%', min: 0, max: 100, step: 5,
    get: () => settings().volume, set: (v) => change('companion', { volume: v }),
  });
  const device = h('select', { class: 'input', onchange: () => change('companion', { deviceId: device.value }, true) }, h('option', { value: '', text: 'Padrão do Windows' }));
  const deviceHint = h('span', { class: 'field-hint' });
  const phrase = h('input', { type: 'text', class: 'input', maxLength: 200, value: 'Oi! Vamos por ali, tem uma caverna depois da ponte.', attrs: { 'aria-label': 'Frase do teste' } });
  let testing = false; // pediu o teste e a voz ainda não saiu
  const test = h('button', {
    type: 'button',
    class: 'btn',
    onclick: async () => {
      const speaking = current.voice.state === 'speaking';
      testing = !speaking && !!phrase.value.trim();
      await call('audio/voiceTest', { text: speaking ? '' : phrase.value });
    },
  });

  return {
    el: h('section', { class: 'audio-card audio-voice' },
      h('h3', { text: 'A companheira fala' }),
      h('label', { class: 'check' }, enabled, h('span', { text: 'Ouvir a companheira em voz alta' })),
      h('p', { class: 'field-hint', text: 'O texto continua aparecendo no jogo. Prefira fones: com caixa de som, sem o desconto de eco do Windows 11, a voz dela entra no microfone e ela demora mais a se calar.' }),
      status,
      online,
      volume.el,
      h('label', { class: 'check' }, directional, h('span', { text: 'A voz vem de onde ela está' })),
      minimum.el,
      h('label', { class: 'check' }, others, h('span', { text: 'Quem joga comigo também ouve' })),
      h('p', { class: 'field-hint', text: 'No Minecraft, quem está perto dela e tem o mod do ModBridge ouve a voz dela pelo jogo; só a voz gerada é enviada, nunca o seu microfone.' }),
      h('label', { class: 'field' }, h('span', { class: 'field-label', text: 'Saída de som (quando não sai pelo jogo)' }), device, deviceHint),
      h('label', { class: 'check' }, stops, h('span', { text: 'Ela se cala quando eu começo a falar (precisa do microfone ligado)' })),
      h('label', { class: 'check' }, soft, h('span', { text: '"Aham", tosse e risada não a interrompem (ela só baixa a voz)' })),
      h('div', { class: 'audio-test row' }, phrase, test)),
    outputs(list) {
      clear(device);
      device.append(h('option', { value: '', text: 'Padrão do Windows' }), ...list.map((d) => h('option', { value: d.id, text: d.name })));
      const wanted = settings().deviceId;
      if (wanted && !list.some((d) => d.id === wanted)) device.append(h('option', { value: wanted, text: 'A escolhida (desconectada)' }));
      device.value = wanted;
      deviceHint.textContent = list.length ? '' : 'Nenhuma saída de som conectada.';
    },
    outputsFailed(message) { deviceHint.textContent = message; },
    update() {
      const s = settings();
      const v = current.voice;
      enabled.checked = s.enabled;
      stops.checked = s.stopWhenISpeak;
      soft.checked = s.softInterrupt;
      soft.disabled = !s.stopWhenISpeak;
      directional.checked = s.directional;
      others.checked = s.othersHear;
      minimum.el.hidden = !s.directional;
      minimum.update();
      volume.update();
      device.value = s.deviceId;
      const speaking = v.state === 'speaking';
      if (speaking || v.reason) testing = false;
      const who = [v.voice && `voz ${v.voice}`, v.model].filter(Boolean).join(', ');
      status.textContent = speaking ? `Falando (${who}).`
        : testing ? 'Preparando a voz…'
          : v.state === 'muted' ? 'Muda.'
            : v.reason || `${v.state === 'off' ? 'Desligada' : 'Pronta'}${who ? `: ${who}` : ''}. A voz é escolhida no motor-llm.${v.model && !v.emotions ? ' Este modelo não interpreta emoções.' : ''}`;
      status.classList.toggle('open', speaking);
      online.hidden = !v.online;
      online.textContent = v.online ? `Atenção: esta voz é online. O texto de cada fala dela sai do seu computador para ${v.model.split(':')[0]}, que pode cobrar por isso.` : '';
      test.textContent = speaking ? 'Parar' : 'Testar a voz';
    },
  };
}

function modelSection() {
  const select = h('select', {
    class: 'input',
    onchange: () => {
      current.settings.model = select.value;
      call('audio/save', current.settings);
    },
  });
  const language = h('select', {
    class: 'input',
    onchange: () => {
      current.settings.language = language.value;
      call('audio/save', current.settings);
    },
  }, [['pt', 'Português'], ['en', 'Inglês'], ['es', 'Espanhol'], ['fr', 'Francês'], ['de', 'Alemão'], ['it', 'Italiano'], ['ja', 'Japonês'], ['auto', 'Detectar (mais lento)']].map(([value, text]) => h('option', { value, text })));
  const words = h('input', {
    type: 'text',
    class: 'input',
    maxLength: 400,
    placeholder: 'ex.: Nova, Whiterun, poção, baú',
    onchange: () => {
      current.settings.vocabulary = words.value;
      call('audio/save', current.settings);
    },
  });
  const note = h('p', { class: 'audio-model-note', attrs: { role: 'status' } });
  const download = h('button', { type: 'button', class: 'btn primary small', onclick: () => call('audio/downloadModel', { model: chosen() ? chosen().name : '' }) });
  const chosen = () => current.models.find((m) => (current.settings.model ? m.name === current.settings.model : m.recommended));

  const el = h('section', { class: 'audio-model' },
    h('div', { class: 'row' },
      h('label', { class: 'field grow' }, h('span', { class: 'field-label', text: 'Modelo de fala' }), select),
      h('label', { class: 'field' }, h('span', { class: 'field-label', text: 'Idioma falado' }), language),
      h('label', { class: 'field grow' }, h('span', { class: 'field-label', text: 'Nomes e palavras do jogo' }), words)),
    h('div', { class: 'audio-download' }, note, download));

  return {
    el,
    update() {
      const signature = JSON.stringify(current.models.map((m) => m.name));
      if (select.dataset.list !== signature) {
        select.dataset.list = signature;
        clear(select);
        select.append(...current.models.map((m) => h('option', { value: m.name, text: m.recommended ? `${m.name} (recomendado)` : m.name })));
      }

      const m = chosen();
      select.disabled = !current.models.length;
      select.value = m ? m.name : '';
      language.value = current.settings.language;
      if (document.activeElement !== words) words.value = current.settings.vocabulary;
      const needs = !!m && !m.downloaded && !m.downloading;
      note.textContent = current.modelProblem
        || (!m ? 'Ligue uma fonte ou faça um teste para consultar o motor-llm.'
          : m.downloading ? `Baixando ${formatBytes(m.downloadedBytes)} de ${formatBytes(m.bytes)}…`
            : m.error ? `O download falhou: ${m.error}`
              : needs ? `Para transformar fala em texto, falta baixar este modelo (${formatBytes(m.bytes)}). Ele roda no processador, sem usar a placa de vídeo.`
                : m.description);
      download.hidden = !needs || !!current.modelProblem;
      download.textContent = m ? `Baixar ${formatBytes(m.bytes)}` : '';
    },
  };
}

function historySection() {
  const list = h('ul', { class: 'audio-history' });
  const empty = h('p', { class: 'field-hint', text: 'Nada ainda. O que for ouvido ou descartado aparece aqui, com o motivo. Some ao fechar o ModBridge.' });
  const row = (item) => {
    const detail = [
      `${(item.durationMs / 1000).toFixed(1)} s`,
      `${Math.round(item.db)} dB`,
      `fala ${Math.round(item.speech * 100)}%`,
      item.confidence ? `certeza ${Math.round(item.confidence * 100)}%` : '',
      item.elapsedMs ? `${item.elapsedMs} ms` : '',
    ].filter(Boolean).join(' · ');
    return h('li', { class: item.heard ? 'heard' : 'discarded' },
      h('span', { class: 'audio-when', text: new Date(item.atMs).toLocaleTimeString('pt-BR') }),
      h('span', { class: 'audio-where', text: `${SOURCES[item.source].title}${item.testing ? ' (teste)' : ''}` }),
      h('span', { class: 'audio-what', text: item.heard ? `"${item.text}"` : `Descartado: ${REASON[item.reason] || item.reason}${item.text ? ` ("${item.text}")` : ''}` }),
      h('span', { class: 'audio-detail', text: detail }));
  };
  const show = () => { empty.hidden = list.childElementCount > 0; };
  return {
    el: h('section', null,
      h('div', { class: 'audio-history-head' },
        h('h3', { text: 'Ouvido e descartado' }),
        h('button', {
          type: 'button',
          class: 'btn small',
          text: 'Limpar',
          onclick: async () => {
            await call('audio/clearHistory');
            clear(list);
            show();
          },
        })),
      empty,
      list),
    add(item) {
      list.prepend(row(item));
      while (list.childElementCount > 60) list.lastChild.remove();
      show();
    },
    fill(items) {
      clear(list);
      list.append(...items.map(row));
      show();
    },
  };
}
