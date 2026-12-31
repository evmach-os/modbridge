# Spike do avatar `baked` (Skyrim SE) — decisões

Plano: [docs/propostas/PLANO-SKYRIM.md §10](../../docs/propostas/PLANO-SKYRIM.md). Data: 2026-12-21. Jogo de referência:
Skyrim SE 1.7.104 (Steam), arquivos lidos da instalação, nunca copiados.

Este documento separa o que foi **verificado fora do jogo** (lendo os arquivos vanilla e com testes) do que
**só se confirma em jogo** (fica para a frente de validação; roteiro no fim).

## 1. Como a aparência substitui a vanilla

**Decisão: pele do NPC.** O avatar é uma armadura (`ARMO`, não jogável, tipo roupa) com um `ARMA` de corpo inteiro,
ligada ao campo de pele do NPC (`WNAM`, "Worn Armor"/"Skin"). Em jogo a troca é
`ActorBase.SetSkin(armo)` + `Actor.QueueNiNodeUpdate()` (funções do SKSE), sem recarregar a célula.

Por quê:

- É o mecanismo que o próprio motor usa para o corpo nu: a pele vanilla (`SkinNaked`) é uma `ARMO` cujos `ARMA`
  apontam para `malebody_1.nif`/`femalebody_1.nif`, mãos e pés. Trocar a pele troca o corpo inteiro, sem mexer na
  raça, nas falas, na voz e nas facções de seguidora (o template continua valendo).
- Não precisa de biblioteca de modding de terceiros (NiOverride/RaceMenu, proibidos pela regra §3) nem de carregar
  malha em tempo de jogo (`avatar.runtime`, fora do escopo).
- A troca entre avatares é uma chamada nativa do SKSE no plugin (`TESNPC::SetSkin` / `QueueNiNodeUpdate`).

Alternativas descartadas:

| Alternativa | Motivo |
| --- | --- |
| Raça própria com o modelo do avatar | Raça nova quebra diálogo de seguidora/vozes, precisa de FaceGen e de toda a tabela de raça |
| Vestir o avatar como roupa (outfit/inventário) | O jogador pode tirar, a IA troca por armadura melhor, conflita com o inventário dela |
| NiOverride/RaceMenu (overlays, troca de malha por nó) | Biblioteca de terceiros (regra §3) |
| Carregar o `.nif` em tempo de jogo | É o `avatar.runtime` do contrato, fora desta entrega |

**Template "traços".** A companheira (`0x800`) usa `template_flags = ["traits"]`, e a pele faz parte dos traços: o
`WNAM` do próprio NPC é ignorado enquanto o template valer. Consequências:

1. Nascer com o avatar exige tirar a pele dos traços (ou o template inteiro, o que traz de volta o problema do
   FaceGen). **Não recomendado** para a primeira versão: a companheira nasce com a aparência do template e o avatar
   entra por `SetSkin` em jogo.
2. Em jogo, chamar `SetSkin` na base **e** na base "nivelada" do ator (`GetActorBase()` e `GetLeveledActorBase()`,
   que é a que o motor monta juntando o template). Qual das duas o motor lê para a pele é o item **V2** do roteiro.
3. Persistência: `SetSkin` muda a forma em memória; o plugin precisa reaplicar no `kMessage_PostLoadGame` (o avatar
   escolhido fica no co-save, junto com o nome da companheira).

## 2. A cabeça

**Decisão: a cabeça do avatar vem no mesmo `.nif`, presa ao osso `NPC Head [Head]`; o `ARMA` cobre os slots 30
(cabeça) e 31 (cabelo) além de 32/33/37.**

- As malhas da cabeça vanilla (FaceGen e partes de cabeça) têm partições de corpo `SBP_130_HEAD` e `SBP_131_HAIR`; o
  motor esconde essas partições quando os slots 30/31 estão ocupados por uma armadura (é assim que elmos escondem o
  cabelo; para a cabeça, com a pele no slot 30, é o item **V3** do roteiro). Esperado: a cabeça e o cabelo do
  template somem e fica a cabeça do avatar.
