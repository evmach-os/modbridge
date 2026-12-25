# motor-llm — nível 2 "Escolher" e menu "Aprendizado" (o que o modbridge pede ao motor)

> Para a sessão/projeto do **motor-llm**. Este documento é autossuficiente. O desenho completo, com o lado do
> modbridge, está em [APRENDIZADO-3-NIVEIS.md](APRENDIZADO-3-NIVEIS.md).
> Estado: proposta aprovada pelo lado do modbridge; os nomes do protocolo abaixo são sugestões — se o motor mudar
> algum, o modbridge ajusta o cliente.

## 0. Resposta do motor-llm (20/12/2026) — ajustes de arquitetura (valem sobre o resto deste documento)

O motor está implementando tudo numa fase só. O detalhe está em
`docs/PLANO_ESCOLHER.md`, no repositório do motor-llm. O que muda para o modbridge:

| # | Antes (proposta) | Agora | Por quê |
|---|---|---|---|
| A1 | ler "aproveitando o contexto/KV da sessão" | o Escolher lê numa **sessão derivada** (por sessão × tarefa), com memória própria. Da sessão do principal usa **só o system (a ficha)** + o `papel`; **não usa o histórico da conversa** | não esbarra numa resposta em andamento do principal, não suja a memória dele e permite pausar a fala entre tokens. Sem o histórico, duas situações iguais dão o mesmo "resumo" — é dele que o aprendizado depende |
| A2 | `Resultado.recompensa`: parcial (soma) ou a do fechamento | **parciais = só prévia** (aparecem no menu); o **final traz o TOTAL** da decisão, com TODAS as partes | sem isso, mandar parciais e depois o total contaria duas vezes |
| A3 | exploração só entre plausíveis (LLM ≥ 10%) | `AUTO`: ≥ 10%; **`TREINO`: todas as opções recebidas** (o modbridge já manda só as válidas e só pede treino fora de perigo) | medido no "aqui, água cura": o Gemma 4 E2B dava **0,014%** à água; com qualquer limiar a camada nunca a tentaria |
| A4 | — | a camada compara cada opção com a recompensa **zero** (= nada aconteceu) | as tabelas de impacto já têm o zero como neutro; ação que só dá negativo perde para as não tentadas |
| A5 | — | campos a mais no contrato: `Escolha.modelo`; `DecisaoRegistrada.estado` (aberta/aprendida/ignorada/expirada), `.experiencias`, `.ms_calculo`; `ResumoTarefa.decisoes`, `.abertas`. `Escolher.imagens` reservado (por ora recusado) | o menu precisa deles; visão é futuro |
| A6 | — | **cuidado**: o "parecido" vem do texto. Mudar o formato da frase canônica ou do `papel` faz as experiências antigas parecerem menos parecidas (o nível 2 recomeça aos poucos). Manter a frase estável | é como a camada enxerga a situação |
| A7 | ajuste somado ao log do palpite, com teto | **média ponderada** entre o palpite do modelo e o valor aprendido, pela confiança n/(n+3): com pouca experiência vale o modelo, com muita o que funcionou | medido: somado, o ajuste nunca vencia um palpite confiante e errado; com a média, o "aqui, água cura" virou em 160 decisões (~1 min de jogo), só na situação certa |

**Medido no motor (RTX 3080 Ti, 8 ações descritas, frase canônica no formato daqui, sessão aproveitada):** Escolher
com o **E4B em 119 ms** (máx 123); com a lista de ações mudando, 157 ms; escrever só a ação em JSON levava 436 ms e a
decisão completa, 824 ms. O E2B escolhe em 72 ms. O prazo de 150 ms cabe com a lista estável. Mande as ações sempre na
mesma ordem: a lista fica antes da situação, e a memória aproveita até a 1ª ação diferente.

Os nomes do contrato da seção 4 continuam valendo, mais os campos de A5. O arquivo final é o
`prototipos\motor-llm\protocolo\proto\motorllm.proto`; quando o motor terminar, a cópia `proto\motorllm\v1\motorllm.proto`
daqui volta a ser idêntica a ele.

## 1. Contexto: os três níveis

| Nível | Onde | O que faz | Aprende |
|---|---|---|---|
| 1. Reflexo | modbridge | age no tick (µs): escudo, recuar, atacar… | pesos por característica × ação, com crédito causal |
| **2. Escolher** | **motor** | escolhe a tática de 1–3 s numa lista de ações já válidas, **sem escrever texto** | **camada aprendida sobre o resumo do LLM, por tarefa** |
| 3. Deliberação | motor (o que já existe) | conversa, planeja, ferramentas | não; memória vem do modbridge no prompt |

O modbridge **vê o mundo** e **sabe o resultado**: manda ao motor a frase da situação + as ações válidas, e depois a
recompensa de cada decisão (já com o crédito atrasado e causal calculado, e o porquê em partes). O motor não precisa
saber nada de jogo.

## 2. Decisões já tomadas (pelo usuário)

