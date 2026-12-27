// "Perfis de IA do código": o editor da seção "ai" do manifesto, para scripts que citam um perfil pelo nome ([Brain(Profile = "x")],
// ctx.Ai("x")). Fica em Opções › Avançado; quem não programa escolhe a IA do projeto nas próprias Opções.

import * as rpc from './rpc.js';
import { state, on } from './state.js';
import { h, clear, errorMessage } from './util.js';
import * as dialogs from './dialogs.js';
import * as editor from './editor.js';
import * as projectAi from './project-ai.js';
import { testBox } from './ai-test.js';
import {
  defaultModelSetting, ensureOnlineConsent, isOnlineName, modelChoiceLabel, ONLINE_NOTICE, onlineBadge, providerLabel, providerOf, sameModel,
} from './ai.js';

const IMAGE_TOKENS = [70, 140, 280, 560, 1120];
const DEFAULT_PROFILE = 'padrao';

// ---------------------------------------------------------------- perfis (ai/profiles)

function emptyProfile(name) {
  return {
    name,
    model: '',
    device: null,
    preload: false,
    system: '',
    maxTokens: null,
    temperature: null,
    think: null,
    priority: 0,
    imageTokens: 140,
    contextTokens: 600,
    conversationTokens: 8192,
    fallback: [],
    timeoutMs: 20000,
    maxCallsPerMinute: 0,
  };
}

function normalizeProfiles(dto) {
  const list = ((dto && dto.profiles) || []).map((p) => ({ ...emptyProfile(p.name), ...p, fallback: [...(p.fallback || [])] }));
  if (!list.some((p) => p.name === DEFAULT_PROFILE)) list.unshift(emptyProfile(DEFAULT_PROFILE));
  return {
    defaultProfile: (dto && dto.defaultProfile) || DEFAULT_PROFILE,
    address: (dto && dto.address) || '',
    trace: !dto || dto.trace !== false,
    fromProject: !!(dto && dto.fromProject),
    warning: (dto && dto.warning) || '',
    profiles: list,
  };
}

/** Perfil → formato do ai/saveProfiles (inteiros sempre números: o .NET não aceita nulo neles). */
function serializeProfile(p) {
  const int = (value, fallback) => {
    const n = Number.parseInt(value, 10);
    return Number.isFinite(n) ? n : fallback;
  };
  const optionalInt = (value) => {
    if (value === null || value === undefined || String(value).trim() === '') return null;
    const n = Number.parseInt(value, 10);
    return Number.isFinite(n) ? n : null;
  };
  const optionalFloat = (value) => {
    if (value === null || value === undefined || String(value).trim() === '') return null;
    const n = Number.parseFloat(String(value).replace(',', '.'));
    return Number.isFinite(n) ? n : null;
  };

  return {
    name: (p.name || '').trim(),
    model: (p.model || '').trim(),
    device: p.device || null,
    preload: !!p.preload,
    system: p.system || '',
    maxTokens: optionalInt(p.maxTokens),
    temperature: optionalFloat(p.temperature),
    think: p.think === true || p.think === false ? p.think : null,
    priority: int(p.priority, 0),
    imageTokens: int(p.imageTokens, 140),
    contextTokens: int(p.contextTokens, 600),
    conversationTokens: int(p.conversationTokens, 8192),
    fallback: (p.fallback || []).map((f) => String(f).trim()).filter(Boolean),
    timeoutMs: int(p.timeoutMs, 20000),
    maxCallsPerMinute: int(p.maxCallsPerMinute, 0),
  };
}

// ---------------------------------------------------------------- diálogo

let dialogOpen = false;

