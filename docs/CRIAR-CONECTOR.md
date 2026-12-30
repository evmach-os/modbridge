# Criar o conector de um jogo novo

O conector liga um jogo ao que é compartilhado. Ele responde "onde está a câmera?" e "qual é a versão?"; o DLSS, os quadros gerados, o VR e
a instalação já existem e não se escrevem de novo. Este guia serve a pessoas e a IA. As regras obrigatórias estão em
[AGENTS.md](../AGENTS.md), e a lista do que já existe, em [COMPARTILHADO.md](COMPARTILHADO.md).

```text
 jogo ─► proxy (mb-proxy) ─► modbridge_<jogo>.dll ─► bridge/crates (imagem, VR, saves…)
                              o conector               o compartilhado
                                    │
                                    └─► mb-shim ─► bridge ─► mods e IA (opcional)
```

| Fica no conector (`bridge/adapters/<jogo>`) | Fica no compartilhado (`bridge/crates`) |
| --- | --- |
| Nome do executável, versões conhecidas, endereços e assinaturas | Achar por assinatura, pôr e tirar ganchos |
| Ler a câmera, o corpo, a arma, o menu | Toda conta feita com isso |
| Que botão ou função do jogo faz cada ação | Decidir quando fazer |

**Teste rápido:** se o código faria sentido em outro jogo, ele não é do conector.

## 1. Conhecer o jogo

Antes de escrever, descubra e anote em `games/<jogo>/README.md`:

| Pergunta | Muda o quê |
| --- | --- |
| 32 ou 64 bits? | 32: compila com `--target i686-pc-windows-msvc`, e o DLSS roda num programa ao lado |
| DirectX 9, 11 ou 12? | Qual peça de imagem usar (passo 4) |
| Que DLL do sistema ele importa (`dinput8`, `version`, `winmm`, `dxgi`)? | O nome da proxy |
| Onde grava os saves: pasta ou nuvem da Steam? | Qual separação usar (passo 3) |
| Tem partida online ou proteção contra trapaça? | Pode custar a conta da pessoa: só offline, ou não fazer |
| O número da versão muda a cada atualização? | Se não, use `Pe::stamp()` (data da compilação e tamanho) |

`cargo run -p mb-loader --example inspecionar -- "<jogo>.exe"` ajuda com o executável.

**Depois, levante as listas do jogo:** itens, itens-chave, chefes, mapas, portas, personagens principais, animações e comandos, todos de uma vez, nos
arquivos e no executável. O método, a tabela do que perguntar e a ferramenta (`tools/ler-jogo.py`) estão em
[DESCOBRIR-O-JOGO.md](DESCOBRIR-O-JOGO.md). O co-op e os mods dependem disso.

## 2. A DLL

Copie a forma de um conector que já funciona e troque o que é do jogo:

| Seu jogo parece com | Comece por |
| --- | --- |
| DirectX 11, 64 bits | `adapters/darksouls3/dll` |
| DirectX 9, 32 bits | `adapters/re4-2005/dll` |
| DirectX 12 com VR | `adapters/re4/dll` (RE Engine) ou `adapters/cyberpunk` |

O `Cargo.toml` é um `cdylib` chamado `modbridge_<jogo>`, e o caminho entra em `members` do `bridge/Cargo.toml`. A DLL exporta uma função só:

```rust
/// Chamada pela proxy, fora do `DllMain`.
#[unsafe(no_mangle)]
pub extern "system" fn modbridge_start() -> u32 {
    std::panic::catch_unwind(start).unwrap_or(2) // 0 = ligou; outro valor = desligada, e o jogo segue
}
```

Dentro dela, **nesta ordem**:

1. Confere o nome do executável.
2. Se o jogo tem online que pune mods: `mb_loader::offline::stay_offline()`.
3. Confere a versão. Desconhecida: para aqui, sem tocar em nada. Num jogo que abre os saves cedo demais, separe os saves antes, como no `re4`.
4. `mb_loader::home::find(pasta)`: a pasta de dados do ModBridge.
5. Separa os saves (passo 3).
6. Liga a imagem (passo 4) e o resto.

Todo erro volta como texto e vira uma linha em `modbridge.log`. O jogo sempre abre.

## 3. Saves e opções

| O jogo grava | Use |
| --- | --- |
| Numa pasta | `mb_loader::saves`: `folder`, `prepare` e `redirect` |
| Pela nuvem da Steam, versão 011 (mais antigos) | `mb_loader::steam_saves::keep_apart` |
| Pela nuvem da Steam, versão 016 (mais novos, 64 bits) | `mb_loader::steam_saves_16::keep_apart` |

