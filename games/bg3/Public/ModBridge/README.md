# Public/ModBridge — templates de personagem (Larian Toolkit)

Esta pasta espelha `Public/ModBridge/` do mod no Larian Toolkit. Aqui vão os recursos públicos do
mod, principalmente o **template de personagem do companheiro** ("player 2"). Nada aqui ainda: são
as notas para criá-lo na fase 9.

Tudo é feito no **Larian Toolkit** (ferramenta oficial). Sem Script Extender, sem ferramentas de
terceiros no tempo de execução.

## Companheiro a partir de um template

1. **Criar o mod no Toolkit** com o nome `ModBridge`. O Toolkit gera `Mods/ModBridge/meta.lsx` e
   a estrutura de `Public/ModBridge/`.
2. **Root template de personagem** (`Public/ModBridge/RootTemplates/`): duplicar um template
   humanoide existente do jogo e ajustar:
   - nome exibido (handle de localização próprio em `Localization/`);
   - visual (preset de personagem do jogo; modelo novo só se o Toolkit permitir sem ferramentas
     externas);
   - facção aliada ou neutra em relação ao jogador;
   - sem diálogo de história; um diálogo mínimo próprio, se for o jeito de detectar a interação.
3. **Stats** (`Public/ModBridge/Stats/Generated/Data/`): entrada `ModBridge_Companion` herdando de
   uma base do jogo (vida, nível, habilidades básicas).
4. **Variantes**: cada `SpawnCompanionRequest.variant` corresponde a um template. Guardar o mapa
   variante → GUID do template no adaptador `mb-adapter-bg3` (ou em `extra`).
5. **Spawn**: a DLL cria o personagem pelo Osiris a partir do GUID do template (ver o goal
   `Mods/ModBridge/Story/RawFiles/Goals/ModBridge.txt`) e registra em `DB_ModBridge_Companion`.
6. **Interação**: falar com o companheiro (ou usar uma ação de contexto) vira o evento
   `companion.interact` (`source` = jogador, `target` = companheiro).
7. **Empacotar** pelo próprio Toolkit (`ModBridge.pak`) e ativar no gerenciador de mods do jogo.

## Pontos a decidir

- Grupo: o companheiro entra no grupo do jogador ou fica como seguidor fora do grupo? Fora do
  grupo é mais simples de controlar pela API (sem a IA de grupo do jogo competindo).
- Combate por turnos: quem decide as ações do companheiro no turno dele: a API (script C#) ou a
  IA do jogo? Para a fase 9, a IA do jogo; controle por turno pela API fica para depois.

## TODOs

- TODO(fase-9, bg3): NPC novo a partir de templates do Larian Toolkit para `Companion` (root template, stats, localização, variantes).
- TODO(fase-9, bg3): definir como a interação do jogador com o companheiro é detectada (diálogo próprio ou ação de contexto) e emitir `companion.interact`.
- TODO(fase-8, comum): a DLL que cria o companheiro depende do `bridge/crates/mb-loader` (proxy DLL, pattern scan, hooks).