- O `.nif` do avatar tem partições próprias por região (`BSDismemberSkinInstance`): 30 cabeça/pescoço, 31 cabelo,
  32 corpo, 33 mãos, 37 pés. Uma armadura vestida que cubra um desses slots esconde só aquela parte do avatar (um elmo
  no slot 31 esconde o cabelo do avatar), como nos corpos vanilla.
- **Alternativa já gerada** (se o `ARMA` único com vários slots não se comportar bem em jogo, item V3/V4): dois
  `ARMA` no mesmo `ARMO` — `<nome>_cabeca.nif` (30/31) e `<nome>_corpo.nif` (32/33/37). O `mb-avatar` gera os três
  arquivos e o trecho do ESP traz a alternativa comentada.
- **Se a cabeça do template continuar aparecendo** (V3 falhar): companheira sem template de traços e com um FaceGen
  próprio vazio (`meshes\actors\character\facegendata\facegeom\ModBridge.esp\00000800.nif` só com o nó raiz). Falta
  só o tipo de raiz `BSFaceGenNiNode` no `nif.py`; fica como próximo passo, porque muda o desenho do NPC (§0 item 7 do plano).
- Limitação aceita na v1: a cabeça do avatar é rígida (sem piscar, sem sincronia labial, sem expressões). Morphs
  (`.tri` / `BSDynamicTriShape`) são próximo passo.

## 3. Ferramenta: NIF escrito direto em Python (sem Blender)

**Decisão: Python puro (stdlib) para BSA, LZ4, NIF, glTF/VRM, ajuste e pesos; Pillow só para decodificar PNG/JPG
das texturas.** Blender não foi instalado.

- O escritor de NIF reproduz **byte a byte** todos os arquivos vanilla que o pipeline usa (esqueletos masculino e
  feminino, corpos, mãos e pés), relidos em modo estrito: cada bloco interpretado consome exatamente o tamanho que o
  cabeçalho declara. Isso dá mais confiança no formato do que um exportador de terceiros cuja saída não controlamos.
- Automatizável e determinístico, sem interface, rodando em segundos (~5 s por avatar de 25–30 mil vértices).
- Blender + exportador NIF (niftools / PyNifly) seriam duas ferramentas de terceiros a fixar versão e um passo
  difícil de testar no CI. NifSkope continua útil para inspeção manual, mas não é necessário.

## 4. Formato — o que foi verificado nos arquivos vanilla

Tudo abaixo está coberto por testes em `tests/` (rodam contra a instalação; pulam se o jogo não estiver lá).

| Item | Verificado |
| --- | --- |
| BSA v105, LZ4 frame | Leitor próprio; índice de `Meshes0/1`, `Misc` (sem compressão) e `Textures0` (nomes embutidos, flag 0x100); o hash TES4 recalculado bate com o gravado em todos os ~53 mil arquivos dessas 4 BSAs |
| NIF 20.2.0.7, user 12, BS stream 100 | Cabeçalho, tabela de strings, tamanhos por bloco; regravação idêntica |
| Pele no SE | `BSTriShape` com `data_size = 0` e 0 vértices; vértices só no `NiSkinPartition` (buffer global); triângulos das partições com **índices globais**; partições podem compartilhar vértices; `bone_indices`/`vertex_weights` da partição = os do vértice; lista de ossos da partição = todos os ossos da forma |
| Vertex desc | `0x5B…` = posição, UV, normal, tangente, pele (40 bytes); `0x63…` = posição, UV, cor, pele (pele vanilla, mapa normal em espaço de modelo) |
| Matriz NIF | Lida linha a linha é a matriz de vetor coluna local→pai; vínculo da pele = inverso(mundo do osso) ∘ mundo da forma (bate em 1e-4 no corpo masculino) |
| Tangentes | No Skyrim o campo "tangent" guarda dP/dv e o "bitangent" guarda dP/du (nomes trocados; conferido na roupa íntima vanilla) |
| Flags de shader | Roupa íntima `0x82400303/0x8001`, pele `0x82601303` (skin tint, normais em espaço de modelo) |
| Esqueleto | Frente = +Y, cima = +Z, esquerda = −X; pose de referência com braços ~24° da vertical; o feminino escala mãos e dedos em 0,852 |

