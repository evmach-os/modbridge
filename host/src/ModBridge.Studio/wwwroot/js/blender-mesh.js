// "Gerar modelo 3D" do painel Blender: texto → 3D ou imagem → 3D pelo motor-llm (blender/mesh*), no painel ou a pedido da IA.
// Gerador por API: aceite com o texto do motor, custo na tela e uma confirmação A CADA geração. O .NET confere tudo de novo.

import * as rpc from './rpc.js';
import { h, clear, debounce, errorMessage, basename } from './util.js';
import * as dialogs from './dialogs.js';
import * as ai from './ai.js';

const IMAGE_FILTER = [{ name: 'Imagens (png, jpg, webp)', extensions: ['png', 'jpg', 'jpeg', 'webp'] }];
const GLB_FILTER = [{ name: 'Modelo 3D (.glb)', extensions: ['glb'] }];
const BONES = ['mao_direita', 'mao_esquerda', 'cabeca', 'pescoco', 'peito', 'cintura', 'quadril'];
const LIMITS = 'Para objetos e adereços, não para pessoas. A malha vem parada, sem esqueleto: presa a um osso, ela acompanha esse osso, '
  + 'mas não vira um personagem que anda. Personagens são criados pela IA do painel, sempre adultos e vestidos.';

/** A descrição que a IA pediu ainda aberta: {id, close}. */
let asking = null;

function field(label, input, hint) {
  return h('label', { class: 'field' }, h('span', { class: 'field-label', text: label }), input, hint ? h('span', { class: 'field-hint', text: hint }) : null);
}

const isPaid = (provider) => provider !== 'local';

/** O melhor modelo local: é nele que o motor aperfeiçoa. */
const REFINER = 'trellis2-1024';

/** Nome e explicação de um modelo local (o motor manda "Nome: explicação"). */
function describeLocal(m) {
  const cut = (m.description || '').indexOf(': ');
  return cut > 0 ? { name: m.description.slice(0, cut), about: m.description.slice(cut + 2) } : { name: m.id, about: m.description || '' };
}

/** O valor "provedor|modelo" do padrão do motor. Sem modelo no nome: o melhor instalado (local) ou o primeiro do provedor. */
function defaultGenerator(status) {
  const [id, model] = (status.default || 'local').split(/:(.*)/);
  const provider = status.providers.find((p) => p.id === id);
  if (!provider || !provider.models.length) return '';
  return `${id}|${model || (isPaid(id) ? provider.models[0] : provider.models[provider.models.length - 1]).id}`;
}

/** Os campos de como a malha entra na cena. */
function placementFields(initial = {}) {
  const name = h('input', { type: 'text', class: 'input', value: initial.name || 'Objeto gerado', attrs: { maxlength: 40 } });
  const size = h('input', { type: 'number', class: 'input', value: String(Math.round((initial.sizeM || 0.3) * 100)), min: '1', max: '5000', step: '1' });
  const bone = h('select', { class: 'input' }, h('option', { value: '', text: 'Solto na cena, com a base no chão' }),
    BONES.map((b) => h('option', { value: b, text: b.replace('_', ' ').replace('mao', 'mão').replace('cabeca', 'cabeça').replace('pescoco', 'pescoço') })));
  const asked = initial.bone || '';
  if (asked && !BONES.includes(asked)) bone.appendChild(h('option', { value: asked, text: asked.replace('_', ' ') }));
  bone.value = asked;
  const turn = h('select', { class: 'input' }, [[0, 'Frente do gerador'], [90, 'Virar 90°'], [180, 'Virar 180°'], [270, 'Virar 270°']]
    .map(([v, text]) => h('option', { value: String(v), text })));
  const detail = h('select', { class: 'input' }, [[8000, 'Leve (8 mil triângulos)'], [20000, 'Médio (20 mil)'], [60000, 'Detalhado (60 mil)']]
    .map(([v, text]) => h('option', { value: String(v), text })));
  detail.value = '20000';
  const free = h('input', { type: 'checkbox' });
  return {
    el: h('div', { class: 'bl-mesh-grid' },
      field('Nome', name), field('Maior lado (cm)', size), field('Prender em', bone), field('Orientação', turn), field('Detalhe', detail),
      h('label', { class: 'ag-check', title: 'Vai para os créditos do avatar. Sem isto, um avatar com esta malha fica marcado como "não distribuir".' },
        free, 'Posso distribuir o resultado')),
    error: () => (size.valueAsNumber >= 1 && size.valueAsNumber <= 5000 ? null : 'O tamanho vai de 1 a 5000 cm.'),
    value: () => ({
      name: name.value.trim(), sizeM: size.valueAsNumber / 100, bone: bone.value, character: initial.character || null,
      turn: Number(turn.value), triangles: Number(detail.value), redistributable: free.checked,
    }),
  };
}