Se a separação falhar, nada do mod liga. As opções do jogo que o mod precisar mudar também ficam numa cópia.

## 4. Upscaler, quadros gerados e baixa latência

São obrigatórios em jogo novo. O conector só entrega a câmera e quem se mexe; as escolhas da pessoa vêm do `vr.toml`, que a tela **Jogar** grava.

| Jogo em | Chame | O que o conector responde |
| --- | --- | --- |
| DirectX 11 | `mb_dlss::service::configure` e `mb_d3d11::service::start` | `feed::Options { scene, marks }`: câmera, lente e corpos, uma vez por quadro |
| DirectX 9, 32 bits | `mb_d3d9::device::start`, `mb_d3d9::send::start` e, em cada quadro, `send::frame` | `send::Options { look, metre, .. }`: a câmera e os corpos |
| DirectX 12 com Streamline (já traz DLSS) | `mb-framegen` e `mb-dlss`, como em `adapters/cyberpunk` | Os dados que o jogo já entrega ao DLSS dele |
| DirectX 12 sem DLSS, mas com FSR 2 | `mb-fsr2` e `mb-dlss`, como em `adapters/re4/dll/src/image.rs` | A câmera de cada imagem; cor, profundidade e movimento saem da entrada do FSR 2 |
| DirectX 12 sem DLSS e sem FSR 2 | **Não há peça ainda** | Diga isso à pessoa antes de começar |
| Vulkan ou OpenGL | **Não há peça ainda** | Diga isso à pessoa antes de começar |

A baixa latência (`mb-latency`) já vem ligada no serviço do DirectX 11. Em outro caso, chame `service::begin` onde o jogo começa o quadro e
`before_present` e `after_present` em volta do `Present`.

```rust
let options = mb_d3d11::feed::Options {
    scene: scene::look, // fn() -> Option<Scene>; None = no menu
    marks: None,        // onde o jogo marca quem é personagem, se marcar
};
mb_d3d11::service::start(&dir, options, log)?;
```

Medidas do `Scene`: em **metros**, Y para cima e a frente em -Z. Converta no conector. Sinal ou escala errados aparecem como rastro atrás do que
se mexe: confira girando a câmera devagar e olhando a imagem.

## 5. VR, se o jogo tiver

```rust
let mut options = mb_vr_d3d12::Options::new("Nome do jogo", dir.join("vr.toml"), log);
options.default_stereo = StereoMode::Full;                  // os dois olhos desenhados pelo jogo
options.image_head = Arc::new(camera::image_head);          // com que cabeça esta imagem foi feita
options.image_shot = Arc::new(camera::image_shot);          // qual olho e de que instante ela é
options.on_stereo = Arc::new(camera::stereo);               // o que desenhar agora
let vr = mb_vr_d3d12::start(options)?;
```

- **Tamanho de cada olho:** `screen::headset_eye()`, e `config::EYE_SIZE` enquanto o headset não respondeu. Se o jogo refaz a imagem quando a
  janela muda, `mb_vr_d3d12::fit::fit(tamanho)` resolve, e `give_back()` devolve. Exemplo: `adapters/re4/dll/src/size.rs`. Confira o tamanho
  da textura que chega ao headset, e não só o pedido.
- **Mãos, coldres, mira e recarga:** `mb-vr-hands`. O conector dá os ossos e a arma, e diz que botão cada gesto vira.
- **Equipamento no corpo:** `options.body_items = Some(padrão)` faz a opção **Mostrar equipamentos no corpo** aparecer no painel. Siga
  `ComfortConfig::body_items`: desligada, não crie nenhum objeto no jogo, e mantenha os lugares. Se mostrar exige criar algo no jogo, o padrão
  é desligado até provar, numa cópia, que nada vai para o save. Diga que lugares têm algo (`Moves::stock` ou `feel::Feel`) para a vibração.
- **Lugar de cada arma:** `holster::stow` arruma sozinho; `rack` guarda o que a pessoa escolheu no painel da palma, num arquivo nosso.
- **Segurar a arma:** quem usa `Moves` passa a escolha em `Moves::keep`; os outros usam `hold::Hold`, que decide pegar, guardar e sacar de
  novo. A escolha chega por `ComfortConfig::hold_weapon`, e já está no painel e na tela Jogar.
- **Painel da palma:** marque `mb_vr::hands::FULL` enquanto uma mão estiver ocupada, também com a arma: ele não abre por cima, e a mão cheia
  não toca nele. `Layout::hidden` esconde um pedaço do HUD do jogo que atrapalhe no VR, como um aviso de tecla.