/** Abre o editor dos perfis do projeto aberto (um por vez). */
export async function openProfilesDialog() {
  if (dialogOpen) return;
  dialogOpen = true;
  let closeDialog = () => {};
  let profiles = null;
  let profilesError = '';
  let selectedName = null;
  let profilesDirty = false;
  let profilesBusy = false;
  const body = h('div', { class: 'ai-dialog' });
  const test = testBox({ profile: () => selectedName, close: () => closeDialog(null), label: 'Testar este perfil' });
  const unsaved = h('span', { class: 'muted small' });
  const markChanged = () => { unsaved.textContent = profilesDirty ? 'Alterações não salvas. O teste usa o que está salvo.' : ''; };
  const render = () => {
    clear(body);
    body.append(renderProfiles(), test.el);
    markChanged();
  };

  const loadProfiles = async () => {
    try {
      profiles = normalizeProfiles(await rpc.request('ai/profiles'));
      profilesError = '';
      profilesDirty = false;
      if (!profiles.profiles.some((p) => p.name === selectedName)) {
        selectedName = profiles.defaultProfile && profiles.profiles.some((p) => p.name === profiles.defaultProfile)
          ? profiles.defaultProfile
          : (profiles.profiles[0] || {}).name || null;
      }
    } catch (error) {
      profilesError = errorMessage(error);
    }

    if (dialogOpen) render();
  };

  const markDirty = () => {
    if (!profilesDirty) {
      profilesDirty = true;
      markChanged();
    }
  };

  /** Nomes para a lista do campo Modelo: os do motor e, com o aceite, os online recomendados (provedores com chave). */
  const modelChoices = () => {
    const list = ((state.ai && state.ai.models) || []).map((m) => ({ name: m.name, label: modelChoiceLabel(m) }));
    const st = state.aiOnline;
    if (st && st.accepted) {
      for (const p of st.providers || []) {
        if (!p.hasKey) continue;
        for (const name of p.recommended || []) {
          if (!list.some((x) => sameModel(x.name, name))) list.push({ name, label: `online · ${p.name || p.id} · ${ONLINE_NOTICE}` });
        }
      }
    }

    return list;
  };

  const renderProfiles = () => {
    const wrap = h('div', { class: 'ai-sections' });
    if (profilesError) wrap.appendChild(h('div', { class: 'error-text small', text: profilesError }));
    if (!profiles) {
      wrap.appendChild(h('div', { class: 'empty', text: 'Lendo os perfis…' }));
      return wrap;
    }

    if (!profiles.fromProject) {
      wrap.appendChild(h('div', { class: 'field-hint', text: 'Nenhum projeto aberto: estes são os perfis padrão. Abra um projeto para editar os perfis dele (seção "ai" do modbridge.project.json).' }));
    }

    if (profiles.warning) wrap.appendChild(h('div', { class: 'error-text small', text: profiles.warning }));

    // geral
    const names = profiles.profiles.map((p) => p.name);
    const defaultSelect = h('select', {
      class: 'input',
      onchange: () => {
        profiles.defaultProfile = defaultSelect.value;
        markDirty();
      },
    }, names.map((n) => h('option', { value: n, text: n, selected: n === profiles.defaultProfile })));
    const address = h('input', {
      type: 'text',
      class: 'input',
      value: profiles.address,
      placeholder: 'automático (MOTORLLM_ENDERECO → pipe://motor-llm → tcp://127.0.0.1:47950)',
      spellcheck: false,
      oninput: () => {
        profiles.address = address.value.trim();
        markDirty();
      },
    });
    const trace = h('input', {
      type: 'checkbox',
      checked: profiles.trace,
      onchange: () => {
        profiles.trace = trace.checked;
        markDirty();
      },
    });
    wrap.appendChild(h('div', { class: 'row' },
      h('label', { class: 'field grow' }, h('span', { class: 'field-label', text: 'Perfil padrão' }), defaultSelect),
      h('label', { class: 'field grow' }, h('span', { class: 'field-label', text: 'Endereço do motor' }), address)));
    wrap.appendChild(h('label', { class: 'check inline' }, trace, h('span', { text: 'Registrar as chamadas (painel IA → Chamadas)' })));

    // lista + editor
    const list = h('div', { class: 'ai-profile-list' });
    const editorEl = h('div', { class: 'ai-profile-editor' });
    const renderList = () => {
      clear(list);
      for (const p of profiles.profiles) {
        list.appendChild(h('button', {
          type: 'button',
          class: `ai-profile-item${p.name === selectedName ? ' selected' : ''}`,
          onclick: () => {
            selectedName = p.name;
            render();
          },
        },
        h('span', { class: 'ellipsis', text: p.name || '(sem nome)' }),
        p.name === profiles.defaultProfile ? h('span', { class: 'badge simple', text: 'padrão' }) : null,
        h('span', { class: 'muted small ellipsis', text: p.model || 'modelo padrão' }),
        isOnlineName(p.model) ? h('span', { class: 'badge online', text: providerLabel(providerOf(p.model)), title: `Modelo online: ${ONLINE_NOTICE}.` }) : null));
      }

      list.appendChild(h('div', { class: 'row gap' },
        h('button', {
          type: 'button',
          class: 'btn small',
          text: 'Adicionar',
          onclick: async () => {
            const name = await dialogs.promptDialog({
              title: 'Novo perfil',
              label: 'Nome do perfil (ex.: visao, rapido)',
              value: 'novo',
              validate: (value) => {
                if (!/^[A-Za-z0-9_.-]+$/.test(value)) return 'Use letras, números, _ . ou - (sem espaços).';
                if (profiles.profiles.some((p) => p.name.toLowerCase() === value.toLowerCase())) return 'Já existe um perfil com esse nome.';
                return null;
              },
            });
            if (!name) return;
            profiles.profiles.push(emptyProfile(name));
            selectedName = name;
            markDirty();
            render();
          },
        }),
        h('button', {
          type: 'button',
          class: 'btn small danger',
          text: 'Remover',
          disabled: !selectedName || selectedName === DEFAULT_PROFILE,
          title: selectedName === DEFAULT_PROFILE ? 'O perfil "padrao" sempre existe (o modelo padrão do ModBridge, escolhido em "IA e modelos").' : '',
          onclick: () => {
            const removed = selectedName;
            profiles.profiles = profiles.profiles.filter((p) => p.name !== removed);
            for (const p of profiles.profiles) p.fallback = (p.fallback || []).filter((f) => f !== removed);
            if (profiles.defaultProfile === removed) profiles.defaultProfile = DEFAULT_PROFILE;
            selectedName = DEFAULT_PROFILE;
            markDirty();
            render();
          },
        })));
    };

    renderList();
    const current = profiles.profiles.find((p) => p.name === selectedName);
    if (current) editorEl.appendChild(profileEditor(current, renderList));
    else editorEl.appendChild(h('div', { class: 'empty', text: 'Escolha um perfil.' }));
    wrap.appendChild(h('div', { class: 'ai-profiles' }, list, editorEl));

    wrap.appendChild(h('div', { class: 'row gap' },
      h('button', {
        type: 'button',
        class: 'btn primary',
        text: profilesBusy ? 'Salvando…' : 'Salvar no manifesto',
        disabled: !profiles.fromProject || profilesBusy,
        title: profiles.fromProject ? 'Grava a seção "ai" do modbridge.project.json (o resto do manifesto é mantido).' : 'Abra um projeto para salvar.',
        onclick: () => saveProfiles(),
      }),
      h('button', {
        type: 'button',
        class: 'btn',
        text: 'Descartar alterações',
        disabled: !profilesDirty || profilesBusy,
        onclick: () => loadProfiles(),
      }),
      h('span', { class: 'muted small', text: profilesDirty ? 'Alterações não salvas.' : '' })));
    return wrap;
  };

  const profileEditor = (p, renderList) => {
    const field = (label, input, hint) => h('label', { class: 'field grow' },
      h('span', { class: 'field-label', text: label }), input, hint ? h('span', { class: 'field-hint', text: hint }) : null);
    const text = (key, attrs = {}) => {
      const input = h('input', {
        type: 'text',
        class: 'input',
        value: p[key] === null || p[key] === undefined ? '' : String(p[key]),
        spellcheck: false,
        ...attrs,
        oninput: () => {
          p[key] = input.value;
          markDirty();
        },
      });
      return input;
    };

    const listId = `ai-models-${Math.random().toString(36).slice(2)}`;
    const model = text('model', {
      placeholder: `vazio = o modelo padrão do ModBridge (${defaultModelSetting() || (state.ai && state.ai.defaultModel ? `padrão do motor: ${state.ai.defaultModel}` : 'o padrão do motor-llm')}); online: provedor:modelo`,
      attrs: { list: listId },
    });
    const datalist = h('datalist', { id: listId }, modelChoices().map((c) => h('option', { value: c.name, label: c.label })));
    const modelBadge = h('span', { class: 'row gap' });
    const showModelBadge = () => {
      clear(modelBadge);
      const badge = onlineBadge(p.model);
      if (badge) modelBadge.appendChild(badge);
    };
    showModelBadge();
    // Escolheu um modelo online sem o aceite: o diálogo do aceite (texto do motor) abre; recusou = volta ao anterior.
    let lastModel = p.model || '';
    model.addEventListener('change', async () => {
      const value = model.value.trim();
      if (isOnlineName(value) && !sameModel(value, lastModel) && !(await ensureOnlineConsent(value))) {
        p.model = lastModel;
        model.value = lastModel;
        dialogs.toast('Sem o aceite dos modelos online, o perfil continua com o modelo anterior.', 'info', 5000);
      } else {
        lastModel = value;
      }

      showModelBadge();
      renderList();
    });

    const device = h('select', {
      class: 'input',
      onchange: () => {
        p.device = device.value || null;
        markDirty();
      },
    }, [['', 'a do motor'], ['gpu:0', 'gpu:0'], ['gpu:1', 'gpu:1'], ['cpu', 'cpu']]
      .map(([value, label]) => h('option', { value, text: label, selected: (p.device || '') === value })));

    const preload = h('input', {
      type: 'checkbox',
      checked: !!p.preload,
      onchange: () => {
        p.preload = preload.checked;
        markDirty();
      },
    });

    const system = h('textarea', {
      class: 'input mono',
      rows: 4,
      value: p.system || '',
      spellcheck: false,
      placeholder: 'Instruções fixas do perfil (o cérebro/pedido pode somar as dele).',
      oninput: () => {
        p.system = system.value;
        markDirty();
      },
    });

    const think = h('select', {
      class: 'input',
      onchange: () => {
        p.think = think.value === '' ? null : think.value === 'true';
        markDirty();
      },
    }, [['', 'padrão do modelo'], ['true', 'sim'], ['false', 'não']]
      .map(([value, label]) => h('option', { value, text: label, selected: String(p.think === null || p.think === undefined ? '' : p.think) === value })));

    const imageTokens = h('select', {
      class: 'input',
      onchange: () => {
        p.imageTokens = Number(imageTokens.value);
        markDirty();
      },
    }, IMAGE_TOKENS.map((n) => h('option', { value: String(n), text: String(n), selected: Number(p.imageTokens) === n })));

    const others = profiles.profiles.map((x) => x.name).filter((n) => n !== p.name);
    const fallback = h('input', {
      type: 'text',
      class: 'input',
      value: (p.fallback || []).join(', '),
      placeholder: others.length ? `ex.: ${others.join(', ')}` : 'outros perfis, em ordem',
      spellcheck: false,
      oninput: () => {
        p.fallback = fallback.value.split(/[\s,;]+/).map((f) => f.trim()).filter(Boolean);
        markDirty();
      },
    });

    const name = h('input', {
      type: 'text',
      class: 'input',
      value: p.name,
      spellcheck: false,
      disabled: p.name === DEFAULT_PROFILE,
      title: p.name === DEFAULT_PROFILE ? 'O perfil "padrao" não pode ser renomeado.' : '',
      onchange: () => {
        const value = name.value.trim();
        if (!/^[A-Za-z0-9_.-]+$/.test(value) || profiles.profiles.some((x) => x !== p && x.name.toLowerCase() === value.toLowerCase())) {
          dialogs.toast('Nome inválido ou repetido.', 'warning');
          name.value = p.name;
          return;
        }

        const old = p.name;
        p.name = value;
        for (const x of profiles.profiles) x.fallback = (x.fallback || []).map((f) => (f === old ? value : f));
        if (profiles.defaultProfile === old) profiles.defaultProfile = value;
        selectedName = value;
        markDirty();
        renderList();
      },
    });

    return h('div', { class: 'form' },
      datalist,
      h('div', { class: 'row' }, field('Nome', name), h('label', { class: 'field grow' },
        h('span', { class: 'field-label', text: 'Modelo' }), model, modelBadge)),
      h('div', { class: 'row' },
        field('Placa', device),
        h('label', { class: 'check inline ai-preload' }, preload, h('span', { text: 'Carregar ao iniciar o projeto (preload)' }))),
      field('System do perfil', system),
      h('div', { class: 'row' },
        field('Máx. tokens', text('maxTokens', { placeholder: 'padrão' })),
        field('Temperatura', text('temperature', { placeholder: 'padrão' })),
        field('Pensar (think)', think),
        field('Prioridade', text('priority'))),
      h('div', { class: 'row' },
        field('Tokens por imagem', imageTokens),
        field('Tokens de contexto', text('contextTokens')),
        field('Teto da conversa (0 = sem)', text('conversationTokens')),
        field('Tempo máx. (ms)', text('timeoutMs')),
        field('Chamadas/min (0 = sem limite)', text('maxCallsPerMinute'))),
      field('Reserva (fallback)', fallback, 'Perfis tentados em ordem quando este não serve (modelo ausente, sem imagem/ferramentas/JSON) ou falha. '
        + 'Vale entre local e online: num perfil online, ponha um perfil local aqui — sem o aceite, sem chave ou com o provedor fora, ele responde.'));
  };

  const saveProfiles = async () => {
    if (!profiles || !profiles.fromProject) return;
    const manifest = state.project && state.project.manifestPath;
    const open = manifest ? editor.findTab(manifest) : null;
    if (open && editor.isDirty(open)) {
      dialogs.toast('O modbridge.project.json tem alterações não salvas no editor: salve ou descarte antes de salvar os perfis.', 'warning', 7000);
      return;
    }

    profilesBusy = true;
    render();
    try {
      const saved = await rpc.request('ai/saveProfiles', {
        defaultProfile: profiles.defaultProfile,
        address: profiles.address || null,
        trace: profiles.trace,
        profiles: profiles.profiles.map(serializeProfile),
        fromProject: true,
      });
      profiles = normalizeProfiles(saved);
      profilesDirty = false;
      profilesError = '';
      projectAi.refresh();
      dialogs.toast('Perfis salvos no modbridge.project.json.', 'success');
    } catch (error) {
      profilesError = errorMessage(error);
    } finally {
      profilesBusy = false;
      if (dialogOpen) render();
    }
  };

  render();
  loadProfiles();
  const off = on('project', () => { if (!profilesDirty) loadProfiles(); });
  try {
    await dialogs.modal({
      title: 'Perfis de IA do código',
      body: ({ close }) => {
        closeDialog = close;
        return body;
      },
      width: 980,
      className: 'modal-large ai-modal',
      buttons: [{
        label: 'Fechar',
        value: null,
        validate: async () => !profilesDirty || dialogs.confirmDialog({
          title: 'Fechar sem salvar?', message: 'As mudanças nos perfis serão perdidas.', okLabel: 'Fechar sem salvar', danger: true,
        }),
      }],
    });
  } finally {
    off();
    test.dispose();
    dialogOpen = false;
  }
}