/** Aceite (com o texto do motor) e confirmação do gasto. Devolve o pedido confirmado, ou uma frase de erro, ou false. */
async function confirmPaid(order, providerName) {
  // Sempre pergunta ao motor: o aceite pode ter sido dado para uma versão anterior do texto, ou revogado.
  if (!(await ai.openConsentDialog({ purpose: `Para gerar 3D com ${providerName}` }))) return 'Sem o aceite, nada é enviado. O gerador deste computador não precisa dele.';
  const cost = await rpc.request('blender/meshEstimate', order);
  const known = cost.cost.usd != null || cost.cost.credits != null;
  const ok = await dialogs.confirmDialog({
    title: `Gerar com ${providerName}?`,
    message: `Custo previsto: ${cost.text}${known && cost.cost.source ? ` (${cost.cost.source})` : ''}, cobrado na sua conta em ${providerName}.\n\n`
      + `${order.imagePath ? 'A imagem e a descrição saem' : 'A descrição sai'} deste computador. Esta confirmação vale só para esta geração.`,
    okLabel: known ? `Gerar por ${cost.text}` : 'Gerar mesmo sem saber o custo',
    cancelLabel: 'Não gerar',
  });
  return ok ? { ...order, paidConfirmed: true, shownCost: cost.cost } : false;
}

/**
 * O diálogo da geração. ask: pedido da IA ({description, placement}), ou nulo. submit(order) roda ao confirmar e pode lançar (o
 * erro aparece no diálogo). Devolve true se o usuário mandou gerar.
 */