## 5. Ajuste e pesos (resumo; detalhes no README)

1. Eixos glTF → Skyrim (frente detectada pelos dedos do pé) e escala pela altura do pescoço.
2. Deformação do avatar (LBS com os pesos dele): membros giram da T-pose para a direção dos ossos do jogo e esticam
   ao longo do osso; tronco só na vertical; clavícula só translada. Ossos auxiliares com restrição VRM
   (`VRMC_node_constraint`: aim/roll/rotation) seguem o osso que a restrição indica.
3. Pesos: perto do corpo vanilla (≤ 1,5 unid.) e na mesma região, os do vanilla (com os ossos de torção); longe
   (cabeça, cabelo, saia, acessórios), os do avatar mapeados para ossos do Skyrim; entre 1,5 e 5 unid., mistura.
4. Os ossos do jogo nunca mudam: o `.nif` grava os nós com a transformação de mundo do esqueleto vanilla.

## 6. Riscos abertos (só o jogo responde)

| # | Risco | Mitigação já pronta |
| --- | --- | --- |
| R-a | Escala nos vínculos da pele: o esqueleto feminino escala as mãos em 0,852, e o `.nif` grava o vínculo com essa escala (os vanilla gravam a mão sem escala e deixam o jogo encolher) | Esqueleto masculino não tem escala; se a mão feminina sair errada, gravar vínculo sem escala e pré-escalar a mão |
| R-b | Verde do mapa normal (glTF é OpenGL; o padrão aqui inverte para o estilo DirectX) | `--no-flip-green` |
| R-c | `SetSkin` com template de traços | Chamar nas duas bases (V2); plano B: NPC sem template + FaceGen vazio |
| R-d | `ARMA` com 5 slots e elmo/armadura vestidos | Variante dividida cabeça/corpo; no modo avatar, roupa vazia |
| R-e | Texturas DDS sem compressão (~5,6 MB cada a 1024) | Compressão BC (DXT) é próximo passo |
| R-f | Redistribuição: o `.nif` gerado tem transformações de osso e pesos derivados dos arquivos vanilla | Gerar na máquina do usuário (a ferramenta lê a instalação dele); o projeto decide se distribui avatares prontos |

## 7. Roteiro de verificação em jogo (para a frente de validação)

Pré-requisito: `ModBridge.esp` com o trecho gerado (`modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/dist/avatar/mb-avatar/<nome>.esp.toml`) e a pasta
`modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/dist/avatar/` (`meshes\…`, `textures\…`) copiada para `Data\` de uma instalação de teste.

| # | Passo | Esperado |
| --- | --- | --- |
| V1 | Companheira em cena; `SetSkin` + `QueueNiNodeUpdate` pelo plugin (nativo do SKSE; o console não tem comando para a pele) | Corpo do avatar aparece sem recarregar a célula |
| V2 | Repetir com `GetActorBase()` e com `GetLeveledActorBase()` | Anotar qual dos dois o motor usa com template de traços |
| V3 | Cabeça | A cabeça e o cabelo do template somem; fica a do avatar. Se não: variante dividida; depois o plano B |
| V4 | Vestir elmo / armadura / luvas / botas | A parte coberta do avatar some, o resto fica (partições) |
| V5 | Andar, correr, saltar, lutar (1 mão, arco), conjurar, sentar, montar, conversar | Sem pose quebrada; atenção a ombros/axilas (vindos da T-pose), mãos (R-a) e saias |
| V6 | Os dois avatares (Seed-san e Twist), esqueleto feminino; o Twist também com `--sex male` num NPC masculino | Proporções diferentes funcionam |
| V7 | Iluminação | Mapa normal certo (R-b); sem brilho exagerado |
| V8 | Trocar de avatar em jogo, salvar, carregar | Troca imediata; volta após carregar (plugin reaplica) |
