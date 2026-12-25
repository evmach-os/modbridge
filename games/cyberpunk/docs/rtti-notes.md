# Cyberpunk 2077 — notas de RTTI (fase 11)

Notas de trabalho para a engenharia reversa do Cyberpunk **sem RED4ext, red4ext-rs, redscript ou
CET**. Tudo aqui é hipótese até ser confirmado no executável da versão alvo; cada confirmação vai
para a tabela de registro no fim, com a versão do jogo.

Nomes de tipos citados abaixo (`PlayerPuppet`, `NPCPuppet`, `gameObject`...) são os nomes que o
próprio jogo registra no RTTI e usa nos scripts oficiais; servem de pontos de validação.

## 0. Princípios

- **Por nome, não por offset.** Só o registro de tipos (e poucas funções de infraestrutura) é
  achado por assinatura. Classes, propriedades e funções são resolvidas pelo nome a partir dele,
  com os offsets e endereços que o próprio motor guarda.
- **Validar antes de usar.** Na inicialização, resolver um conjunto de tipos conhecidos e conferir
  nome ↔ hash; se falhar, a DLL entra em modo só leitura (ou desliga) e registra o motivo.
- **Começar por leitura.** Escrita (comandos) só depois de a leitura estar estável em pelo menos
  um patch.
- **Nada na thread do jogo espera a rede.** Igual aos outros shims.

## 1. Localizar o registro de tipos do RTTI

TODO(fase-11, cyberpunk): localizar o registro de tipos do RTTI.

O que procurar:

- **Nomes (`CName`)**: identificadores do motor são hashes de 64 bits das strings (FNV-1a 64 nas
  versões conhecidas, a confirmar). Há um pool de nomes que permite o caminho inverso
  (hash → string), útil para listar tipos e depurar.
- **Sistema de RTTI**: um singleton com o mapa nome → tipo e operações como "obter tipo/classe
  por nome" e "registrar tipo". Os tipos nativos são registrados por inicializadores estáticos
  na partida, que passam a string do nome; a partir das strings (ex.: `"gameObject"`) e das
  referências a elas no código, chega-se à função de registro e dela ao singleton.
- **Descritor de classe**: nome, classe pai, tamanho, lista de propriedades (nome, tipo, offset,
  flags) e lista de funções (nome, flags, ponteiro nativo ou corpo de script).

Plano:

1. Achar as strings de nomes de tipos conhecidos e as referências a elas.
2. Identificar a função de registro e o global do sistema de RTTI; escrever a assinatura (pattern
   com curingas) no `mb-loader`.
3. Validar: resolver `gameObject`, `PlayerPuppet`, `NPCPuppet`, `entEntity` e conferir nomes,
   hierarquia de pais e tamanhos plausíveis.
4. Ferramenta de diagnóstico (só debug): despejar todos os tipos, propriedades e funções num
   arquivo de texto por versão do jogo, para comparar entre patches.

## 2. Ler player e NPCs

TODO(fase-11, cyberpunk): ler player e NPCs.

- **Instância do jogo**: os sistemas de jogo são acessados a partir de uma instância global
  (`GameInstance` nos scripts oficiais). Achar como obtê-la (função nativa resolvida pelo RTTI ou
  global por assinatura).
- **Jogador**: o sistema de jogadores devolve o objeto do jogador local (`PlayerPuppet`). Dele:
  posição e orientação mundiais (funções do `gameObject`/`entEntity`), vida pelo sistema de
  pools de stats (pool de vida).
- **NPCs**: candidatos para enumerar entidades próximas: o sistema de mira/targeting (consultas
  por área ao redor do jogador) ou a lista de entidades do sistema de entidades. Escolher o que
  der lista estável e barata por tick.
- **Mapeamento para `EntityState`**: `id` = ID estável da entidade (64 bits em string), `type` =
  registro do TweakDB ou nome da classe, `tags` com `player`/`npc`/`hostile` pela atitude, `pose`
  quando houver equivalente; o resto em `extra`.
- **Convenção de eixos**: o motor usa Z para cima; registrar em `params["convention"]` da
  capacidade `player.look` e converter a orientação (quaternion) para yaw/pitch/roll em graus.
- **Chamar funções pelo RTTI**: entender como o motor monta os argumentos (pilha/frame de
  chamada) para invocar funções nativas e de script pelo descritor de função. Isso destrava quase
  todo o resto.

## 3. Spawn de NPC e animações

TODO(fase-11, cyberpunk): spawn de NPC e animações.

- **Spawn**: usar o sistema de spawn dinâmico de entidades do próprio jogo (presente nas versões
  2.x, a confirmar), com um registro de personagem do TweakDB (`Character.*`), posição,
  orientação e tags; remover pelo mesmo sistema (`world.despawn`, `companion.spawn`).
- **Comandos de IA**: os scripts oficiais têm comandos de IA (mover, seguir, combate) enviados ao
  componente de IA do NPC. Montar o comando pelo RTTI (instanciar a classe do comando, preencher
  propriedades por nome) e enviar pela função do componente.
- **Animações**: candidatos: workspots (sistema de animações contextuais) e "anim features" do
  controlador de animação. Começar pelo que tiver menos estado.
- **Companheiro**: NPC de registro existente + comandos de seguir/mover; interação do jogador
  detectada por hook na interação (`companion.interact`).

## 4. Ponto de tick

- Hook numa função de atualização por frame do jogo (laço principal ou atualização de um sistema
  de jogo), resolvida por assinatura ou pelo RTTI.
- No tick: drenar a fila de comandos, aplicar, montar o `TickSnapshot` só com o que mudou.
- Nunca bloquear: a rede fica em threads próprias da DLL.

## 5. Registro por versão do jogo

Preencher a cada versão testada. Versão desconhecida → modo só leitura.

| Versão do jogo | SHA-256 do executável | Assinatura do registro de tipos | Tipos validados | Observações |
| --- | --- | --- | --- | --- |
| — | — | — | — | — |

## TODOs

- TODO(fase-8, comum): `bridge/crates/mb-loader` (proxy DLL, pattern scan, hooks) é pré-requisito de tudo aqui.
- TODO(fase-11, cyberpunk): ferramenta de despejo de tipos do RTTI por versão (só em build de debug).