- **Mira e tiro:** a peça comum faz a conta; o jogo só precisa informar isto:

  | O que o jogo informa | Para quê | Exemplo no RE4 |
  | --- | --- | --- |
  | A boca do cano, no osso da arma | o tiro nasce ali, e não na câmera | `hands.rs` |
  | A altura da mira sobre o cano, por arma | mirar sem laser: `aim::Sights` | `sights.rs`, medida numa foto da arma de lado |
  | Um raio do cenário com o filtro da bala | saber onde a mira bate | `ray.rs` |
  | Quem abaixa a arma perto de uma parede | desligar: em VR a arma está noutro lugar | `wall.rs` |
  | Onde o jogo dá a velocidade da granada | trocar pela da mão: `throw::launch` | `grenade.rs` |

- **Erros que já custaram tempo:**

  | O que parecia | O que era |
  | --- | --- |
  | O rifle não atirava em alguns lugares | o jogo testava a arma da animação dele contra a parede e abaixava o braço; mudar só o aviso não bastou |
  | A manga e o ombro tapavam a arma nos dois olhos | a animação de mira do jogo ergue o cotovelo: use `limb::reach_toward`; fotografe a arma em quatro poses (à frente, no quadril, braço esticado, duas mãos) |
  | A lanterna só iluminava os pés | o jogo a aponta pela câmera de trás: antes do desenho, aponte-a para onde a pessoa olha, ou para onde o cano aponta, e esconda o facho de poeira; fotografe num lugar escuro |
  | A lanterna só existia no escuro | o jogo a cria e tira conforme o lugar: crie só o objeto, sem ligar o "modo escuro", que muda a postura e o que os inimigos veem |
  | Agarrado, a vista ia para fora do personagem | o jogo tira a câmera um pouco antes de dizer que agarrou: guarde os últimos olhos por 1 s (`seized`) |
  | O jogo caía ao tirar um inimigo | a cena da história ainda mexia nele; pergunte se ele está numa cena antes de tirar, e tire um por quadro |
  | O ponto da mira caía metros antes | o raio usava paredes invisíveis de personagem; use o filtro do próprio tiro |
  | A espingarda ficava com o ponto parado | só as armas com laser no jogo têm o filtro; guarde o primeiro que aparecer |
  | "79 a 109 quadros" sem saber de quê | a soma dos dois olhos; diga sempre imagens novas por olho |
  | Um dedo solto ao lado da arma longa | fora do gatilho o indicador esticava para onde a mão aponta, e não a arma: passe a frente da arma a `Hand::trigger_along`; na mão da frente, `Hand::hug` |
  | O tiro com o braço baixo saía meio segundo depois, ou não saía | o jogo só atira mirando e leva esse tempo para erguer a arma: meça do gatilho ao tiro em várias poses; deixá-la sempre em mira resolve, mas o jogo anda mais devagar e esconde os avisos de pegar (`ready::Lift`) |
  | A vista escorregava até 32 cm depois de um passo na sala | o corpo que vem atrás ainda desliza: a vista só pode ir com ele quando o analógico pede; confira com `stroll` nos três eixos |
  | Medida de quadros instável | havia compilação, ou um processo nosso esquecido gastando um núcleo; meça sozinho e anote, a cada segundo, a CPU de tudo que não é o jogo |
  | O jogo parou de mostrar quadros e não fechou | sem pista não há conserto: ligue `mb_loader::hang::watch` desde a primeira versão |
  | O jogo "congelou", mas na verdade caiu e espera o relator de erros dele | na DLL de teste, `mb_loader::crash::instead_of` com o nome do relator; o despejo diz a função em que caiu |
  | Tudo desligado porque um campo faltou | cada parte que falta fica de fora sozinha, com aviso no registro, e o resto do VR segue |
  | O jogo fechava ao criar um objeto por chamada nossa | faltava ficar dentro de `Engine::inside` (RE Engine) |

- **HUD na mão, menus em tela e painel:** já estão no `mb-vr-d3d12`.
- **Sem headset:** o `mb-vr-sim` simula um e grava a imagem de cada olho.

Feche a etapa com a lista "Se o jogo tiver VR" do [COMPARTILHADO.md](COMPARTILHADO.md).

## 6. Controles modernos, se o jogo for antigo

`mb-third-person` dá câmera sobre o ombro, andar para onde se aponta, mira andando e ações rápidas; `mb-dinput`, o movimento do mouse. Exemplo
de ligação: `adapters/re4-2005/dll/src/control.rs`.

## 7. Instalar e aparecer em Jogar

