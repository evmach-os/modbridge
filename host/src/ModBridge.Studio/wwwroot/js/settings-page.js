// Tela Ajustes: aparência, segundo plano, editor (só no Studio) e programa. Cada mudança vale na hora.

import * as rpc from './rpc.js';
import { state, on, emit } from './state.js';
import { h, clear, errorMessage } from './util.js';
import { setRow, toggleRow, select, section, more } from './ui.js';
import * as commands from './commands.js';
import { toast } from './dialogs.js';
import { sidebarStore } from './sidebar-store.js';
import { LANGUAGES, preferredLanguage, setPreferredLanguage } from './language.js';
import { go } from './pages.js';
import { updateSettings } from './updates.js';

export async function openSettingsPage(page, { focus = null } = {}) {
  const root = h('div', { class: 'settings' });
  const save = (patch) => commands.updateSettings(patch);
  const autoOpen = select({ options: [['', 'Nenhuma']], value: '', label: 'Ferramenta de IA ao abrir um projeto', onChange: (v) => save({ autoOpenAiTool: v }) });

  const updates = updateSettings();
  const render = () => {
    const s = state.settings;
    const studio = state.mode === 'studio';
    const number = h('input', {
      type: 'number', class: 'input', min: 10, max: 32, value: s.fontSize, attrs: { 'aria-label': 'Tamanho da letra do editor' },
      onchange: () => {
        const size = Number(number.value);
        if (Number.isFinite(size) && size >= 10 && size <= 32) save({ fontSize: size });
        else {
          toast('Escolha um tamanho de 10 a 32.', 'warning');
          number.value = s.fontSize;
        }
      },
    });
    const address = h('input', {
      type: 'text', class: 'input', value: s.controlAddress || '', placeholder: 'automático', spellcheck: false, attrs: { 'aria-label': 'Endereço de conexão' },
      onchange: () => {
        const value = address.value.trim();
        if (value && !/^(pipe:\/\/[^\s]+|tcp:\/\/[^\s:]+:\d+)$/i.test(value)) toast('Endereço inválido: use pipe://nome ou tcp://host:porta.', 'warning');
        else save({ controlAddress: value });
      },
    });
    const opened = new Set([...root.querySelectorAll('details[open]')].map((d) => d.dataset.key));
    const advanced = more('Avançado',
      toggleRow('Conectar aos jogos ao abrir', 'Desligado, a conexão é feita à mão no painel Execução', !!s.autoConnect, (v) => save({ autoConnect: v })),
      setRow('Endereço de conexão', 'pipe://nome ou tcp://host:porta. Vazio usa o automático', address),
      h('p', { class: 'muted small mono', text: `Arquivo: ${state.settingsPath || 'studio.json'}` }));
    advanced.dataset.key = 'advanced';
    advanced.open = opened.has('advanced');

    clear(root);
    root.append(
      section('Aparência',
        setRow('Tema', 'A barra de título acompanha', select({ options: [['system', 'Igual ao Windows'], ['dark', 'Escuro'], ['light', 'Claro']], value: s.theme, label: 'Tema', onChange: (v) => save({ theme: v }) })),
        setRow('Tamanho do texto', '', select({ options: [['100', 'Normal'], ['115', 'Grande'], ['130', 'Maior']], value: String(s.textScale || 100), label: 'Tamanho do texto', onChange: (v) => save({ textScale: Number(v) }) }))),
      section('Segundo plano',
        toggleRow('Ligar o mod quando o jogo conectar', 'O projeto escolhido liga sozinho, mesmo com a janela fechada', s.autoRunActiveProject !== false, (v) => save({ autoRunActiveProject: v })),
        studio ? null : toggleRow('Fechar a janela quando o jogo abrir', 'O mod continua ligado, e a memória fica para o jogo', s.closeOnPlay !== false, (v) => save({ closeOnPlay: v })),
        toggleRow('Continuar ao lado do relógio', 'Fechar a janela não encerra. Para encerrar, use Sair no ícone', s.closeToTray !== false, (v) => save({ closeToTray: v })),
        toggleRow('Avisar quando um jogo conectar', '', s.gameNotifications !== false, (v) => save({ gameNotifications: v })),
        toggleRow('Iniciar com o Windows', 'Só para o seu usuário', !!s.startWithWindows, (v) => save({ startWithWindows: v }))));
    if (studio) {
      root.append(section('Editor',
        setRow('Barra lateral', 'Estreita, mostra só os ícones', select({
          options: [['auto', 'Encolher com projeto aberto'], ['open', 'Sempre aberta'], ['narrow', 'Sempre estreita']], value: sidebarStore.choice(), label: 'Barra lateral',
          onChange: (v) => { sidebarStore.save(v, {}); emit('sidebar'); },
        })),
        setRow('Tamanho da letra do editor', 'De 10 a 32', number),
        toggleRow('Completar o código enquanto digito', '', !!s.completionEnabled, (v) => save({ completionEnabled: v })),
        toggleRow('Organizar o código ao salvar', 'Vale para C#', !!s.formatOnSave, (v) => save({ formatOnSave: v })),
        toggleRow('Reabrir o último projeto', '', !!s.reopenLastProject, (v) => save({ reopenLastProject: v })),
        setRow('Linguagem preferida', 'Usada em Exemplos e em Novo projeto', select({ options: LANGUAGES, value: preferredLanguage(), label: 'Linguagem preferida', onChange: setPreferredLanguage })),
        toggleRow('Mostrar Criar mod', 'A IA pergunta, monta e ensaia o mod', s.modCreationEnabled !== false, (v) => save({ modCreationEnabled: v })),
        setRow('Abrir com cada projeto', 'Uma ferramenta de IA que abre junto. Cada projeto pode ter a sua', autoOpen)));
    }

    root.append(updates.root, section('Programa',
      setRow('Versão', state.version, h('button', { type: 'button', class: 'btn', text: 'Ver as novidades', onclick: () => rpc.request('app/openExternal', { url: 'https://github.com/evmach-os/modbridge/releases' }).catch((e) => toast(errorMessage(e), 'error')) })),
      setRow('Atalhos na área de trabalho', 'Um para jogar, outro para criar', h('button', { type: 'button', class: 'btn', text: 'Criar', onclick: () => commands.createShortcuts() })),
      setRow('Diagnóstico', 'Confere jogos, IA e conexão', h('button', { type: 'button', class: 'btn', text: 'Conferir', onclick: () => go('diagnostico') })),
      setRow('Desempenho', 'Quanto o ModBridge e o jogo gastam', h('button', { type: 'button', class: 'btn', text: 'Medir', onclick: () => go('desempenho') })),
      studio
        ? setRow('Só jogar', 'Fecha o editor e usa menos memória', h('button', { type: 'button', class: 'btn', text: 'Abrir o ModBridge', onclick: () => commands.switchMode('jogar') }))
        : setRow('Criar mods', 'Abre o editor, os exemplos e as ferramentas', h('button', { type: 'button', class: 'btn', text: 'Abrir o Studio', onclick: () => commands.switchMode('studio') })),
      advanced));
  };

  render();
  rpc.request('ai-tools/list').then(({ tools }) => {
    for (const t of tools || []) autoOpen.appendChild(h('option', { value: t.id, text: t.found ? t.name : `${t.name} (não encontrada)` }));
    autoOpen.value = state.settings.autoOpenAiTool || '';
    if (focus === 'autoOpenAi') {
      autoOpen.scrollIntoView({ block: 'center' });
      autoOpen.focus();
    }
  }).catch(() => {});
  // Mudou por fora (bandeja, outra tela): mostra o novo sem tirar o foco de quem está digitando.
  const off = on('settings', () => { if (!root.contains(document.activeElement) || document.activeElement.tagName !== 'INPUT' || document.activeElement.type === 'checkbox') refresh(); });
  const refresh = () => {
    const label = document.activeElement && root.contains(document.activeElement) ? document.activeElement.getAttribute('aria-label') : null;
    render();
    autoOpen.value = state.settings.autoOpenAiTool || '';
    if (label) [...root.querySelectorAll('[aria-label]')].find((e) => e.getAttribute('aria-label') === label)?.focus();
  };
  await page.show({ title: 'Ajustes', intro: 'As mudanças valem na hora.', body: root });
  off();
  updates.stop();
}