- **Modelo**: o nível 2 usa o **mesmo modelo do principal: Gemma 4 E4B** (`gemma-4-E4B-it`) — aproveita a sessão e a
  memória de vídeo (um só modelo carregado). O aprendizado é por (modelo, tarefa); com o E4B fixado não pesa.
  (A proposta original citava E2B: trocar para E4B.)
- **Sem fala junto com a escolha**: o modbridge **não** usa a "ação agora, fala depois". Pode ficar fora do escopo.
- **O LLM nunca é alterado** (sem retreino/fine-tuning).
- **Exploração segura** controlada pelo modbridge por chamada: `AUTO` (o motor explora pouco, só entre plausíveis
  — LLM ≥ 10%), `DESLIGADA` (perigo crítico) e `TREINO` (explora mais, entre todas as opções recebidas — ver A3).
- **Aprendizado global por tarefa** (todas as instâncias de NPC da mesma tarefa aprendem juntas).

## 3. O que implementar no motor

1. **Escolher** (no `Canal`): lê a situação (texto; imagem opcional no futuro) numa sessão derivada com a ficha
   (system) da sessão indicada — sem o histórico (A1) —, e devolve a **probabilidade de cada opção** numa leitura só
   (sem gerar). Respeita `prazo_ms`: se o pedido
   vencer na fila, responde `atrasada = true` sem calcular.
2. **Camada aprendida por (modelo, tarefa)** sobre o "resumo" interno da situação, **por nome de opção** (uma opção nova
   começa só com o palpite do LLM; opções que somem não apagam o resto). Mistura LLM × aprendido pela experiência em
   situações parecidas (pouca experiência → vale o LLM; muita → vale o que funcionou). Arquivo pequeno por tarefa em
   `dados\aprendizado\`.
3. **Resultado** (feedback do modbridge): recompensa por `decisao_id`; aceita **parciais** (só prévia no menu) e um
   **final** com o TOTAL (aprende e fecha — A2); `executada = false` = a escolha foi ignorada (atrasou, foi cancelada) → **não aprende**; traz
   **partes** (impacto, valor, detalhe) e uma nota — tudo isso aparece no menu. Decisão sem final em 10 min → descarta.
4. **Experiências guardadas** por tarefa (resumo da situação, opções, escolha, recompensa; ~20 mil por tarefa) e
   **Reprocessar**: o modbridge manda recompensas novas por `decisao_id` (quando o usuário muda um impacto) e o motor
   reaprende a camada a partir delas.
5. **Exploração** conforme o campo do pedido (seção 2), marcando `explorou = true` na resposta.
6. **Furar a fila de verdade**: se houver uma geração longa em andamento, pausa entre um token e outro, responde o
   Escolher e retoma (espera máxima ~8 ms). Verificar primeiro com o Gemma inteiro na placa.
7. **Menu "Aprendizado"** (novo, no app do motor):
   - lista das tarefas (por modelo): experiências, recompensa média recente, exploração, última atividade;
   - **curva** da recompensa média ("está melhorando?");
   - **últimas decisões com o feedback do modbridge**: situação, opções com probabilidade do LLM × final, escolhida,
     explorou?, recompensa recebida **com as partes** ("matou_hostil +3; dono_ferido −2"), executada ou ignorada;
   - por tarefa: **zerar**, **exportar**, **importar**;
   - na tela Conversa, um modo **"Escolher"** para testar (frase + opções → probabilidades).
8. **Capacidades** novas (`escolher`, `aprendizado`) no `Modelo.capacidades`, e `versao_protocolo` = 2 no
   `BemVindo` (clientes da versão 1 continuam funcionando).
9. **Testes**: fidelidade das probabilidades (bate com o transformers oficial), coerência (1ª opção = a da geração por
   esquema), tempos (placa e CPU, com a sessão aproveitada), o teste **"aqui, água cura"** (regra que o LLM não conhece;
   a escolha vira depois de N rodadas e continua depois de fechar e reabrir), Resultado parcial/final/não executada,
   Reprocessar, exportar/importar.
10. **Portable** atualizado.

## 4. Contrato proposto (acréscimos ao `motorllm.proto`, versão 2)

```proto
// DoCliente (novos)
    Escolher escolher = 8;
    Resultado resultado = 9;

// DoMotor (novo)
    Escolha escolha = 11;

// Capacidades (novos)
  bool escolher = 8;
  bool aprendizado = 9;

enum Exploracao {
  EXPLORACAO_AUTO = 0;        // explora pouco, só entre as plausíveis (LLM >= 10%)
  EXPLORACAO_DESLIGADA = 1;   // perigo crítico: sempre a melhor
  EXPLORACAO_TREINO = 2;      // explora mais (ainda só entre as plausíveis)
}

message OpcaoEscolha {
  string nome = 1;            // ex.: "recuar" — a camada aprende por este nome
  string descricao = 2;       // ex.: "afasta-se 3 blocos da ameaça"
}