1. Uma classe que herda de `DllGameInstaller` (`host/src/ModBridge.Installers`), só com nomes, versão e textos. Modelo: `ResidentEvil4Installer.cs`; com VR (`HasVr`), `ResidentEvil4RemakeInstaller.cs`.
2. O jogo em `GameInstallers.All` e em `GameStatusMonitor`.
3. Em `wwwroot/js`: os textos em `DLL_GAMES` (`games.js`), o nome em `game-filter.js` e o desenho em `game-art.js`.
   O que só ele tem a escolher (como "controles clássicos") vai em `Choices`: a tela aparece sozinha, e a DLL lê com `mb_loader::choices::read`.
4. Em `tools/publish.ps1`: compilar a proxy com `MODBRIDGE_PROXY_DLL` e `MODBRIDGE_PROXY_PAYLOAD`, e copiar para `mods/<jogo>/`.
5. Testes: um arquivo como `ResidentEvil4InstallerTests.cs`, e o jogo em `screens-data.mjs`.

O instalador nunca troca nem apaga arquivo que não seja nosso, e remover deixa a pasta como era. Nenhum arquivo da NVIDIA vai no pacote: o
ModBridge copia o de outro jogo da pessoa.

## 8. Mods e IA, se fizer sentido

Um crate `adapters/<jogo>` com o `GameAdapter` (`mb-core`), que declara o que o jogo sabe fazer, registrado em `default_registry()`
(`bridge/bridge-app/src/lib.rs`). A DLL fala com ele pelo `mb-shim`. Modelo: `adapters/darksouls3`. O contrato está em
[CONTRACTS.md](CONTRACTS.md).

## 9. Co-op, se fizer sentido

A sala (que existe até com o jogo fechado), a conexão, os convites por link e pela Steam, as regras e as contas já existem (`mb-coop`, `mb-peer`, `mb-steam` e `ModBridge.Coop`, no host).
O conector só lê o mundo e mexe nele, e o instalador do jogo devolve `HasCoop = true` para ele aparecer na tela. Modelos: `adapters/darksouls3/dll` (corpos que andam pelo jogo) e `adapters/re4/dll/src/coop.rs`
(corpos postos no lugar, quadro a quadro).

1. **As regras do jogo** (`mb_coop::Rules`): nome, arquivos de save, e duas escolhas. `guided` = dá para pôr o corpo do amigo no lugar a cada
   quadro; prefira esta, porque quem só anda atrás da posição fica para trás. `mirrored` = o inimigo repete o que faz no jogo do host.
2. **O jogo** (`trait mb_coop::Engine`): o conector implementa. O que tem resposta padrão pode ficar para depois.
3. **A sessão:** `mb_coop::Club` guarda tudo. Chame `answer` nos pedidos, `step` em cada quadro e `poses` na troca de posições.
4. **O que ele declara** (capacidades, [CONTRACTS.md](CONTRACTS.md) §26.5). O que faltar aqui o host não faz, e não avisa:

| Declare | Para |
| --- | --- |
| `coop.pose`, com `max_speed_mps` | Ver os amigos |
| `coop.puppet`, com `looks` se houver aparências prontas | O corpo do amigo, e a troca de aparência |
| `coop.combat`: `whole_map`, `respawn`, `loot_remove`, `experience`, `guest_quest_items` | Inimigos do mapa inteiro, morrer e assistir, saque e experiência |
| `coop.progress`, com `host_base` | Portas, chefes, itens-chave e a base do mundo do host |