async function meshDialog({ ask = null, connected = true, onClose, submit }) {
  let status;
  try {
    status = await rpc.request('blender/meshStatus');
  } catch (error) {
    await dialogs.errorDialog('Gerar modelo 3D', errorMessage(error));
    return false;
  }

  if (!status.providers.length) {
    await dialogs.errorDialog('Gerar modelo 3D', 'Este motor-llm não gera modelos 3D: atualize o motor.');
    return false;
  }

  let image = '';
  const prompt = h('textarea', {
    class: 'input ag-prompt', value: ask ? ask.description : '', placeholder: 'ex.: caneca de cerâmica azul com alça', attrs: { 'aria-label': 'Descrição do objeto' }, oninput: () => sync(),
  });
  const imageName = h('span', { class: 'muted ellipsis' });
  const clearImage = h('button', { type: 'button', class: 'link-btn', text: 'tirar', onclick: () => { image = ''; sync(); } });
  const pick = h('button', {
    type: 'button', class: 'btn small', text: 'Escolher imagem…', onclick: async () => {
      const picked = await rpc.request('dialog/pickFile', { title: 'Imagem de um objeto', filters: IMAGE_FILTER });
      if (picked && picked.path) { image = picked.path; sync(); }
    },
  });
  let chosen = '';
  const generator = h('select', { class: 'input', onchange: () => { chosen = generator.value; sync(); } });
  const badge = h('div', { class: 'row gap' });
  const notice = h('p', { class: 'field-hint' });
  const quality = h('input', { type: 'checkbox', onchange: () => sync() });
  const qualityRow = h('label', { class: 'ag-check' }, quality, 'Qualidade alta (mais cara)');
  const cost = h('p', { class: 'bl-mesh-cost', attrs: { 'aria-live': 'polite' } });
  const place = placementFields(ask ? ask.placement : {});

  const choice = () => {
    const [provider, model] = (generator.value || '|').split('|');
    const info = status.providers.find((p) => p.id === provider);
    return { provider, model, info };
  };
  const draft = () => {
    const { provider, model } = choice();
    return { provider, model, prompt: prompt.value.trim(), imagePath: image || null, highQuality: isPaid(provider) && quality.checked, paidConfirmed: false, shownCost: null, placement: place.value() };
  };

  /** O gerador escolhido parte de uma imagem, e ainda não há uma. */
  const needsImage = () => {
    const { model, info } = choice();
    const m = info && info.models.find((x) => x.id === model);
    return !image && !!m && !m.textTo3D;
  };

  let round = 0;
  const estimate = debounce(async () => {
    const mine = ++round;
    const { provider } = choice();
    if (!provider) { cost.textContent = ''; return; }
    if (!isPaid(provider)) { cost.textContent = 'Sem custo: roda neste computador.'; return; }
    try {
      const result = await rpc.request('blender/meshEstimate', draft());
      if (mine === round) cost.textContent = `Custo previsto: ${result.text}. Você confirma antes de gerar.`;
    } catch (error) {
      if (mine === round) cost.textContent = errorMessage(error);
    }
  }, 200);

  /** Os deste computador pelo nome, com o padrão do motor marcado; os que faltam configurar aparecem, mas não dá para escolher. */
  function sync() {
    clear(generator);
    const kind = image ? 'imageTo3D' : 'textTo3D';
    // O deste computador vem primeiro. Um gerador pago nunca é o padrão: só entra se o usuário o escolher.
    const providers = [...status.providers].sort((a, b) => isPaid(a.id) - isPaid(b.id));
    const standard = defaultGenerator(status);
    generator.appendChild(h('option', { value: '', text: 'Escolha o gerador…' }));
    for (const p of providers) {
      const paid = isPaid(p.id);
      const group = h('optgroup', { attrs: { label: paid ? `${p.name} (online, pago)` : 'Neste computador (sem custo)' } });
      for (const m of p.models.filter((x) => x[kind] || !paid)) {
        const value = `${p.id}|${m.id}`;
        const marks = [
          value === standard ? 'padrão do motor' : '',
          p.isReady ? '' : paid ? 'sem chave no motor' : 'não instalado',
          // Dá para escolher antes da imagem: Gerar é que cobra a imagem.
          m[kind] ? '' : 'usa uma imagem',
        ].filter(Boolean).join(', ');
        group.appendChild(h('option', { value, disabled: !p.isReady, text: `${paid ? m.id : describeLocal(m).name}${marks ? ` (${marks})` : ''}` }));
      }
      if (!paid && !p.models.length) group.appendChild(h('option', { value: 'local|', disabled: true, text: 'Nenhum instalado: baixe na tela 3D do motor-llm' }));
      if (group.childElementCount) generator.appendChild(group);
    }
    const usable = [...generator.options].filter((o) => !o.disabled && o.value);
    const locals = usable.filter((o) => o.value.startsWith('local|'));
    generator.value = (usable.find((o) => o.value === chosen) || locals.find((o) => o.value === standard) || locals[locals.length - 1] || { value: '' }).value;
    const { provider, model, info } = choice();
    imageName.textContent = image ? basename(image) : needsImage() ? 'falta a imagem do objeto' : 'sem imagem: gera só pela descrição';
    clearImage.hidden = !image;
    clear(badge);
    if (provider) {
      badge.appendChild(h('span', { class: isPaid(provider) ? 'badge online' : 'badge', text: isPaid(provider) ? `${info.name} · dados saem do computador · pago` : 'local' }));
    }
    const local = provider && !isPaid(provider) ? describeLocal(info.models.find((m) => m.id === model) || { id: model }) : null;
    notice.textContent = local
      ? `${local.about} ${needsImage() ? 'Este gerador parte de uma imagem do objeto: escolha uma acima.' : 'Nada sai do computador.'}`.trim()
      : provider ? info.notice
        : usable.length ? 'Os geradores online são pagos e mandam os dados para o provedor.'
          : 'Nenhum gerador pronto: instale o deste computador ou ponha a chave de um provedor na tela 3D do motor-llm.';
    qualityRow.hidden = !provider || !isPaid(provider);
    estimate();
  }

  sync();
  return dialogs.modal({
    title: ask ? 'A IA quer gerar um objeto 3D' : 'Gerar modelo 3D',
    width: 620,
    body: ({ close }) => {
      if (onClose) onClose(() => close(false));
      return h('div', { class: 'bl-mesh' },
        ask ? h('p', { class: 'modal-message', text: 'Nada é gerado sem você. Confira, escolha o gerador ou recuse: a IA tenta de outro jeito.' }) : null,
        field('Descrição do objeto', prompt),
        h('div', { class: 'row gap' }, pick, imageName, clearImage),
        h('p', { class: 'field-hint', text: 'Melhor imagem: um objeto só, inteiro, visto de frente e na altura dele, com fundo transparente ou de uma cor.' }),
        field('Gerador', generator), badge, notice, qualityRow, cost,
        place.el,
        connected ? null : h('p', { class: 'field-hint', text: 'O Blender não está conectado: o modelo fica em "Gerados", para salvar ou importar depois.' }),
        h('p', { class: 'field-hint', text: LIMITS }));
    },
    buttons: [
      {
        label: 'Gerar', primary: true, value: true,
        validate: async () => {
          const order = draft();
          if (!order.provider) return 'Escolha um gerador pronto.';
          if (!order.imagePath && !order.prompt) return 'Descreva o objeto ou escolha uma imagem dele.';
          if (needsImage()) return 'Este gerador parte de uma imagem: escolha uma imagem do objeto.';
          if (place.error()) return place.error();
          let final = order;
          if (isPaid(order.provider)) {
            final = await confirmPaid(order, choice().info.name);
            if (!final || typeof final === 'string') return final || false;
          }
          return submit(final);
        },
      },
      { label: ask ? 'Recusar' : 'Cancelar', value: false },
    ],
    cancelValue: false,
  });
}