message Escolher {
  string pedido_id = 1;
  string tarefa = 2;          // ex.: "minecraft/parceiro/combate"; aprendizado por (modelo, tarefa)
  string sessao_id = 3;       // opcional: aproveita o contexto/KV dessa sessão
  string modelo = 4;          // vazio = o da sessão, senão o padrão
  string situacao = 5;        // frase canônica gerada pelo modbridge (mesmo formato sempre)
  repeated OpcaoEscolha opcoes = 6;   // já filtradas: só as válidas agora
  Exploracao exploracao = 7;
  uint32 prazo_ms = 8;        // venceu na fila → responde atrasada = true sem calcular
  string papel = 9;           // opcional: instrução curta ("Você é o parceiro do jogador...")
  repeated Imagem imagens = 10;       // futuro (visão)
}

message ProbOpcao {
  string nome = 1;
  float p = 2;
}

message Escolha {
  string pedido_id = 1;
  string decisao_id = 2;      // usado no Resultado
  string escolhida = 3;
  bool explorou = 4;
  repeated ProbOpcao probabilidades = 5;       // final (LLM + camada)
  repeated ProbOpcao probabilidades_llm = 6;   // só o LLM
  uint32 experiencias = 7;    // quantas experiências parecidas pesaram
  uint32 ms_fila = 8;
  uint32 ms_calculo = 9;
  bool atrasada = 10;         // não calculou (prazo)
}

message ParteRecompensa {
  string impacto = 1;         // ex.: "matou_hostil"
  float valor = 2;            // ex.: 3.0 (já com a fração de crédito desta decisão)
  string detalhe = 3;         // ex.: "creeper #77"
}

message Resultado {
  string decisao_id = 1;
  float recompensa = 2;       // parcial (soma) ou a do fechamento
  bool final = 3;             // fecha e aprende
  bool executada = 4;         // false = escolha ignorada (não aprende)
  repeated ParteRecompensa partes = 5;
  string nota = 6;
}
// Resultado não tem resposta; decisao_id desconhecida → Erro com o pedido vazio (só registra).

// Gestão (rpcs unárias no service Motor)
  rpc Tarefas(Vazio) returns (ListaTarefas);
  rpc Tarefa(PedidoTarefa) returns (DetalheTarefa);
  rpc ZerarTarefa(PedidoTarefa) returns (Vazio);
  rpc ExportarTarefa(PedidoTarefa) returns (ArquivoTarefa);
  rpc ImportarTarefa(ArquivoTarefa) returns (Vazio);
  rpc Reprocessar(PedidoReprocessar) returns (Vazio);

message PedidoTarefa { string modelo = 1; string tarefa = 2; }
message ResumoTarefa {
  string modelo = 1; string tarefa = 2; uint64 experiencias = 3;
  float recompensa_media_recente = 4; float exploracao_recente = 5; int64 ultima_atividade_unix_ms = 6;
}
message ListaTarefas { repeated ResumoTarefa tarefas = 1; }
message PontoCurva { int64 instante_unix_ms = 1; float recompensa_media = 2; uint32 decisoes = 3; }
message DecisaoRegistrada {
  string decisao_id = 1; int64 instante_unix_ms = 2; string situacao = 3;
  repeated ProbOpcao probabilidades = 4; repeated ProbOpcao probabilidades_llm = 5;
  string escolhida = 6; bool explorou = 7; bool executada = 8; float recompensa = 9;
  repeated ParteRecompensa partes = 10; string nota = 11;
}
message DetalheTarefa {
  ResumoTarefa resumo = 1; repeated PontoCurva curva = 2; repeated DecisaoRegistrada ultimas = 3;
}
message ArquivoTarefa { string modelo = 1; string tarefa = 2; bytes conteudo = 3; }
message NovaRecompensa { string decisao_id = 1; float recompensa = 2; repeated ParteRecompensa partes = 3; }
message PedidoReprocessar { string modelo = 1; string tarefa = 2; repeated NovaRecompensa recompensas = 3; }
```

Números de campo são sugestões (escolha os livres de verdade aí). O modbridge mantém uma cópia **exata** do proto
(`proto/motorllm/v1/motorllm.proto`): ao terminar, me passe o arquivo final para eu sincronizar.

## 5. Como o modbridge vai usar (para alinhar expectativas)

- Chama `Escolher` só quando a situação muda de verdade, no máximo ~2/s por NPC, prazo 150 ms, `sessao_id` da sessão
  do cérebro principal do NPC.
- Resposta no prazo → vira a tática por 1–3 s; atrasada/ausente → vale o reflexo e manda `Resultado(executada=false)`.
- Fecha cada decisão ~10 s depois com `Resultado(final=true)`, a recompensa TOTAL e todas as partes (A2).
- Ao mudar um impacto no Studio → `Reprocessar` com as recompensas recalculadas.
- Pontos de restauração do Studio guardam `ExportarTarefa` e voltam com `ImportarTarefa`.
- Sem as capacidades `escolher`/`aprendizado` no modelo → o modbridge simplesmente não chama (só o nível 1).