| Quem joga espera | O conector responde com |
| --- | --- |
| Ver o amigo andar, bater e atirar | `make`, `guide` ou `steer`, `equip`, `blow`, `ask` |
| Ver e ouvir o tiro do amigo | `strike` toca o som e o clarão do jogo na arma do corpo dele, sem bala; `mb_coop::Gun` diz quando a arma de quem joga disparou |
| Nome e vida dos amigos na tela, e na mão no VR | `Club::mates` para `notice::mates` (`mb-vr-d3d12` ou `mb-d3d11`), a cada quadro; `notice::close` ao sair |
| O corpo ou a roupa dele | `body` e `dress`, ou `wear` com as aparências do jogo |
| O mesmo inimigo, no mesmo lugar, com a mesma vida | `Someone` completo (`alert`, `striking`, `blow`, `attacking`), `set_health`, `add_health`; com `guided`, `mb_coop::Twin` diz quando ele segue o do host e quando luta aqui |
| O inimigo notar o amigo, e ir atrás de quem está mais perto | `provoke`, com `mb_coop::notices` e `prey` |
| O inimigo sentir o golpe do amigo | em `add_health`, o susto do próprio jogo, com o descanso de `mb_coop::Hurt` |
| Porta, chefe e item valerem para os dois | `marks`, `raise`, `waits`, e `saves` (sem a pasta dos saves, o host não entrega itens) |
| A mesma história e o mesmo capítulo | `marks` com as marcas da história do jogo (`mb_coop::Told`: só as que ligam com a sala aberta são novidade) e `mb_coop::Chapter`, que diz quando pedir ao jogo a troca de capítulo |
| Voltar para o lado de quem hospeda, para quem foi longe | `ground`, e o botão em `calling` e `call_button`; a sala avisa, e ninguém é puxado por explorar. `fetch` pede ao jogo o lugar antes de a pessoa ir: em jogo que só carrega o que está em volta dela, sem isso ela cairia no vazio |
| O aviso do que um amigo fez | `act`, só para o que importa (porta, item-chave, chefe); marca sem nome, como a de uma caixa, não avisa |
| Caixa quebrada para todos, sem uma fala para cada uma | `marks` com o nome vazio |
| Não nascer dentro de uma parede ou de um carro | `ground` |
| Morrer, assistir e voltar junto | `hold`, `watch`, `gaze`, `resting`, `release`, `home` |
| Convidar pela Steam | `mb_steam::start`, antes da conexão com o bridge |

Erros que já custaram tempo:

- **Vida zero pode não derrubar.** Chame a morte do próprio jogo e olhe se o corpo cai.
- **O corpo do amigo não pode ferir ninguém:** quem conta o golpe dele é o jogo dele.
- **Ligar a marca não basta.** Porta, fogueira e chefe já carregados precisam mudar na tela de quem assiste. A mensagem não prova isso.
- **O save errado na sala.** Diga em `WorldState.save_id` qual é a partida: sem isso, quem carrega outra no meio da sala mistura as duas histórias.
- **Chamar uma função do jogo de fora dele.** O motor pode soltar, no meio da chamada, os objetos dela: funciona dez vezes e cai na seguinte.
  Entre como o próprio motor entra (na RE Engine, `mb_re_types::Engine::inside`).
- **Consertar um caso de cada vez.** Cada relato virava mais um número numa lista. A regra que vale para todos sai da tabela do jogo:
  [DESCOBRIR-O-JOGO.md](DESCOBRIR-O-JOGO.md).
- **Deixar os dois mundos decidirem o mesmo golpe.** O que prende dois corpos (golpe pelas costas, agarrão) é decidido por um jogo só; o outro repete
  com `mb_coop::Grab`.
- **Não invente o movimento do corpo.** Leia o que o jogo toca em quem joga (camada, banco, movimento, máscara, soma) e toque o mesmo no amigo.
- **Lista que fica de uma sala para outra:** saia, entre de novo e troque quem hospeda. O amigo não pode aparecer duas vezes, nem o item vir de novo.
- **Jogo com online que pune mods:** só fora dos servidores dele (passo 2).

**Provar sem um segundo computador:** `cargo run -p mb-peer --example fio -- CONVITE 75` liga um host de verdade a um convidado com a internet simulada (75 ms de ping,
oscilação e perda). O amigo de mentira é o `almas_falsas`, em `adapters/darksouls3/coop/examples`: com `MODBRIDGE_JOGO_FALSO=<jogo>:<versão>`, ele
se apresenta como outro jogo. Fotografe **o lado de quem assiste**, antes e depois, e meça a distância entre a cópia e o original.

## 10. Provar

- Testes sem o jogo: versão recusada, contas e saves. `cargo clippy -- -D warnings`, em 32 bits também se for o caso.
- No jogo: só com um conjunto de mudanças pronto, até 5 minutos por vez, na área isolada (`tools/janela-isolada.ps1`).
- Compare a imagem com e sem cada opção, em mais de uma cena. Um log dizendo "ligado" não é prova.
- Saves e opções da pessoa idênticos no fim, e a pasta do jogo como estava.

## Pedir a uma IA

> Leia `AGENTS.md`, `docs/CRIAR-CONECTOR.md`, `docs/DESCOBRIR-O-JOGO.md` e `docs/COMPARTILHADO.md`. Quero o conector do jogo **[nome]**, que está em **[pasta]**, **[com ou
> sem]** VR. Comece pelo passo 1 e me mostre as respostas e um plano antes de escrever código. O plano tem de dizer, item por item, qual peça
> do compartilhado cobre upscaler, quadros gerados, baixa latência, saves, instalação e, se eu quiser, VR e co-op, e o que precisa nascer lá. O que não der para fazer
> neste jogo, diga agora.