/** "Gerar modelo 3D…". onStart/onEnd avisam o painel; o andamento chega por blender/meshProgress. */
export async function generate({ connected, onStart, onEnd, onError }) {
  await meshDialog({
    connected,
    submit: (order) => {
      onStart();
      // O diálogo fecha já: a geração continua no painel, com andamento e Cancelar.
      rpc.request('blender/meshGenerate', order).then((result) => {
        onEnd(result.state);
        dialogs.toast(result.message, result.ok ? 'success' : 'info', 8000);
      }).catch(async (error) => {
        onError(error);
        if (error.code === 'consent') {
          await ai.openConsentDialog({ purpose: 'Para gerar 3D por API' });
        } else {
          dialogs.errorDialog('Gerar modelo 3D', errorMessage(error));
        }
      });
      return true;
    },
  });
}

/** A IA pediu uma malha: o usuário decide. Fechar o diálogo é recusar. */
export async function answerAsk({ id, description, placement }, log) {
  asking = { id, close: null };
  let sent = false;
  await meshDialog({
    ask: { description, placement },
    onClose: (close) => { if (asking && asking.id === id) asking.close = close; else close(); },
    submit: async (order) => {
      await rpc.request('blender/meshAnswer', { id, order });
      sent = true;
      return true;
    },
  });
  if (asking && asking.id === id) asking = null;
  if (sent) {
    log.add({ kind: 'status', text: 'Você aceitou gerar o objeto.', detail: description });
  } else {
    log.add({ kind: 'status', text: 'O objeto não foi gerado (recusado ou parado).', detail: description });
    rpc.request('blender/meshAnswer', { id, order: null }).catch(() => {});
  }
}

/** O pedido da IA acabou (respondido ou parado): fecha a pergunta. */
export function closeAsk({ id }) {
  if (!asking || asking.id !== id) return;
  const { close } = asking;
  asking = null;
  if (close) close();
}

/** Modelos prontos que o motor guarda: importar ou salvar em arquivo, sem gerar (nem pagar) de novo. */
export async function openGenerated({ connected, busy, onState, onStart, onError }) {
  let status;
  try {
    status = await rpc.request('blender/meshStatus');
  } catch (error) {
    dialogs.errorDialog('Modelos gerados', errorMessage(error));
    return;
  }

  const refiner = status.providers.some((p) => p.id === 'local' && p.models.some((m) => m.id === REFINER));
  const localName = (id) => {
    const m = status.providers.filter((p) => p.id === 'local').flatMap((p) => p.models).find((x) => x.id === id);
    return m ? describeLocal(m).name : id;
  };
  await dialogs.modal({
    title: 'Modelos gerados',
    width: 780,
    body: ({ close, setError }) => h('div', { class: 'bl-mesh' },
      h('p', { class: 'modal-detail', text: 'Ficam guardados no motor-llm. Importar ou salvar de novo não custa nada.' }),
      status.ready.some((m) => m.canRefine)
        ? h('p', { class: 'field-hint', text: refiner
          ? '"Aperfeiçoar" refaz a superfície e a textura no TRELLIS.2 1024, com a mesma forma e as mesmas fotos. Leva alguns minutos e a original fica. Não conserta uma forma errada.'
          : 'Para aperfeiçoar uma peça, baixe o TRELLIS.2 1024 na tela 3D do motor-llm.' })
        : null,
      status.ready.length ? null : h('p', { class: 'muted', text: 'Ainda não há modelos prontos.' }),
      status.ready.map((m) => h('div', { class: 'bl-avatar' },
        h('span', { class: 'ellipsis', text: m.prompt || 'A partir de uma imagem', title: m.taskId }),
        h('span', { class: 'badge', text: (status.providers.find((p) => p.id === m.provider) || {}).name || m.provider }),
        m.provider === 'local' && m.model ? h('span', { class: 'badge', text: localName(m.model) }) : null,
        m.isRefined ? h('span', { class: 'badge native', text: 'aperfeiçoada' }) : null,
        m.optimization ? h('span', {
          class: 'badge native', text: `leve, ${USES.find((u) => u.id === m.optimization.use).label.toLowerCase()}`,
          title: `${(Math.floor(m.optimization.similarity * 1000) / 10).toLocaleString('pt-BR')}% igual à original, que tem ${m.optimization.trianglesBefore.toLocaleString('pt-BR')} triângulos`,
        }) : null,
        h('span', { class: 'muted', text: `${m.triangles.toLocaleString('pt-BR')} triângulos · ${m.cost}` }),
        h('span', { class: 'ag-spacer' }),
        m.canRefine ? h('button', {
          type: 'button', class: 'btn small', text: 'Aperfeiçoar', disabled: !refiner || busy,
          title: !refiner ? 'Baixe o TRELLIS.2 1024 na tela 3D do motor-llm' : busy ? 'Espere a geração em andamento' : 'Refaz a superfície e a textura; a peça de agora continua na lista',
          onclick: () => { close(null); derive('blender/meshRefine', { taskId: m.taskId }, 'Aperfeiçoar o modelo 3D', { onState, onStart, onError }); },
        }) : null,
        m.canOptimize ? h('button', {
          type: 'button', class: 'btn small', text: 'Otimizar…', disabled: busy,
          title: busy ? 'Espere a geração em andamento' : 'Uma versão com muito menos triângulos, igual aos olhos; a peça de agora continua na lista',
          onclick: () => { close(null); optimize(m, { onState, onStart, onError }); },
        }) : null,
        h('button', {
          type: 'button', class: 'btn small', text: 'Importar…', disabled: !connected, title: connected ? '' : 'Conecte o Blender primeiro',
          onclick: () => { close(null); importReady(m, onState); },
        }),
        h('button', {
          type: 'button', class: 'btn small', text: 'Salvar em arquivo…',
          onclick: async () => {
            try {
              const picked = await rpc.request('dialog/saveFile', { title: 'Salvar o modelo 3D', defaultName: 'modelo.glb', filters: GLB_FILTER });
              if (!picked || !picked.path) return;
              dialogs.toast((await rpc.request('blender/meshSave', { taskId: m.taskId, path: picked.path })).message, 'success');
            } catch (error) {
              setError(errorMessage(error));
            }
          },
        })))),
    buttons: [{ label: 'Fechar', value: null, primary: true }],
  });
}

/** De que distância o objeto otimizado será visto. */
const USES = [
  { id: 'near', label: 'Perto', hint: 'arma na mão, item examinado' },
  { id: 'normal', label: 'Normal', hint: 'objetos do cenário' },
  { id: 'far', label: 'Longe', hint: 'muitos ao fundo' },
];

async function optimize(model, on) {
  const select = h('select', { class: 'input' }, USES.map((u) => h('option', { value: u.id, text: `${u.label}: ${u.hint}` })));
  select.value = 'normal';
  const go = await dialogs.modal({
    title: 'Otimizar para jogo',
    width: 520,
    body: h('div', { class: 'bl-mesh' },
      h('p', { class: 'modal-detail', text: `Esta peça tem ${model.triangles.toLocaleString('pt-BR')} triângulos. O motor-llm procura a menor malha que ainda fica igual e guarda o detalhe nas texturas. Leva perto de um minuto; a original não muda.` }),
      h('label', { class: 'field' }, h('span', { text: 'De que distância o objeto será visto?' }), select)),
    buttons: [{ label: 'Otimizar', primary: true, value: true }, { label: 'Cancelar', value: false }],
    cancelValue: false,
  });
  if (go) derive('blender/meshOptimize', { taskId: model.taskId, use: select.value }, 'Otimizar para jogo', on);
}

/** Uma peça nova a partir de outra; o andamento e o Cancelar ficam no painel, como numa geração. */
function derive(method, params, title, { onState, onStart, onError }) {
  onStart();
  rpc.request(method, params).then((result) => {
    onState(result.state);
    dialogs.toast(result.message, result.ok ? 'success' : 'info', 8000);
  }).catch((error) => {
    onError(error);
    dialogs.errorDialog(title, errorMessage(error));
  });
}

async function importReady(model, onState) {
  const place = placementFields({ name: (model.prompt || '').slice(0, 40) });
  await dialogs.modal({
    title: 'Importar o modelo gerado',
    width: 560,
    body: h('div', { class: 'bl-mesh' }, place.el, h('p', { class: 'field-hint', text: LIMITS })),
    buttons: [
      {
        label: 'Importar', primary: true, value: true,
        validate: async () => {
          if (place.error()) return place.error();
          const result = await rpc.request('blender/meshImport', { taskId: model.taskId, placement: place.value() });
          onState(result.state);
          return true;
        },
      },
      { label: 'Cancelar', value: false },
    ],
    cancelValue: false,
  });
}
