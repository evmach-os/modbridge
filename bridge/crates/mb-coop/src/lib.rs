//! # mb-coop
//!
//! O co-op dentro do jogo (CONTRACTS §26), igual para todos: o corpo do amigo e a aparência dele, os inimigos de quem hospeda, vida e
//! progresso. Quem mexe no jogo é o [`Engine`]: a DLL, ou um jogo de mentira nos testes. As regras da sala são do host C#.
//!
//! - O amigo é um personagem criado aqui, que segue as poses dele. Nunca pelos servidores do jogo.
//! - Quem fere cada pessoa é a cópia do inimigo no jogo dela. A vida é uma só, a do host. Com [`Rules::mirrored`], a cópia anda e golpeia
//!   como a do host; sem isso, a inteligência do jogo daqui decide, e a posição só é corrigida quando os dois se separam.
//! - Saque: cada jogo entrega o seu. O que vale derrotar um inimigo, a sala divide, uma vez para cada um ([`Coop::earned`]).
//! - Num jogo que põe os corpos no lugar, o inimigo que luta com um convidado é emprestado ao jogo dele, e quem hospeda o segue ([`Led`]).
//! - O aliado que o jogo dá a quem joga é um só, o de quem hospeda ([`Ally`]).
//! - O convidado só vê os inimigos que existem no jogo de quem hospeda ([`Engine::veil`]).

mod acts;
mod aim;
mod ally;
mod anchor;
mod around;
#[cfg(test)]
mod arrive;
mod blend;
mod body;
mod bounty;
mod breed;
pub mod busy;
mod call;
mod campaign;
mod chapter;
mod chase;
mod club;
mod comers;
mod defeats;
pub mod doors;
pub mod ends;
mod fallen;
mod fight;
mod fights;
mod foe;
mod grab;
mod held;
pub mod herd;
pub mod hunt;
mod loan;
pub mod locks;
mod looks;
mod loot;
mod mates;
mod mood;
mod nest;
mod progress;
mod pulse;
mod quality;
pub mod ride;
#[cfg(test)]
mod rise;
mod room;
mod scenes;
mod sense;
#[cfg(test)]
mod shared;
mod shots;
mod sides;
mod spot;
mod stand;
mod state;
mod strike;
mod swap;
mod switches;
pub mod tape;
mod tempo;
mod terms;
mod thrown;
mod told;
pub mod turns;
mod veil;
mod wake;
mod wire;

use std::borrow::Cow;
use std::collections::{HashMap, HashSet};

use mb_shim::link::{plain_result, string_value};
use mb_shim::v1::coop_request::Action;
use mb_shim::v1::{
    Command, CommandReply, CommandResult, CoopLife, CoopPoseFrame, CoopPuppetSpawn, CoopRequest,
    EntityRef, Event, ResultCode, Value, ValueList, command_result::Payload, value::Kind,
};

pub use acts::{Deed, Deeds};
use aim::{Aims, Hunter, Notice, Rival, Weights};
use ally::Allies;
pub use ally::{Ally, AllyOrder, AllyState, captor};
pub use around::{Pieces, around, changes as around_changes};
use body::Own;
pub use body::{BODY_MAX, body_is_fine};
use bounty::Bounty;
pub use breed::{Breed, Breeds, FoeKind, Rank};
use campaign::Campaign;
pub use campaign::{Line, Member, Now, To, Topic, When, Write};
pub use chapter::{Chapter, Go, at as chapter_at, split as chapter_split};
pub use club::Club;
use comers::Comers;
use defeats::Defeats;
use fallen::{Fallen, News};
pub use fallen::{Gaze, View};
pub use fight::{FightRules, Target};
pub use fights::{Fighter, Fights};
pub use foe::{Back, Lead, Led, Twin};
pub use grab::{Grab, Hold, Holding, nearest};
use held::Hands;
pub use held::Held;
pub use looks::{DEFAULT_LOOK, Look, choose, offered};
pub use loot::Item;
use loot::{Loot, Want};
pub use mates::Mate;
use mates::Mates;
pub use mb_coop_pose::{Body, Ease, Eased, Hand, Limb, Pose};
pub use mood::Mood;
use mood::{Knows, Moods, Plan, Seeker};
pub use nest::Nest;
use progress::Progress;
pub use progress::{Act, Mark};
use pulse::Pulse;
pub use room::LOAD_MS;
use room::{Kind as Role, Room, Step};
pub use scenes::{Pull, SCENE_WAITS, SceneId, Scenes, calls as scene_calls, in_reach, scene_key};
use sense::{Feels, Nature, Noise, Senses, Walker, Watcher};
pub use shots::{Gun, Hurt};
pub use sides::{Act as SideAct, Sides, Stance};
pub use spot::{Ground, loaded};
pub use stand::{Moves as StandMoves, Stand};
use state::{States, What};
use strike::{Striker, Strikes};
pub use swap::Swap;
use switches::Switches;
pub use tempo::{Fix, Tempo};
pub use terms::ByRank;
use terms::Terms;
use thrown::Thrown;
pub use thrown::{Throw, Toss};
pub use told::Told;
pub use veil::Kept;
use veil::Veil;
use wake::Wake;

/// O que muda de um jogo para outro.
#[derive(Clone, Copy)]
pub struct Rules {
    pub game: &'static str,
    /// O nome dos arquivos de save, como `*.sl2`.
    pub saves: &'static str,
    /// Que marcas do progresso valem sem estar na lista: as de uma área que ainda não carregou.
    pub unlisted: fn(u32) -> bool,
    /// O corpo do amigo vai aonde mandamos, quadro a quadro ([`Engine::guide`]). Falso: ele anda pelo jogo ([`Engine::steer`]).
    pub guided: bool,
    /// O inimigo dividido faz o que o de quem hospeda faz: anda por onde ele anda e repete os golpes dele, sem decidir nada aqui
    /// ([`Someone::striking`] também para inimigos, e [`Someone::blow`] deles é um número). Falso: a inteligência do jogo daqui luta.
    pub mirrored: bool,
    /// Com [`Rules::mirrored`]: até onde, em volta do corpo de um amigo, o jogo de quem hospeda também move os inimigos, em metros. Zero = só em volta
    /// de quem hospeda. `f32::INFINITY` = o jogo move tudo o que está carregado: onde quem hospeda ainda conta de um inimigo, é ele quem manda.
    pub around: f32,
    /// O mais depressa que alguém anda neste jogo, em m/s, com veículos: além disso é teleporte. Zero = o de quem anda a pé.
    pub fastest: f32,
}

/// Alguém no mundo, na leitura de agora.
#[derive(Clone, Debug, Default, PartialEq, serde::Serialize, serde::Deserialize)]
pub struct Someone {
    pub id: u32,
    pub player: bool,
    pub at: [f32; 3],
    /// Graus do contrato.
    pub yaw: f32,
    pub health: [i32; 2],
    /// Está dando um golpe ou atirando.
    pub striking: bool,
    /// Pediu um ataque que ainda pode ferir alguém, também de longe: feitiço, arco. Um inimigo: está no meio de um golpe, e só troca de jogo
    /// depois dele.
    pub attacking: bool,
    /// Para cima, em graus.
    pub pitch: f32,
    /// Quem joga em VR: a cabeça e as mãos, no espaço do corpo (`mb-coop-pose`), a partir de `at` e de `yaw`. `None` = no monitor.
    #[serde(with = "tape::limbs")]
    pub body: Option<Body>,
    /// `CoopPoseFlag` que só o jogo sabe: arma na mão, agachado, caído.
    pub flags: u32,
    /// O jogo está com o corpo dele: uma cena, ou uma porta.
    pub busy: bool,
    /// Quem joga aqui está num veículo. Ali dois ficam colados, e anda-se depressa: a sala não o tira do lugar.
    pub rides: bool,
    /// O que tem na mão, no nome que o outro jogo entende.
    pub hand: String,
    /// Um inimigo do jogo. Só a vida destes pode mudar com o número de pessoas ([`Engine::toughen`]).
    pub foe: bool,
    /// A categoria dele: a vida a mais de cada uma é outra.
    #[serde(default)]
    pub rank: Rank,
    /// Um inimigo: já viu alguém para atacar? `None` = o jogo não diz.
    pub alert: Option<bool>,
    /// Um inimigo que o jogo já criou e que ainda não entrou no mundo: num armário, atrás de uma porta ([`Engine::rouse`]).
    /// Só quando uma peça do cenário o segura: quem ainda carrega não espera, e seria tomado por um que alguém soltou.
    pub waits: bool,
    /// O golpe em curso, no nome que o mesmo jogo entende; vazio = um golpe qualquer.
    pub blow: String,
    /// O que a pessoa está pedindo ao corpo neste instante (golpear, rolar, defender), no nome que o mesmo jogo entende; vazio = nada.
    /// O corpo do amigo recebe os mesmos pedidos e faz tudo com a arma dele.
    pub asks: String,
    /// Um inimigo ou aliado: em que ponto o golpe em curso está, na unidade do jogo; `None` = o jogo não diz.
    pub phase: Option<f32>,
    /// Os valores que o jogo põe por cima do movimento em curso, numa ordem que é do jogo e só cresce no fim: de um inimigo ou aliado, os que
    /// escolhem a mistura; de uma pessoa, o que mais o corpo dela precisa. A ordem de uma pessoa pode ser outra que a dos inimigos. NaN = este
    /// não se sabe; vazio = o jogo não os tem. Um valor que deixa de ir deixa valer o último: para desfazer, mande o neutro.
    #[serde(with = "tape::loose")]
    pub blend: Vec<f32>,
    /// O que o jogo faz com o corpo da pessoa sem ser um pedido de luta: um gesto, sentar, abrir uma porta, pegar um item. No nome que o mesmo
    /// jogo entende; vazio = nada. O corpo do amigo só faz o movimento: nada muda no mundo daqui.
    pub scene: String,
    /// O movimento em curso ([`Someone::scene`]) é preso a um ponto do mundo, onde o jogo pôs a pessoa: escada, alavanca, baú, fogueira. O
    /// corpo do amigo vai ao mesmo lugar e à mesma direção ([`Engine::place`]) antes de o repetir.
    pub fixed: bool,
}

impl Someone {
    fn alive(&self) -> bool {
        self.health[0] > 0
    }
}

/// O que criar e onde.
#[derive(Clone, Debug, PartialEq)]
pub struct Make {
    /// Como em `EntityState.extra["record"]`; vazio = o corpo de um amigo.
    pub record: String,
    /// A aparência do amigo; vazio = a do costume.
    pub look: String,
    /// O corpo que o amigo criou no jogo dele ([`Engine::body`]); vazio = o do costume.
    pub body: String,
    pub at: [f32; 3],
    pub yaw: f32,
    /// O nome do amigo, e o número dele na sala; zero = é um inimigo.
    pub name: String,
    pub peer: u32,
}

/// O que houve com quem se pediu em [`Engine::summon`].
#[derive(Clone, Copy, Debug, PartialEq, Eq, serde::Serialize, serde::Deserialize)]
pub enum Summoned {
    /// Nasce com o mesmo número, ou já existe.
    Comes,
    /// Já foi derrotado aqui, pelo que o jogo guardou.
    Fallen,
    /// Ainda não: o lugar dele não está carregado, ou a cena está desligada. Pede-se de novo mais tarde.
    Later,
}

/// Para onde alguém vai: a direção no chão, de comprimento 0 (parado) a 1, e para onde fica virado, em graus do contrato.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Way {
    pub ahead: [f32; 2],
    pub yaw: f32,
    /// Disparando, e não só correndo.
    pub sprint: bool,
}

/// O jogo. Tudo se refere a alguém da última leitura. O corpo de um amigo só imita: não pode tirar vida de ninguém aqui, porque quem conta
/// o golpe dele é o jogo do amigo.
pub trait Engine {
    /// Começa a criar; um por vez.
    fn make(&mut self, make: &Make) -> Result<(), String>;
    /// O personagem pedido, quando ficar pronto.
    fn made(&mut self) -> Option<u32>;
    /// O pedido não deu certo, e por quê: a sala não espera o prazo dele acabar. Dito uma vez.
    fn unmade(&mut self) -> Option<String> {
        None
    }
    /// Um amigo: ao lado da pessoa, e golpe nenhum o mata.
    fn befriend(&mut self, id: u32);
    fn remove(&mut self, id: u32);
    fn steer(&mut self, _id: u32, _way: Way) {}
    /// Só com [`Rules::guided`]: o lugar, o giro e o andar do amigo neste quadro. Com [`Rules::mirrored`] também, os do inimigo dividido;
    /// sem notícia dele num quadro, quem manda é o jogo daqui.
    fn guide(&mut self, _id: u32, _pose: &Pose) {}
    /// O que o amigo tem na mão.
    fn equip(&mut self, _id: u32, _hand: &str) {}
    /// O corpo que a pessoa criou e o que ela veste, num texto que este mesmo jogo entende noutro computador. `None` = o jogo não tem isto,
    /// ou está no menu.
    fn body(&mut self) -> Option<String> {
        None
    }
    /// O amigo mudou de corpo ou de roupa. Falso = só criando de novo.
    fn dress(&mut self, _id: u32, _body: &str) -> bool {
        false
    }
    /// Um inimigo daqui levou um golpe de `by`, o corpo de um amigo, ou o viu no jogo dele: que o veja aqui também.
    fn provoke(&mut self, _id: u32, _by: u32) {}
    /// O amigo, ou com [`Rules::mirrored`] um inimigo, dá este golpe ([`Someone::blow`]).
    fn blow(&mut self, id: u32, _which: &str) {
        self.strike(id);
    }
    /// Os lugares que o jogo tem carregados, com os inimigos deles já no mundo. Vazio = o jogo não sabe dizer.
    fn places(&mut self) -> Vec<String> {
        Vec::new()
    }
    /// Os outros mapas que o jogo tem carregados agora, no mesmo chão e com a mesma origem do da pessoa: quem está neles é visto daqui.
    fn worlds(&mut self) -> Vec<String> {
        Vec::new()
    }
    /// A que lugar de [`Engine::places`] este inimigo pertence. `None` = não se sabe, e ele nunca some.
    fn place_of(&self, _id: u32) -> Option<String> {
        None
    }
    /// Este inimigo nunca se esconde agora: é um chefe, está numa cena, ou preso a alguém.
    fn spares(&self, _id: u32) -> bool {
        true
    }
    /// Só para medir: acabou esta parte do quadro.
    fn lap(&self, _part: &'static str) {}
    /// Quem joga aqui o vê na tela, ou poderia vê-lo?
    fn sees(&self, _id: u32) -> bool {
        true
    }
    /// Esconde por inteiro, ou devolve como estava: sem imagem, som, corpo, golpe nem inteligência, e sem que o jogo o dê por morto. Nada disto
    /// vai para um save. Devolver quem não está escondido não faz nada.
    fn veil(&mut self, _id: u32, _on: bool) {}
    /// Tira do mundo, pelo caminho do próprio jogo, um que já está escondido: vivo, sem contar morte, sem soltar nada, e com a vida e o lugar
    /// guardados. [`Engine::veil`] com falso o chama de volta. Falso = agora não dá, e ele fica só escondido.
    fn retire(&mut self, _id: u32) -> bool {
        false
    }
    /// Como a ficha dele estava quando o jogo daqui o autorizou a nascer. `None` = não se sabe.
    fn birth(&self, _id: u32) -> Option<Nest> {
        None
    }
    /// Onde a ficha deste está agora, já nascido ou não.
    fn stands(&self, _id: u32) -> Option<[f32; 3]> {
        None
    }
    /// Faz nascer aqui, pelo mapa, o inimigo que já nasceu no jogo de um amigo. `birth` = como a ficha estava lá, com o lugar já conferido;
    /// `None` = vale a daqui. Quem o jogo daqui já autorizou fica como está.
    fn summon(&mut self, _id: u32, _birth: Option<&Nest>) -> Result<Summoned, String> {
        Err("este jogo não faz nascer inimigos a pedido".into())
    }
    /// Este inimigo à espera ([`Someone::waits`]) já saiu no jogo de um amigo: que saia aqui também, pelo caminho do próprio jogo. Vem de novo
    /// até ele sair.
    fn rouse(&mut self, _id: u32) {}
    /// O amigo passa a pedir isto ao corpo dele, até a próxima vez ([`Someone::asks`]).
    fn ask(&mut self, _id: u32, _what: &str) {}
    /// O corpo do amigo faz este movimento ([`Someone::scene`]); vazio = acabou.
    fn perform(&mut self, _id: u32, _what: &str) {}
    /// A aparência de quem joga aqui; vazio = a do jogo.
    fn wear(&mut self, _look: &str) {}
    /// Só com [`Rules::guided`] e [`Rules::mirrored`]: em que ponto o golpe está no jogo que move o inimigo ou o aliado, a cada passo. Ver
    /// [`Tempo::fix`].
    fn tempo(&mut self, _id: u32, _tempo: Tempo) {}
    /// Os valores que vão com o movimento lá ([`Someone::blend`]), a cada passo, na hora da pose: com [`Rules::guided`], os de um amigo; com
    /// [`Rules::mirrored`] também, os de um inimigo ou aliado. NaN = este não se sabe.
    fn blend(&mut self, _id: u32, _values: &[f32]) {}
    /// O mesmo: de quem é o inimigo agora, a cada passo. Emprestado, também o de quem hospeda vem por [`Engine::guide`], até [`Led::Back`].
    fn lead(&mut self, _id: u32, _led: Led) {}
    /// Este inimigo dividido luta com a pessoa daqui ([`Twin::fights`])? A sala o pede emprestado a quem hospeda. `None` = este jogo não
    /// sabe mover um inimigo emprestado.
    fn fights(&self, _id: u32) -> Option<bool> {
        None
    }
    /// Os aliados que o jogo dá a quem joga e estão no mundo agora. Eles também vêm na leitura, com a vida acima de zero até morrerem.
    fn allies(&mut self) -> Vec<Ally> {
        Vec::new()
    }
    /// Dá esta ordem ao aliado, como se quem joga aqui a desse. Vem de novo, de tempos em tempos, até ele a cumprir.
    fn order(&mut self, _id: u32, _order: AllyOrder) {}
    /// Põe o aliado no chão, à espera de ajuda, ou de pé, pelo caminho do jogo. Vem de novo, de tempos em tempos, até acontecer.
    fn lay(&mut self, _id: u32, _down: bool) {}
    /// Como o aliado está no jogo de quem hospeda, a cada passo.
    fn attend(&mut self, _id: u32, _state: AllyState) {}
    /// O aliado está sentado neste veículo no jogo de quem hospeda ([`Ally::aboard`]), a cada passo enquanto estiver. Há veículo que só parte
    /// com ele dentro: senta-se o daqui, pelo caminho do jogo, sem recomeçar se ele já está.
    fn board(&mut self, _id: u32, _vehicle: u32) {}
    fn place(&mut self, id: u32, at: [f32; 3], yaw: f32);
    /// Soma isto ao lugar onde ele está agora, sem desfazer o que andou desde a leitura. `at` = onde ele estava nela.
    fn nudge(&mut self, id: u32, by: [f32; 3], at: [f32; 3], yaw: f32) {
        self.place(id, std::array::from_fn(|i| at[i] + by[i]), yaw);
    }
    fn strike(&mut self, id: u32);
    /// O que os inimigos que este jogo move arremessaram desde a última pergunta: o que nasceu, e onde cada um acabou. Uma cópia
    /// feita por [`Engine::toss`] nunca entra.
    fn throws(&mut self) -> Vec<Throw> {
        Vec::new()
    }
    /// O que um inimigo arremessou voa, ou acabou, no jogo do amigo `by`: fazer aqui uma cópia, que só pode ferir quem joga aqui.
    /// [`Toss::foe`] já vem com o número do inimigo daqui.
    fn toss(&mut self, _by: u32, _throw: &Throw) {}
    /// O que têm nas mãos os inimigos que este jogo move. Só com a sala aberta, dez vezes por segundo.
    fn held(&mut self) -> Vec<Held> {
        Vec::new()
    }
    /// O que este inimigo tem nas mãos no jogo que o move: repetido de tempos em tempos, também sem mudar nada.
    fn arm(&mut self, _held: &Held) {}
    /// Este personagem pode seguir o de quem hospeda? Erro = o motivo, como ser de uma missão deste save.
    fn may_bind(&self, _id: u32) -> Result<(), String> {
        Ok(())
    }
    /// Este passa a ser protegido, ou deixa de ser. Verdadeiro = neste jogo os golpes daqui não o matam: sobra um restinho de vida até a sala
    /// dizer que ele caiu.
    fn guard(&mut self, _id: u32, _on: bool) -> Result<bool, String> {
        Ok(false)
    }
    /// Quem deu o último golpe nele. Só se pergunta quando ele perdeu vida. `None` = o jogo não diz; zero = ninguém que se conheça.
    fn striker(&self, _id: u32) -> Option<u32> {
        None
    }
    /// A sala divide o saque dos corpos e baús deste jogo? Falso = cada um recebe o próprio.
    fn shares_loot(&self) -> bool {
        false
    }
    /// O que há neste corpo ou baú. `None` = o jogo ainda não sorteou.
    fn loot(&mut self, _id: u32) -> Result<Option<Vec<Item>>, String> {
        Ok(Some(Vec::new()))
    }
    /// Dá à pessoa e tira do corpo, de uma vez. `None` = não vem de corpo nenhum.
    fn trade(
        &mut self,
        _body: Option<u32>,
        _give: &[Item],
        _remove: &[Item],
    ) -> Result<(), String> {
        Err("neste jogo cada um recebe o próprio saque".into())
    }
    /// O jogo oferece o saque deste corpo ou baú?
    fn offer(&mut self, _id: u32, _on: bool) -> Result<(), String> {
        Ok(())
    }
    /// A pessoa acaba de apertar o botão de pegar (`None`), ou de fechar a mão do VR neste lugar.
    fn reaches(&mut self) -> Vec<Option<[f32; 3]>> {
        Vec::new()
    }
    /// Zero mata, pelo caminho do jogo.
    fn set_health(&mut self, id: u32, health: i32);
    /// Soma, sem desfazer o que o jogo tirou no mesmo instante.
    fn add_health(&mut self, id: u32, by: i32);
    /// Este inimigo vai cair agora, por conta da sala, e a baixa dele não é nova. Nas outras mortes que vêm da sala, [`Engine::set_health`] e
    /// [`Engine::add_health`] com vida zero contam a baixa pelo caminho do próprio jogo, uma vez por inimigo.
    fn uncounted(&mut self, _id: u32) {}
    /// Tudo que o jogo divide, como está no save. `None` = sem partida.
    fn marks(&mut self) -> Option<Vec<Mark>>;
    /// O que se fez nesta marca, com o nome de quem ou do lugar, para o aviso dizer com palavras.
    fn act(&mut self, _id: u32) -> Option<(Act, String)> {
        None
    }
    /// Liga estas marcas; falso = o jogo não tem a marca.
    fn raise(&mut self, ids: &[u32]) -> Result<Vec<(u32, bool)>, String>;
    /// A lista do progresso pelas seis formas, inteira, como está no save. Vazio = o jogo só tem as marcas de [`Engine::marks`]. O que só vale
    /// depois de carregar já conta, se o save o tem.
    fn lines(&mut self) -> Vec<Line> {
        Vec::new()
    }
    /// Grava estas no save, na ordem. Falso = ainda não deu, e a sala pede de novo. Erro = agora não é hora (cena, combate, carregando).
    fn write(&mut self, all: &[Write]) -> Result<Vec<bool>, String> {
        Ok(vec![false; all.len()])
    }
    /// Aceita por [`Engine::raise`], mas só acontece quando a pessoa chegar lá: um chefe que acorda com ela na arena.
    fn waits(&self, _id: u32) -> bool {
        false
    }
    /// O capítulo da sala a que este jogo não pôde ir, dito uma vez: os amigos ficam sabendo que a pessoa não está com eles.
    fn apart(&mut self) -> Option<String> {
        None
    }
    /// O que vai e volta no mundo (elevador, ponte que gira), e em que lado está. Só do que o jogo tem agora.
    fn switches(&mut self) -> Vec<(u32, bool)> {
        Vec::new()
    }
    /// Leva um deles a este lado, como se alguém o tivesse usado. Falso = este jogo não o tem.
    fn switch(&mut self, _id: u32, _on: bool) -> Result<bool, String> {
        Ok(false)
    }
    /// Quem o jogo chamou só para a pessoa daqui e tem de estar no de todos, como um invasor: falso = já foi embora, vivo. Só do que o jogo tem
    /// agora; no jogo dos amigos, é [`Engine::switch`] que o traz, com este número, de tempos em tempos enquanto ele estiver aqui.
    fn comers(&mut self) -> Vec<(u32, bool)> {
        Vec::new()
    }
    /// A pasta dos saves.
    fn saves(&self) -> Option<String>;
    /// Dá a um inimigo outra vida, `[a de agora, a cheia]`, sem contar como golpe nem cura. `own` = a cheia que o jogo lhe deu: é essa que
    /// pode ir para um save. Falso = não deu, e a sala não insiste.
    fn toughen(&mut self, _id: u32, _life: [i32; 2], _own: i32) -> bool {
        false
    }
    /// O jogo refaz a vida cheia sozinho, e o adaptador põe na conta dele o que [`Coop::health`] diz. Falso = a sala a escreve, em [`Engine::toughen`].
    fn grows(&self) -> bool {
        false
    }
    /// O equilíbrio do próprio jogo para mais de um jogador, com quantos jogam juntos; 1 = sozinho, ou a sala escolheu outra mecânica. Vem a cada passo.
    /// Verdadeiro = o jogo tem um, e ele obedece.
    fn balance(&mut self, _players: u32) -> bool {
        false
    }
    /// A dificuldade que a pessoa daqui escolheu, mesmo que agora valha a de quem hospeda; o nome é do jogo. `None` = não se sabe.
    fn difficulty(&self) -> Option<String> {
        None
    }
    /// Joga na dificuldade de quem hospeda, sem que o save da pessoa mude; `None` = na dela. Vem a cada passo, também carregando.
    fn play_at(&mut self, _difficulty: Option<&str>) {}
    fn say(&mut self, text: &str);
    /// Só para o log: o caminho dos golpes, quando algo acontece.
    fn note(&mut self, _text: &str) {}
    /// Onde há chão e parede. Com isto a sala escolhe onde quem entra surge, e o corpo de um amigo não atravessa nada.
    fn ground(&self) -> Option<&dyn Ground> {
        None
    }
    /// Quem morre daqui em diante não volta sozinho: espera [`Engine::release`]. Falso = o jogo como sempre foi.
    fn hold(&mut self, _on: bool) {}
    /// Quem morreu pode voltar, neste lugar de descanso (um texto que o mesmo jogo entende); vazio = onde o jogo quiser.
    fn release(&mut self, _place: &str) {}
    /// O amigo morreu no jogo dele: o corpo daqui cai também.
    fn fell(&mut self, id: u32) {
        self.set_health(id, 0);
    }
    /// Onde a pessoa nasceria se morresse agora.
    fn home(&self) -> Option<String> {
        None
    }
    /// O lugar de descanso em que a pessoa está sentada.
    fn resting(&self) -> Option<String> {
        None
    }
    /// A câmera de quem assiste, a cada passo; `None` = a do jogo.
    fn watch(&mut self, _view: Option<View>) {}
    /// O jogo deve carregar este lugar com a pessoa parada onde está: ela só vai quando houver chão lá. `None` = não precisa mais. Vem
    /// a cada passo.
    fn fetch(&mut self, _place: Option<[f32; 3]>) {}

    /// A pessoa segura o botão de voltar para o lado de quem hospeda? Só se pergunta enquanto ela está longe dele.
    fn calling(&mut self) -> bool {
        false
    }
    /// Que botão é esse, para o aviso: `segure os dois analógicos`. Vazio = só pela tela do ModBridge.
    fn call_button(&self) -> &'static str {
        ""
    }
    /// Os controles de quem assiste.
    fn gaze(&mut self) -> Gaze {
        Gaze::default()
    }
}

/// O nome, na sala, do que a pessoa pede ao corpo.
const ASK: &str = "ask";
/// E o do movimento que o jogo faz com o corpo dela.
const SCENE: &str = "scene";

type Fault = (ResultCode, String);
type Data = HashMap<String, Value>;

/// Um corpo ainda por nascer.
struct Birth {
    /// O pedido a responder; `None` = o corpo se perdeu e volta sozinho.
    request: Option<u64>,
    spawn: CoopPuppetSpawn,
    /// Quando desistir.
    until: i64,
    /// O corpo que a pessoa criou não saiu: vai o do costume, até a próxima tentativa.
    plain: bool,
}

/// O jogo leva uns quadros; o host C# espera até 8 s.
const BIRTH_MS: i64 = 6_000;
/// Quanto esperar por um corpo que passou do prazo, antes de pedir outro ao jogo; menos, se é o de um amigo, a quem o do costume serve.
const OWED_MS: i64 = 10_000;
const OWED_FRIEND_MS: i64 = 1_000;
/// Quem ficou com o corpo do costume tenta o dele de novo depois disto, e quantas vezes.
const RETRY_MS: i64 = 8_000;
const RETRIES: u32 = 5;
/// Quem anda de elevador ao lado do amigo não pode chegar muito depois.
const SWITCHES_MS: i64 = 100;
/// O progresso muda devagar.
const MARKS_MS: i64 = 500;

/// O aviso de que o jogo não carregou o lugar a que a pessoa ia.
pub const NOT_THERE: &str = "O lugar não carregou. Você continua aqui.";

/// O aviso a quem foi longe de quem hospeda.
fn far_from(host: &str, button: &str) -> String {
    let how = match button {
        "" => "use \"Ir até o host\" no ModBridge",
        button => button,
    };
    format!("Você está longe de {host}. Para voltar para o lado, {how}.")
}

/// O que mandar ao ModBridge depois de um passo.
#[derive(Default)]
pub struct Out {
    pub results: Vec<CommandResult>,
    pub events: Vec<Event>,
    pub poses: Option<CoopPoseFrame>,
    /// O que dar à pessoa agora por inimigos derrotados: almas, experiência.
    pub rewards: Vec<i32>,
    /// Marcas do progresso que acabam de ser ligadas aqui por conta de um amigo.
    pub raised: Vec<u32>,
}

pub struct Coop {
    rules: Rules,
    room: Room,
    progress: Progress,
    campaign: Campaign,
    bounty: Bounty,
    defeats: Defeats,
    /// Inimigos recém-ligados aos de quem hospeda, até a primeira notícia da vida deles.
    fresh: HashSet<u32>,
    /// O que cada amigo só diz quando muda.
    states: States,
    /// O que sai no próximo passo.
    rewards: Vec<i32>,
    raised: Vec<u32>,
    births: Vec<Birth>,
    /// O primeiro da fila já foi pedido ao jogo.
    making: bool,
    /// O que o jogo ainda está criando para um pedido que passou do prazo, e até quando esperar por ele.
    owed: Option<(CoopPuppetSpawn, i64)>,
    looked_ms: i64,
    switches: Switches,
    comers: Comers,
    turned_ms: i64,
    /// O que a pessoa tem na mão, como já foi contado.
    hand: Option<String>,
    worn: String,
    own: Own,
    /// Corpos a criar de novo, com outra roupa.
    redo: Vec<u32>,
    /// Amigos com o corpo do costume no lugar do deles: quando tentar de novo, e quantas vezes já tentou.
    plain: HashMap<u32, (i64, u32)>,
    fallen: Fallen,
    mates: Mates,
    pulse: Pulse,
    allies: Allies,
    terms: Terms,
    /// A vida que quem hospeda disse de quem não estava na leitura: vale quando ele aparecer.
    lives: HashMap<u32, CoopLife>,
    loot: Loot,
    veil: Veil,
    wake: Wake,
    thrown: Thrown,
    hands: Hands,
    /// Só nas provas.
    tape: Option<tape::Tape>,
}

fn wrong(why: &str) -> Fault {
    (ResultCode::InvalidArgument, why.into())
}

fn missing() -> Fault {
    let why = "essa entidade não está por perto";
    (ResultCode::NotFound, why.into())
}

fn closed() -> Fault {
    let why = "o jogo está no menu ou carregando";
    (ResultCode::Unavailable, why.into())
}

pub fn entity_id(id: u32) -> String {
    format!("0x{id:08x}")
}

fn parse(id: &str) -> Option<u32> {
    u32::from_str_radix(id.strip_prefix("0x")?, 16).ok()
}

fn answer(id: u64, done: Result<Data, Fault>) -> CommandResult {
    match done {
        Ok(data) => CommandResult {
            payload: Some(Payload::Reply(CommandReply {
                code: ResultCode::Ok as i32,
                data,
                ..CommandReply::default()
            })),
            ..plain_result(id, ResultCode::Ok, "")
        },
        Err((code, why)) => plain_result(id, code, &why),
    }
}

fn event(game: &str, kind: &str, source: Option<u32>, target: Option<u32>, data: Data) -> Event {
    let who = |id: u32| EntityRef {
        game: game.into(),
        session: String::new(),
        id: entity_id(id),
    };
    Event {
        r#type: kind.into(),
        source: source.map(who),
        target: target.map(who),
        data,
        ..Event::default()
    }
}

fn told_of(game: &str, player: u32, news: News) -> Event {
    let (kind, data) = match news {
        News::Fell { home } => (
            "coop.fell",
            Data::from([("place".into(), string_value(&home))]),
        ),
        News::Rested { place } => (
            "coop.rested",
            Data::from([("place".into(), string_value(&place))]),
        ),
        News::Back => ("coop.returned", Data::new()),
    };
    event(game, kind, Some(player), None, data)
}

fn me(all: &[Someone]) -> Option<&Someone> {
    all.iter().find(|s| s.player)
}

impl Coop {
    pub fn new(rules: Rules) -> Self {
        Self {
            rules,
            room: Room::new(rules.fastest),
            progress: Progress::new(rules.unlisted),
            campaign: Campaign::default(),
            bounty: Bounty::default(),
            defeats: Defeats::default(),
            fresh: HashSet::new(),
            states: States::default(),
            rewards: Vec::new(),
            raised: Vec::new(),
            births: Vec::new(),
            making: false,
            owed: None,
            looked_ms: 0,
            switches: Switches::default(),
            comers: Comers::default(),
            turned_ms: 0,
            hand: None,
            worn: String::new(),
            own: Own::default(),
            redo: Vec::new(),
            plain: HashMap::new(),
            fallen: Fallen::default(),
            mates: Mates::default(),
            pulse: Pulse::default(),
            allies: Allies::default(),
            terms: Terms::default(),
            lives: HashMap::new(),
            loot: Loot::default(),
            veil: Veil::default(),
            wake: Wake::default(),
            thrown: Thrown::default(),
            hands: Hands::default(),
            tape: None,
        }
    }

    /// Daqui em diante, tudo o que o jogo disser vai para a fita ([`tape::play`] a repete sem o jogo). Só nas provas, e antes de a sala abrir.
    pub fn record(&mut self, mut tape: tape::Tape) {
        tape.begin(&self.rules);
        self.tape = Some(tape);
    }

    /// Um passo com a fita ligada; sem ela, só o passo.
    fn taped<E: Engine, T>(
        &mut self,
        game: &mut E,
        all: &[Someone],
        line: impl FnOnce() -> serde_json::Value,
        plain: impl FnOnce(&mut Self, &mut E) -> T,
        work: impl FnOnce(&mut Self, &mut tape::Taped<'_, E>) -> T,
        said: impl FnOnce(&T) -> Vec<String>,
    ) -> T {
        let Some(mut tape) = self.tape.take() else {
            return plain(self, game);
        };
        let out = tape.around(game, all, line(), |g| work(self, g), said);
        self.tape = Some(tape);
        out
    }

    /// Há sala aberta: as leituras precisam ser rápidas.
    pub fn is_open(&self) -> bool {
        self.room.is_open()
    }

    /// É esta pessoa quem hospeda?
    pub fn is_host(&self) -> bool {
        self.room.is_host()
    }

    /// Onde este amigo está no jogo dele, mesmo que o corpo daqui tenha ficado para trás.
    pub fn whereabouts(&self, id: u32) -> Option<[f32; 3]> {
        self.room.whereabouts(id)
    }

    /// Quanto o laço do jogo pode dormir, até `most`, sem perder a hora de mandar as poses. `now` = o mesmo relógio de [`Coop::tick`].
    pub fn rest(&self, now: i64, most: std::time::Duration) -> std::time::Duration {
        let left = self.room.left(now).max(1).unsigned_abs();
        most.min(std::time::Duration::from_millis(left))
    }

    /// Os amigos com corpo aqui, para o HUD.
    pub fn mates(&self) -> Vec<Mate> {
        self.mates.all()
    }

    /// O corpo de cada um de [`Coop::mates`], na mesma ordem; `None` = ainda não nasceu aqui.
    pub fn mates_bodies(&self) -> Vec<Option<u32>> {
        self.mates.keys().map(|k| self.room.puppet(k)).collect()
    }

    pub fn is_friend(&self, id: u32) -> bool {
        self.room.is_friend(id)
    }

    /// Segue alguém da sala: o corpo de um amigo, ou um inimigo ligado ao de quem hospeda.
    pub fn is_puppet(&self, id: u32) -> bool {
        self.room.is_puppet(id)
    }

    /// Onde está um baú, que não vem na leitura.
    pub fn thing(&mut self, id: u32, at: [f32; 3]) {
        self.loot.thing(id, at);
    }

    /// O jogo daqui quis dar isto à pessoa por derrotar `enemy`, e o adaptador segurou. O que for dela sai em [`Out::rewards`].
    pub fn earned(&mut self, enemy: u32, amount: i32, now: i64) {
        // O corpo de um amigo que cai não vale nada.
        if self.room.is_friend(enemy) {
            return;
        }
        let (id, shared) = (self.room.first(enemy), self.room.is_shared(enemy));
        self.rewards
            .extend(self.bounty.earned(id, amount, shared, now));
    }

    /// Onde está o amigo que quem caiu assiste, ou vai assistir: o cenário em volta dele tem de estar inteiro aqui. `None` = de pé.
    pub fn beside(&self) -> Option<[f32; 3]> {
        self.fallen.beside()
    }

    /// O mesmo que [`Coop::earned`], num jogo que não diz por quem pagou: a sala acha entre os que caíram. `fallen` = cada inimigo lido
    /// agora: (quem, quanto vale, vivo).
    pub fn earned_by_the_fallen(
        &mut self,
        fallen: impl IntoIterator<Item = (u32, i32, bool)>,
        amounts: impl IntoIterator<Item = i32>,
        now: i64,
    ) {
        for (id, worth, alive) in fallen {
            self.bounty.seen(id, worth, alive, now);
        }
        for amount in amounts {
            self.bounty.nameless(amount, now);
        }
        for (enemy, amount) in self.bounty.named(now) {
            match enemy {
                Some(enemy) => self.earned(enemy, amount, now),
                None => self.rewards.push(amount),
            }
        }
    }

    /// A sala divide o progresso agora? Só então vale ler os itens.
    pub fn is_sharing(&self) -> bool {
        self.progress.watching
    }

    /// Os itens que o jogo só entrega uma vez, e se a pessoa já os recebeu. Devolve os que ela tem a receber: entregar um liga a marca
    /// dele, e na leitura seguinte ele já não vem.
    pub fn items(&mut self, all: Vec<(u32, bool)>, name: impl FnMut(u32) -> String) -> Vec<u32> {
        let (news, owed) = self.progress.items(all, name);
        self.room.news.extend(news);
        owed
    }

    /// `None` = a resposta sai depois, em [`Coop::tick`].
    pub fn answer(
        &mut self,
        game: &mut impl Engine,
        command: &Command,
        request: &CoopRequest,
        all: &[Someone],
        now: i64,
    ) -> Option<CommandResult> {
        self.taped(
            game,
            all,
            || serde_json::json!({ "o": "ask", "t": now, "id": command.request_id, "r": request }),
            |me, game| me.answer_now(game, command, request, all, now),
            |me, game| me.answer_now(game, command, request, all, now),
            tape::said_back,
        )
    }

    fn answer_now(
        &mut self,
        game: &mut impl Engine,
        command: &Command,
        request: &CoopRequest,
        all: &[Someone],
        now: i64,
    ) -> Option<CommandResult> {
        let id = command.request_id;
        if let Some(Action::PuppetSpawn(p)) = &request.action {
            let done = self.conceive(game, id, p, all, now);
            return done.err().map(|e| answer(id, Err(e)));
        }
        if game.shares_loot() {
            let want = match &request.action {
                Some(Action::LootRead(r)) => Some((&r.entity_id, Ok(Want::Read))),
                Some(Action::LootTake(t)) => {
                    let items = loot::read(&t.items);
                    Some((&t.entity_id, items.map(|i| Want::Take(i, t.effect()))))
                }
                Some(Action::LootRemove(r)) => {
                    Some((&r.entity_id, loot::read(&r.items).map(Want::Remove)))
                }
                _ => None,
            };
            if let Some((body, want)) = want {
                let done = self.plunder(game, id, body, want, now);
                return done.map(|done| answer(id, done));
            }
        }
        Some(answer(id, self.act(game, request, all, now)))
    }

    fn plunder(
        &mut self,
        game: &mut impl Engine,
        request: u64,
        body: &str,
        want: Result<Want, Fault>,
        now: i64,
    ) -> Option<Result<Data, Fault>> {
        let want = match want {
            Ok(want) => want,
            Err(e) => return Some(Err(e)),
        };
        let body = match (body, parse(body)) {
            // Um item solto não tem corpo; ler e tirar, só de algum.
            ("", _) if matches!(want, Want::Take(..)) => None,
            (_, Some(id)) if id != 0 => Some(self.room.current(id)),
            _ => return Some(Err(missing())),
        };
        self.loot.ask(game, request, body, want, now)
    }

    fn conceive(
        &mut self,
        game: &mut impl Engine,
        request: u64,
        p: &CoopPuppetSpawn,
        all: &[Someone],
        now: i64,
    ) -> Result<(), Fault> {
        me(all).ok_or_else(closed)?;
        let at = p.position.unwrap_or_default();
        if p.key == 0 || ![at.x, at.y, at.z].iter().all(|v| v.is_finite()) {
            return Err(wrong("falta a chave, ou a posição é inválida"));
        }
        if !body_is_fine(&p.body) {
            return Err(wrong("corpo inválido"));
        }
        self.forget(game, p.key);
        if p.base.is_empty() {
            self.mates.join(p.key, &p.name);
        }
        self.births.push(Birth {
            request: Some(request),
            spawn: p.clone(),
            until: now + BIRTH_MS,
            plain: false,
        });
        Ok(())
    }

    fn act(
        &mut self,
        game: &mut impl Engine,
        request: &CoopRequest,
        all: &[Someone],
        now: i64,
    ) -> Result<Data, Fault> {
        let find = |id: u32| all.iter().find(|s| s.id == id);
        let action = request.action.as_ref();
        match action.ok_or_else(|| wrong("falta a ação"))? {
            Action::Stream(s) => {
                self.room.stream(s.enabled, s.period_ms, s.interpolation_ms);
                self.terms.again();
            }
            Action::Share(s) => {
                let who = match s.entity_id.as_str() {
                    "" => None,
                    id => Some(parse(id).and_then(find).ok_or_else(missing)?.id),
                };
                if who.is_none() && self.worn != s.appearance {
                    self.worn.clone_from(&s.appearance);
                    game.wear(&self.worn);
                }
                self.hand = None;
                self.own.again();
                self.allies.again(s.key);
                self.room.share(s.key, who, s.every);
            }
            Action::Unshare(s) => self.room.unshare(s.key),
            Action::PuppetBind(b) => {
                let who = parse(&b.entity_id).and_then(find).ok_or_else(missing)?;
                if who.player || !who.alive() || self.room.is_friend(who.id) {
                    let why = "esse personagem não pode ser ligado: morreu ou é um jogador";
                    return Err((ResultCode::Unavailable, why.into()));
                }
                let may = game.may_bind(who.id);
                may.map_err(|why| (ResultCode::Unavailable, why))?;
                if self.veil.show(who.id, now) {
                    game.veil(who.id, false);
                }
                self.forget(game, b.key);
                // Uma ligação só por personagem: a de antes, que a sala já não usa, também mandaria nele.
                for old in self.room.bound_to(who.id) {
                    self.forget(game, old);
                }
                self.room.follow(b.key, who.id, Role::Bound, None);
                self.fresh.insert(who.id);
            }
            Action::PuppetRemove(r) => {
                self.states.leave(r.key);
                self.forget(game, r.key);
            }
            // Só `answer` cria: a resposta sai depois.
            Action::PuppetSpawn(_) => return Err(wrong("pedido fora de hora")),
            Action::PuppetEquip(e) => {
                let body = self.room.puppet(e.key);
                let hand = e.body.is_empty();
                let new = hand && (self.states).hear(e.key, What::Hand, &e.main_hand, body);
                let who = self.puppet(e.key)?;
                if hand {
                    if new {
                        game.equip(who, &e.main_hand);
                    }
                } else {
                    let fine = body_is_fine(&e.body);
                    fine.then_some(()).ok_or_else(|| wrong("corpo inválido"))?;
                    if self.room.dressed(e.key, &e.body) && !game.dress(who, &e.body) {
                        self.redo.push(who);
                    }
                }
            }
            Action::PuppetAction(a) if a.action == thrown::THROWN => {
                let who = self.puppet(a.key)?;
                let here = me(all).map_or([f32::NAN; 3], |me| me.at);
                let throw = self.thrown.hear(a.key, &a.hand, here, now);
                if let Some(throw) = throw {
                    game.toss(who, &throw.of(|id| self.room.current(id)));
                }
            }
            Action::PuppetAction(a) if a.action == held::HELD => {
                self.puppet(a.key)?;
                for h in held::read(&a.hand) {
                    let foe = self.room.current(h.foe);
                    game.arm(&Held { foe, ..h });
                }
            }
            Action::PuppetAction(a) => {
                let own = self.room.puppet(a.key).is_none();
                if self.allies.hear(a.key, own, &a.action, &a.hand, now) {
                    return Ok(Data::new());
                }
                let what = [(ASK, What::Ask), (SCENE, What::Scene)];
                let what = what.into_iter().find(|(name, _)| a.action == *name);
                let body = self.room.puppet(a.key);
                let (hand, spot) = match a.action == SCENE {
                    true => anchor::split(&a.hand),
                    false => (a.hand.as_str(), None),
                };
                let new = what.is_none_or(|(_, w)| self.states.hear(a.key, w, hand, body));
                let who = self.puppet(a.key)?;
                // Antes do movimento, e também quando só o ponto mudou.
                let off = |s: &anchor::Spot| {
                    find(who).is_none_or(|b| s.is_off(anchor::Spot::of(b), false))
                };
                if let Some(spot) = spot.filter(off) {
                    game.place(who, spot.at, spot.yaw);
                }
                if !new {
                    return Ok(Data::new());
                }
                if matches!(a.action.as_str(), "attack" | "power_attack") {
                    game.blow(who, &a.hand);
                } else if a.action == ASK {
                    game.ask(who, &a.hand);
                } else if a.action == SCENE {
                    game.perform(who, hand);
                }
            }
            Action::Life(l) => self.life(game, l, all, now)?,
            Action::Guard(g) => {
                let id = parse(&g.entity_id).ok_or_else(missing)?;
                let id = self.room.current(id);
                // A sala primeiro: ela anota a vida de antes do primeiro golpe já protegido.
                self.room.guard(id, g.enabled, find(id));
                match game.guard(id, g.enabled) {
                    Ok(holds) => self.room.holds(id, holds),
                    Err(why) => {
                        self.room.guard(id, false, None);
                        return Err((ResultCode::Unavailable, why));
                    }
                }
            }
            // Cada jogo entrega o seu saque: a sala não tem o que dividir nem o que fechar.
            Action::LootRead(_) => {
                let none = Kind::ListValue(ValueList::default());
                return Ok(HashMap::from([(
                    "items".into(),
                    Value { kind: Some(none) },
                )]));
            }
            Action::LootLock(l) if game.shares_loot() => {
                let id = parse(&l.entity_id).filter(|id| *id != 0);
                let id = self.room.current(id.ok_or_else(missing)?);
                let done = game.offer(id, !l.enabled);
                done.map_err(|why| (ResultCode::Unavailable, why))?;
                self.loot.lock(id, l.enabled);
            }
            Action::LootLock(_) => {}
            Action::ProgressWatch(w) => return self.watch(game, w.enabled, now),
            Action::ProgressApply(a) => {
                me(all).ok_or_else(closed)?;
                self.look(game, now)?;
                let (lines, marks): (Vec<_>, Vec<_>) =
                    a.marks.iter().partition(|m| self.campaign.has(&m.key));
                let mut lines = self.campaign.sort(&lines);
                if !lines.writes.is_empty() {
                    let done = game.write(&lines.writes);
                    let done = done.map_err(|why| (ResultCode::Unavailable, why))?;
                    self.campaign.done(&mut lines, &done);
                }
                let marks: Vec<_> = marks.into_iter().cloned().collect();
                let mut asked = self.progress.sort(&marks);
                asked.applied.append(&mut lines.applied);
                asked.refused.append(&mut lines.refused);
                let wanted = std::mem::take(&mut asked.wanted);
                let done = if wanted.is_empty() {
                    Vec::new()
                } else {
                    let done = game.raise(&wanted);
                    done.map_err(|why| (ResultCode::Unavailable, why))?
                };
                // O que já era assim no mundo do host não é uma vitória de agora.
                let is_old =
                    |id: &u32| a.marks.iter().any(|m| m.old && m.key == progress::key(*id));
                let new = done.iter().filter(|(_, on)| *on).map(|(id, _)| *id);
                self.raised.extend(new.filter(|id| !is_old(id)));
                let later = (done.iter())
                    .filter(|(id, on)| *on && game.waits(*id))
                    .map(|(id, _)| string_value(&progress::key(*id)));
                let later = progress::list(later.collect());
                let mut data = self.progress.done(asked, done);
                data.insert("later".into(), later);
                return Ok(data);
            }
            Action::Reset(_) => self.reset_now(game),
            Action::Confirmed(word) => {
                if self.room.is_host() {
                    return Err(wrong("quem hospeda tem todos os inimigos"));
                }
                for id in self.veil.hear(word, now) {
                    game.veil(id, false);
                }
            }
            Action::Summon(s) => {
                me(all).ok_or_else(closed)?;
                let id = parse(&s.entity_id).ok_or_else(missing)?;
                // Escondido, ele não morreria; fora do mundo, não nasceria.
                if self.veil.call(id, now) {
                    game.veil(id, false);
                }
                let own = all.iter().find(|a| a.id == id);
                if let Some(own) = own.filter(|a| s.fell && a.foe && a.alive()) {
                    // Já caiu no jogo do amigo, e a morte vale para todos.
                    let what = format!("{id:#010x} já caiu no jogo de um amigo: cai aqui também");
                    self.pulse.note(vec![what]);
                    game.set_health(own.id, 0);
                    return Ok(Data::new());
                }
                if own.is_some_and(|a| a.waits && a.alive()) && self.wake.due(id, now) {
                    game.rouse(id);
                }
                let birth = s.birth.as_ref().and_then(Nest::read);
                let places = game.places();
                let fits = |b: &Nest| b.fits(&places, game.ground(), game.stands(id));
                // Quem já está no mundo não espera por lugar nenhum.
                let here = all.iter().any(|s| s.id == id);
                let done = if here || birth.as_ref().is_none_or(fits) {
                    let done = game.summon(id, birth.as_ref());
                    done.map_err(|why| (ResultCode::Unavailable, why))?
                } else {
                    Summoned::Later
                };
                let why = match done {
                    // Ainda vai nascer aqui: só então pode cair.
                    Summoned::Comes if s.fell && !here => Some("waiting"),
                    Summoned::Comes => None,
                    Summoned::Fallen => Some("refused"),
                    Summoned::Later => Some("waiting"),
                };
                let yes = || Value {
                    kind: Some(Kind::BoolValue(true)),
                };
                return Ok(why
                    .map(|why| (why.to_string(), yes()))
                    .into_iter()
                    .collect());
            }
            Action::Terms(t) => self.terms.set(t).map_err(wrong)?,
            // Quem responde é o `mb-shim`, antes de chegar aqui.
            Action::Invite(_) => return Err(wrong("este jogo não convida pela loja")),
            // Quem tem menu no jogo o atende antes de chegar aqui.
            Action::Menu(_) => return Err(wrong("este jogo não mostra a sala no menu")),
            Action::Respawn(r) => {
                self.fallen.others(&r.fallen);
                self.fallen.hold(game, r.hold);
                if r.release {
                    self.fallen.release(game, &r.place);
                }
            }
            Action::Experience(e) => {
                me(all).ok_or_else(closed)?;
                if !(e.amount.is_finite() && e.amount > 0.0) {
                    return Err(wrong("quantidade inválida"));
                }
                let enemy = match e.entity_id.as_str() {
                    "" => None,
                    id => Some(parse(id).ok_or_else(missing)?),
                };
                let amount = e.amount.min(f64::from(i32::MAX)) as i32;
                self.rewards.extend(self.bounty.pay(enemy, amount, now));
            }
            Action::LootTake(_) | Action::LootRemove(_) => {
                let why = "neste jogo cada um recebe o próprio saque";
                return Err((ResultCode::Unsupported, why.into()));
            }
            Action::Door(d) => {
                me(all).ok_or_else(closed)?;
                let id = parse(&d.entity_id).ok_or_else(missing)?;
                let done = game.switch(id, d.open);
                if !done.map_err(|why| (ResultCode::Unavailable, why))? {
                    let why = "neste jogo as portas vão pelo progresso dividido";
                    return Err((ResultCode::Unsupported, why.into()));
                }
                self.switches.asked(id, d.open, now);
                if !d.open {
                    self.comers.left(id, now);
                }
            }
        }
        Ok(Data::new())
    }

    fn puppet(&self, key: u32) -> Result<u32, Fault> {
        self.room.puppet(key).ok_or_else(missing)
    }

    fn life(
        &mut self,
        game: &mut impl Engine,
        l: &CoopLife,
        all: &[Someone],
        now: i64,
    ) -> Result<(), Fault> {
        self.mates.told(l);
        let id = match (l.key, l.entity_id.as_str()) {
            (0, "") => me(all).ok_or_else(closed)?.id,
            (0, id) => self.room.current(parse(id).ok_or_else(missing)?),
            (key, _) => self.puppet(key)?,
        };
        // Já estava morto quando os dois se encontraram: ninguém daqui o derrotou, e ele não vale nada.
        let lasting = self.room.lasting(id);
        if self.fresh.remove(&id) && l.dead {
            self.bounty.old(id, now);
            self.defeats.found_dead(lasting, now);
        }
        if !l.dead && l.health > 0.0 {
            self.defeats.lives(lasting);
        }
        let who = all.iter().find(|s| s.id == id);
        if ![l.damage, l.health, l.max_health]
            .iter()
            .all(|v| v.is_finite())
        {
            return Err(wrong("vida inválida"));
        }
        if l.damage <= 0.0 {
            self.veil.life(id, l.dead);
        }
        // Quem ainda não voltou à leitura recebe a vida quando voltar.
        let Some(who) = who else {
            self.room.is_puppet(id).then_some(()).ok_or_else(missing)?;
            if l.damage <= 0.0 {
                self.room.note_life(id, l.health, l.max_health, l.dead);
                self.lives.insert(id, l.clone());
            }
            return Ok(());
        };
        self.lives.remove(&id);
        if l.damage > 0.0 {
            let lost = l.damage.min(f64::from(who.health[0])).ceil() as i32;
            let taken = who.alive() && !self.room.is_friend(id);
            self.pulse.came(who, l.damage, taken, now);
            if taken {
                game.add_health(id, -lost);
                if let Some(by) = self.room.closest_friend(who, all) {
                    game.provoke(id, by);
                }
            }
            return Ok(());
        }
        let max = if l.max_health > 0.0 {
            l.max_health
        } else {
            who.health[1].into()
        };
        if self.room.is_friend(id) && !who.alive() {
            // Levantou, ou voltou da fogueira: um corpo novo.
            if !l.dead && l.health > 0.0 && !self.fallen.is_down(l.key) {
                game.remove(id);
            }
            return Ok(());
        }
        let right = self.room.impose(who, l.health, max, l.dead, now);
        self.pulse.answered(who, [l.health, max], right, now);
        if let Some(right) = right {
            if right <= 0 && who.foe && !self.defeats.fell(lasting) {
                game.uncounted(id);
            }
            game.set_health(id, right);
        }
        Ok(())
    }

    fn watch(&mut self, game: &mut impl Engine, on: bool, now: i64) -> Result<Data, Fault> {
        // Já ligado, o que mudou desde a última leitura ainda é novidade.
        if on {
            self.look(game, now)?;
        }
        self.progress.watching = on;
        let mut data = HashMap::from([
            ("marks".to_string(), {
                let mut all = self.progress.catalog();
                if let Some(Kind::ListValue(l)) = &mut all.kind {
                    l.values.extend(self.campaign.catalog());
                }
                all
            }),
            (
                "open".into(),
                Value {
                    kind: Some(Kind::BoolValue(true)),
                },
            ),
        ]);
        if let Some(saves) = game.saves() {
            data.insert("saves".into(), string_value(&saves));
            data.insert("save_files".into(), string_value(self.rules.saves));
        }
        Ok(data)
    }

    /// Lê o progresso. O que mudou desde a última leitura fica para o próximo passo contar.
    fn look(&mut self, game: &mut impl Engine, now: i64) -> Result<(), Fault> {
        let marks = game.marks().ok_or_else(closed)?;
        self.progress.learn(&marks, |id| game.act(id));
        let news = self.progress.read(marks, now);
        self.room.news.extend(news);
        game.lap("marcas: contas");
        let news = (self.campaign).read(game.lines(), self.progress.watching, now);
        self.room.news.extend(news);
        let late = self.campaign.overdue(now);
        if !late.is_empty() {
            let _ = game.write(&late);
        }
        game.lap("marcas: cenas");
        Ok(())
    }

    /// O corpo desta chave, nascido ou por nascer, não é mais dela.
    fn forget(&mut self, game: &mut impl Engine, key: u32) {
        self.plain.remove(&key);
        self.mates.leave(key);
        // O que o jogo já está criando nasce e some: ver `born`.
        let first = usize::from(self.making);
        let mut i = 0;
        self.births.retain_mut(|b| {
            i += 1;
            if b.spawn.key != key {
                return true;
            }
            if i > first {
                self.room.late.extend(b.request);
                return false;
            }
            self.room.late.extend(b.request.take());
            b.spawn.key = 0;
            true
        });
        match self.room.unfollow(key) {
            Some((id, Role::Friend | Role::Copy)) => game.remove(id),
            Some((id, Role::Bound)) => {
                self.lives.remove(&id);
                game.lead(id, Led::Back);
            }
            None => {}
        }
    }

    /// Fim da sala: tudo volta a ser do jogo.
    pub fn reset(&mut self, game: &mut impl Engine) {
        self.taped(
            game,
            &[],
            || serde_json::json!({ "o": "reset" }),
            |me, game| me.reset_now(game),
            |me, game| me.reset_now(game),
            |()| Vec::new(),
        );
    }

    fn reset_now(&mut self, game: &mut impl Engine) {
        self.fallen.hold(game, false);
        for id in self.veil.clear() {
            game.veil(id, false);
        }
        for key in self.births.iter().map(|b| b.spawn.key).collect::<Vec<_>>() {
            self.forget(game, key);
        }
        for id in self.room.moved() {
            game.lead(id, Led::Back);
        }
        let guarded = self.room.guarded();
        let made = self.room.clear();
        for id in &made {
            game.remove(*id);
        }
        for id in guarded.into_iter().filter(|id| !made.contains(id)) {
            _ = game.guard(id, false);
        }
        let (shut, waited) = self.loot.clear();
        for id in shut {
            _ = game.offer(id, true);
        }
        self.room.late.extend(waited);
        self.mates.clear();
        self.allies.clear();
        self.terms.clear();
        game.play_at(None);
        game.balance(1);
        self.lives.clear();
        self.switches.leave();
        self.comers.leave();
        self.progress.watching = false;
        self.hand = None;
        self.own.again();
        self.redo.clear();
        self.states = States::default();
        self.thrown = Thrown::default();
        self.hands = Hands::default();
        if !std::mem::take(&mut self.worn).is_empty() {
            game.wear("");
        }
    }

    pub fn incoming(&mut self, frame: &CoopPoseFrame, now: i64) {
        if let Some(tape) = &mut self.tape {
            tape.poses(frame, now);
        }
        self.room.incoming(frame, now);
    }

    /// A vida dos inimigos e a dificuldade, conforme a sala. Devolve quem está no mundo com a vida que ficou.
    fn agree<'a>(&mut self, game: &mut impl Engine, all: &'a [Someone]) -> Cow<'a, [Someone]> {
        let (room, open) = (&self.room, self.room.is_open());
        let spared = |id| room.is_friend(id) || room.is_ally(id);
        let (all, changed) = self.terms.step(game, all, open, spared);
        for r in &changed {
            self.room.resized(r);
        }
        all
    }

    /// As regras da luta que a sala escolheu. Sem sala, as do jogo.
    pub fn fight(&self) -> FightRules {
        self.terms.fight()
    }

    /// Quanto vale o dano que os inimigos dão a quem joga aqui, por categoria. Sem sala, o do jogo.
    pub fn harm(&self) -> ByRank {
        self.terms.harm()
    }

    /// Quanto da própria vida cada categoria tem agora, para o adaptador de [`Engine::grows`]. Sem sala, a do jogo.
    pub fn health(&self) -> ByRank {
        self.terms.health()
    }

    /// A sala acabou, mas há inimigos que ainda têm a vida que ela lhes deu: [`Coop::settle`] a devolve.
    pub fn owes(&self) -> bool {
        self.terms.owes()
    }

    /// Só isto, sem o resto de um passo.
    pub fn settle(&mut self, game: &mut impl Engine, all: &[Someone]) {
        self.taped(
            game,
            all,
            || serde_json::json!({ "o": "settle" }),
            |me, game| drop(me.agree(game, all)),
            |me, game| drop(me.agree(game, all)),
            |()| Vec::new(),
        );
    }

    /// Um passo, com quem está no mundo agora; vazio = no menu ou carregando. `place` = o mapa da pessoa.
    pub fn tick(&mut self, game: &mut impl Engine, all: &[Someone], place: &str, now: i64) -> Out {
        self.taped(
            game,
            all,
            || serde_json::json!({ "o": "tick", "t": now, "p": place }),
            |me, game| me.tick_now(game, all, place, now),
            |me, game| me.tick_now(game, all, place, now),
            tape::said,
        )
    }

    fn tick_now(&mut self, game: &mut impl Engine, all: &[Someone], place: &str, now: i64) -> Out {
        let mut out = Out::default();
        let refused = || {
            let why = "o pedido do corpo foi retirado";
            Err((ResultCode::Unavailable, why.to_string()))
        };
        let late = std::mem::take(&mut self.room.late);
        out.results
            .extend(late.into_iter().map(|id| answer(id, refused())));
        let done = self.loot.late(game, now);
        out.results
            .extend(done.into_iter().map(|(id, done)| answer(id, done)));
        let all = self.agree(game, all);
        let all = &*all;
        if self.room.is_open()
            && let Some(own) = self.terms.news(game)
        {
            let data = HashMap::from([("difficulty".to_string(), string_value(&own))]);
            out.events
                .push(event(self.rules.game, "coop.difficulty", None, None, data));
        }
        if self.room.is_open()
            && let Some(place) = game.apart()
        {
            let data = HashMap::from([("place".to_string(), string_value(&place))]);
            out.events
                .push(event(self.rules.game, "coop.apart", None, None, data));
        }
        self.born(game, all, now, &mut out);
        out.raised = std::mem::take(&mut self.raised);
        let alive = me(all).map(Someone::alive);
        let friends = || self.room.friends(all, now);
        let fell = self.fallen.tick(game, alive, friends, now);
        self.room.watched = self.fallen.watched();
        if self.fallen.brought_back(alive) {
            self.room.settle();
        }
        let Some(player) = me(all) else {
            self.progress.leave();
            self.campaign.leave();
            self.switches.leave();
            self.comers.leave();
            self.room.leave();
            return out;
        };
        out.rewards = std::mem::take(&mut self.rewards);
        out.rewards
            .extend(self.bounty.late(self.room.is_open(), now));
        if self.progress.watching && now - self.looked_ms >= MARKS_MS {
            self.looked_ms = now;
            game.lap("sala: regras");
            let _ = self.look(game, now);
        }
        let news = std::mem::take(&mut self.room.news);
        let named = self.rules.game;
        let told = |data| event(named, "coop.progress", Some(player.id), None, data);
        out.events.extend(news.into_iter().map(told));
        out.events
            .extend(fell.into_iter().map(|n| told_of(named, player.id, n)));
        if self.room.is_open() && now - self.turned_ms >= SWITCHES_MS {
            self.turned_ms = now;
            let mut news = self.switches.read(game.switches(), now);
            news.extend(self.comers.read(game.comers(), now));
            for (id, on) in news {
                let open = Value {
                    kind: Some(Kind::BoolValue(on)),
                };
                let data = HashMap::from([("open".to_string(), open)]);
                out.events
                    .push(event(named, "coop.door", Some(id), Some(player.id), data));
            }
        }
        self.room.see(all, place, now);
        self.room.near = game.worlds();
        for s in all.iter().filter(|s| s.foe && !self.room.is_friend(s.id)) {
            let ours = !self.room.is_puppet(s.id);
            let met = !ours && !self.fresh.contains(&s.id);
            let who = self.room.lasting(s.id);
            self.defeats.seen(who, s.alive(), ours, met, now);
        }
        let here = |id: &u32| all.iter().any(|s| s.id == *id);
        let back: Vec<u32> = self.lives.keys().copied().filter(here).collect();
        for id in back {
            if let Some(life) = self.lives.remove(&id) {
                _ = self.life(game, &life, all, now);
            }
        }
        for hit in self.room.hits(all, now, |id| game.striker(id)) {
            if hit.back > 0 {
                game.add_health(hit.id, hit.back);
            }
            if hit.amount > 0.0 {
                self.pulse.sent(hit.id, hit.amount, now);
                let data = HashMap::from([
                    (
                        "amount".to_string(),
                        Value {
                            kind: Some(Kind::DoubleValue(hit.amount)),
                        },
                    ),
                    // O jogo daqui já tirou a vida: valeu, de perto ou de longe.
                    ("cause".into(), string_value("hit")),
                ]);
                let who = self.room.first(hit.id);
                let by = hit.by.filter(|by| *by != 0);
                out.events
                    .push(event(named, "coop.hit", Some(who), by, data));
            }
        }
        if self.room.is_open() && game.shares_loot() {
            let doors = self.loot.doors(&self.room.divided(), all, now);
            for (ids, on) in [(doors.close, false), (doors.open, true)] {
                for id in ids {
                    if let Err(why) = game.offer(id, on) {
                        game.note(&format!("o saque de {id:#x}: {why}"));
                    }
                }
            }
            let tries = game.reaches().into_iter();
            let wanted = |palm| self.loot.at_hand(palm, player.at, all);
            if let Some(id) = tries.filter_map(wanted).next() {
                let (who, what) = (Some(player.id), Some(self.room.first(id)));
                let kind = "coop.loot_requested";
                (out.events).push(event(named, kind, who, what, Data::new()));
            }
        }
        self.pulse.watch(all, &self.room.copies(), now);
        for line in self.pulse.lines() {
            game.note(&line);
        }
        let again = self.room.is_open() && self.states.again(now);
        for (action, which) in self.room.did(player, again, now) {
            let data = HashMap::from([
                ("action".to_string(), string_value(action)),
                ("hand".into(), string_value(&which)),
            ]);
            out.events
                .push(event(named, "coop.action", Some(player.id), None, data));
        }
        // Lidos também com a sala fechada: abrir não conta os de antes.
        let throws = game.throws();
        if self.room.is_open() {
            let first = |id| self.room.first(id);
            let thrown = self.thrown.tell(throws, first).into_iter();
            let mut told: Vec<_> = thrown.map(|text| (thrown::THROWN, text)).collect();
            if self.hands.due(now) {
                let hands = self.hands.tell(&game.held(), now, first).into_iter();
                told.extend(hands.map(|text| (held::HELD, text)));
            }
            for (action, text) in told {
                let data = HashMap::from([
                    ("action".to_string(), string_value(action)),
                    ("hand".into(), string_value(&text)),
                ]);
                out.events
                    .push(event(named, "coop.action", Some(player.id), None, data));
            }
        }
        // Um jogo que não diz o que há na mão não conta nada.
        let held = self.hand.as_deref().unwrap_or_default();
        let again = again && self.hand.is_some();
        if self.room.is_open() && (again || held != player.hand) {
            let data = HashMap::from([
                ("main_hand".to_string(), string_value(&player.hand)),
                ("off_hand".into(), string_value("")),
            ]);
            self.hand = Some(player.hand.clone());
            out.events
                .push(event(named, "coop.equipment", Some(player.id), None, data));
        }
        let body = (self.room.is_open()).then(|| self.own.news(now, || game.body()));
        if let Some(body) = body.flatten() {
            let data = HashMap::from([("body".to_string(), string_value(&body))]);
            out.events
                .push(event(named, "coop.body", Some(player.id), None, data));
        }
        let gather = game
            .ground()
            .and_then(|ground| self.room.gather(all, now, ground));
        if let Some((at, yaw)) = gather {
            let why = self.room.why();
            game.note(&format!("a sala levou a pessoa a {at:.1?}: {why}"));
            game.place(player.id, at, yaw);
        }
        game.fetch(self.room.wants());
        if self.room.not_there() {
            game.say(NOT_THERE);
        }
        if self.room.strayed() {
            let host = self.room.host_key().and_then(|key| self.mates.name(key));
            game.say(&far_from(
                host.unwrap_or("quem hospeda"),
                game.call_button(),
            ));
        }
        // Quem leva é a sala: ela sabe se quem hospeda está em combate, ou se quer ser perguntado antes.
        let held = self.room.may_call() && game.calling();
        if self.room.called(held, now) {
            let asked = event(
                named,
                "coop.goto_requested",
                Some(player.id),
                None,
                Data::new(),
            );
            out.events.push(asked);
        }
        for (id, action, text) in self.allies.step(game, &mut self.room, now) {
            let data = HashMap::from([
                ("action".to_string(), string_value(action)),
                ("hand".into(), string_value(&text)),
            ]);
            let who = self.room.first(id);
            out.events
                .push(event(named, "coop.action", Some(who), None, data));
        }
        game.lap("sala: regras");
        let strays = self.hide(game, all, player.at, now);
        game.lap("esconder");
        for (id, fell) in strays {
            let birth = game.birth(id).map(|b| ("birth".to_string(), b.value()));
            let yes = Value {
                kind: Some(Kind::BoolValue(true)),
            };
            let fell = fell.then(|| ("fell".to_string(), yes));
            let data = birth.into_iter().chain(fell).collect();
            let (who, by) = (Some(id), Some(player.id));
            out.events.push(event(named, "coop.stray", who, by, data));
        }
        // Ligado ao de quem hospeda, que já saiu.
        let waits = |id| all.iter().any(|s| s.id == id && s.waits && s.alive());
        self.wake.keep(waits);
        for s in all.iter().filter(|s| s.waits && s.alive()) {
            if self.room.is_puppet(s.id) && self.wake.due(s.id, now) {
                game.rouse(s.id);
            }
        }
        let mut steps = Vec::new();
        if self.rules.guided && self.rules.mirrored {
            self.room.fighting(|id| game.fights(id));
            steps = self.room.follow_lent(all, now);
        }
        steps.extend((self.room).steps(all, now, self.rules, game.ground()));
        for (id, friend) in self.room.noticed(all, now) {
            game.provoke(id, friend);
        }
        for (id, step) in steps {
            match step {
                Step::Go(way) => game.steer(id, way),
                Step::Jump(at, yaw) => game.place(id, at, yaw),
                Step::Nudge(by, at, yaw) => game.nudge(id, by, at, yaw),
                Step::Be(pose) => game.guide(id, &pose),
                Step::Again => self.room.drop_body(id),
                Step::Blow(which) => game.blow(id, &which.to_string()),
                Step::Tempo(tempo) => game.tempo(id, tempo),
                Step::Blend(values) => game.blend(id, &values),
                Step::Led(led) => game.lead(id, led),
            }
        }
        for r in self.room.quality(now) {
            let number = |v: f64| Value {
                kind: Some(Kind::DoubleValue(v)),
            };
            let data = HashMap::from([
                ("key".to_string(), number(r.key.into())),
                ("apart_p95".into(), number(r.apart_p95.into())),
                ("jitter_ms".into(), number(r.jitter_ms.into())),
                ("jumps".into(), number(r.jumps.into())),
                ("why".into(), string_value(&r.why)),
            ]);
            out.events
                .push(event(named, "coop.quality", None, None, data));
        }
        for id in std::mem::take(&mut self.redo) {
            self.room.drop_body(id);
        }
        // Com o jogo já assentado, o amigo ganha de volta o corpo que é dele.
        for (key, (due, _)) in &mut self.plain {
            if now >= *due
                && let Some(id) = self.room.puppet(*key)
            {
                *due = i64::MAX;
                self.room.drop_body(id);
            }
        }
        // O corpo de quem morreu lá cai aqui também, e não nasce outro até ele voltar.
        for s in all.iter().filter(|s| s.alive() && !s.player) {
            let key = self.room.friend_key(s.id);
            if key.is_some_and(|key| self.fallen.is_down(key)) {
                game.fell(s.id);
            }
        }
        for (old, spawn) in self.room.lost(all, now) {
            if self.fallen.is_down(spawn.key) {
                continue;
            }
            if self.births.iter().all(|b| b.spawn.key != spawn.key) {
                // Pode só ter caído longe demais para ser lido.
                game.remove(old);
                self.births.push(Birth {
                    request: None,
                    spawn,
                    until: now + BIRTH_MS,
                    plain: false,
                });
            }
        }
        out.poses = self.room.outgoing(now);
        out
    }

    /// Só fica à vista quem existe no jogo de quem hospeda ([`veil`]). Devolve quem um gatilho daqui fez nascer e ele ainda não tem, e se já
    /// caiu aqui.
    fn hide(
        &mut self,
        game: &mut impl Engine,
        all: &[Someone],
        me: [f32; 3],
        now: i64,
    ) -> Vec<(u32, bool)> {
        if !self.veil.is_on() || self.room.is_host() {
            return Vec::new();
        }
        let locals = all.iter().filter(|s| s.foe).filter_map(|s| {
            Some(veil::Local {
                id: s.id,
                place: game.place_of(s.id)?,
                far_m: ((s.at[0] - me[0]).powi(2) + (s.at[2] - me[2]).powi(2)).sqrt(),
                health: s.health[0],
                alert: s.alert == Some(true),
                shared: self.room.is_puppet(s.id),
                waits: s.waits,
            })
        });
        let locals: Vec<_> = locals.collect();
        let places = game.places();
        let steps = {
            let game = &*game;
            let (spares, sees) = (|id| game.spares(id), |id| game.sees(id));
            self.veil.step(&locals, &places, spares, sees, now)
        };
        self.pulse.note(self.veil.notes());
        let mut strays = Vec::new();
        for step in steps {
            match step {
                veil::Step::Hide(id) => game.veil(id, true),
                veil::Step::Show(id) => game.veil(id, false),
                veil::Step::Retire(id) => {
                    if !game.retire(id) {
                        self.veil.stays(id, now);
                    }
                }
                veil::Step::Ask(id) => strays.push((id, false)),
                veil::Step::Fell(id) => strays.push((id, true)),
            }
        }
        strays
    }

    /// Um corpo por vez: o jogo só tem um lugar para o pedido.
    fn born(&mut self, game: &mut impl Engine, all: &[Someone], now: i64, out: &mut Out) {
        // Um corpo atrasado não pode passar pelo do próximo pedido: ou serve a quem o queria, ou sai do jogo.
        let mut come = None;
        if let Some((spawn, until)) = &self.owed {
            let same = |b: &&mut Birth| {
                let (a, b) = (&b.spawn, spawn);
                a.key == b.key
                    && a.base == b.base
                    && a.appearance == b.appearance
                    && a.body == b.body
            };
            if let Some(id) = game.made() {
                if let Some(birth) = self.births.first_mut().filter(same) {
                    birth.plain = false;
                    come = Some(id);
                } else {
                    game.remove(id);
                }
                self.owed = None;
            } else if now >= *until {
                self.owed = None;
            }
        }
        // Um mapa carregando não gasta o tempo dele: senão o amigo voltaria de cada carregamento com o corpo do costume.
        if me(all).is_none() {
            for b in self.births.iter_mut().filter(|b| b.request.is_none()) {
                b.until = now + BIRTH_MS;
            }
        }
        let Some(birth) = self.births.first() else {
            return;
        };
        let mut end = None;
        if come.is_some() {
            end = come.map(Ok);
        } else if self.owed.is_some() {
            if now >= birth.until {
                end = Some(Err((
                    ResultCode::Timeout,
                    "o jogo ainda está criando outro corpo".to_string(),
                )));
            }
        } else if self.making {
            if let Some(id) = game.made() {
                end = Some(Ok(id));
            } else if let Some(why) = game.unmade() {
                self.making = false;
                end = Some(Err((ResultCode::Unavailable, why)));
            } else if now >= birth.until {
                end = Some(Err((
                    ResultCode::Timeout,
                    "o jogo não criou o corpo a tempo".to_string(),
                )));
            }
        } else if me(all).is_some() {
            let p = birth.spawn.position.unwrap_or_default();
            let make = Make {
                record: birth.spawn.base.clone(),
                look: birth.spawn.appearance.clone(),
                body: if birth.plain {
                    String::new()
                } else {
                    birth.spawn.body.clone()
                },
                at: [p.x, p.y, p.z].map(|v| v as f32),
                yaw: birth.spawn.rotation.unwrap_or_default().yaw,
                name: birth.spawn.name.clone(),
                peer: if birth.spawn.base.is_empty() {
                    birth.spawn.key >> 24
                } else {
                    0
                },
            };
            match game.make(&make) {
                Ok(()) => self.making = true,
                // Acabando de carregar, ou criando outro: logo depois dá.
                Err(_) if now < birth.until - BIRTH_MS / 2 => {}
                Err(why) => end = Some(Err((ResultCode::Unavailable, why))),
            }
        } else if now >= birth.until {
            end = Some(Err(closed()));
        }
        // O corpo que a pessoa criou não saiu: melhor o de sempre do que ninguém.
        let late = end.is_none() && self.making && now >= birth.until - BIRTH_MS / 2;
        if !birth.spawn.body.is_empty() && !birth.plain && (late || matches!(end, Some(Err(_)))) {
            let birth = &mut self.births[0];
            birth.plain = true;
            birth.until = now + BIRTH_MS / 2;
            if std::mem::take(&mut self.making) {
                self.owed = Some((birth.spawn.clone(), now + OWED_FRIEND_MS));
            }
            return;
        }
        let Some(end) = end else { return };
        let birth = self.births.remove(0);
        if std::mem::take(&mut self.making) && end.is_err() {
            self.owed = Some((birth.spawn.clone(), now + OWED_MS));
        }
        if end.is_ok() && !birth.spawn.body.is_empty() {
            let key = birth.spawn.key;
            let tried = self.plain.remove(&key).map_or(0, |(_, tried)| tried);
            if birth.plain && tried < RETRIES {
                self.plain.insert(key, (now + RETRY_MS, tried + 1));
            }
        }
        let done = end.map(|id| {
            // Ninguém o quer mais.
            if birth.spawn.key == 0 {
                game.remove(id);
                return Data::new();
            }
            let role = if birth.spawn.base.is_empty() {
                game.befriend(id);
                Role::Friend
            } else {
                Role::Copy
            };
            if birth.request.is_some() {
                if role == Role::Friend && !birth.spawn.name.is_empty() {
                    game.say(&format!("{} está com você", birth.spawn.name));
                }
                let spawn = birth.spawn.clone();
                self.room.follow(birth.spawn.key, id, role, Some(spawn));
            } else if !self.room.replace(birth.spawn.key, id) {
                game.remove(id);
            } else if let Some(new) = self.room.changed(birth.spawn.key, &birth.spawn.body)
                && !game.dress(id, &new)
            {
                self.redo.push(id);
            }
            for (what, text) in self.states.born(birth.spawn.key, id) {
                match what {
                    What::Ask => game.ask(id, &text),
                    What::Scene => game.perform(id, &text),
                    What::Hand => game.equip(id, &text),
                }
            }
            HashMap::from([("entity_id".into(), string_value(&entity_id(id)))])
        });
        match birth.request {
            Some(request) => out.results.push(answer(request, done)),
            None if done.is_err() => self.room.wait(birth.spawn.key, now),
            None => {}
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Um jogo que recusa o corpo com rosto enquanto `busy`.
    #[derive(Default)]
    struct Game {
        busy: bool,
        /// Um mapa carregando: nem a pessoa está no mundo.
        loading: bool,
        /// Os pedidos aceitos, que ele entrega em ordem, por mais que demore.
        next: std::collections::VecDeque<String>,
        slow: bool,
        /// Quem está no mundo, e o corpo que tem.
        people: HashMap<u32, String>,
        count: u32,
        /// O lado do elevador 7, se este jogo tem um.
        lift: Option<bool>,
        /// O que se pediu a cada corpo.
        asked: Vec<(u32, String)>,
    }

    impl Engine for Game {
        fn make(&mut self, make: &Make) -> Result<(), String> {
            if self.busy && !make.body.is_empty() {
                return Err("carregando".into());
            }
            let what = if make.record.is_empty() {
                &make.body
            } else {
                &make.record
            };
            self.next.push_back(what.clone());
            Ok(())
        }
        fn made(&mut self) -> Option<u32> {
            let body = (!self.slow).then(|| self.next.pop_front())??;
            self.count += 1;
            self.people.insert(100 + self.count, body);
            Some(100 + self.count)
        }
        fn befriend(&mut self, _: u32) {}
        fn ask(&mut self, id: u32, what: &str) {
            self.asked.push((id, what.into()));
        }
        fn remove(&mut self, id: u32) {
            self.people.remove(&id);
        }
        fn place(&mut self, _: u32, _: [f32; 3], _: f32) {}
        fn strike(&mut self, _: u32) {}
        fn set_health(&mut self, _: u32, _: i32) {}
        fn add_health(&mut self, _: u32, _: i32) {}
        fn marks(&mut self) -> Option<Vec<Mark>> {
            None
        }
        fn raise(&mut self, _: &[u32]) -> Result<Vec<(u32, bool)>, String> {
            Ok(Vec::new())
        }
        fn saves(&self) -> Option<String> {
            None
        }
        fn switches(&mut self) -> Vec<(u32, bool)> {
            self.lift.map(|on| (7, on)).into_iter().collect()
        }
        fn switch(&mut self, id: u32, on: bool) -> Result<bool, String> {
            if id == 7 && self.lift.is_some() {
                self.lift = Some(on);
                return Ok(true);
            }
            Ok(false)
        }
        fn say(&mut self, _: &str) {}
    }

    struct Scene {
        coop: Coop,
        game: Game,
        now: i64,
        seq: u32,
    }

    impl Scene {
        fn ask(&mut self, action: Action) {
            let request = CoopRequest {
                action: Some(action),
                ..CoopRequest::default()
            };
            let all = self.all();
            let command = Command::default();
            let (coop, game) = (&mut self.coop, &mut self.game);
            coop.answer(game, &command, &request, &all, self.now);
        }

        fn all(&self) -> Vec<Someone> {
            let one = |id: u32| Someone {
                id,
                player: id == 1,
                health: [100, 100],
                ..Someone::default()
            };
            let made = self.game.people.keys().map(|id| one(*id));
            let all = std::iter::once(one(1)).chain(made);
            all.filter(|_| !self.game.loading).collect()
        }

        /// Um tempo de jogo, com o amigo sempre mandando onde está.
        fn run(&mut self, ms: i64) {
            let end = self.now + ms;
            while self.now < end {
                self.now += 30;
                self.seq += 1;
                let pose = mb_shim::v1::CoopPose {
                    key: 9,
                    x: 2.0,
                    ..Default::default()
                };
                let frame = CoopPoseFrame {
                    peer: 2,
                    seq: self.seq,
                    time_ms: self.seq * 30,
                    world: "aqui".into(),
                    poses: vec![pose],
                };
                self.coop.incoming(&frame, self.now);
                let all = self.all();
                self.coop.tick(&mut self.game, &all, "aqui", self.now);
            }
        }

        fn bodies(&self) -> Vec<&str> {
            self.game.people.values().map(String::as_str).collect()
        }
    }

    #[test]
    fn a_friend_gets_their_own_body_back_when_the_game_can_make_it() {
        let mut s = Scene {
            coop: Coop::new(Rules {
                game: "jogo",
                saves: "",
                unlisted: |_| false,
                guided: false,
                mirrored: false,
                around: 0.0,
                fastest: 0.0,
            }),
            game: Game::default(),
            now: 1_000,
            seq: 0,
        };
        s.ask(Action::Stream(mb_shim::v1::CoopStream {
            enabled: true,
            ..Default::default()
        }));
        s.ask(Action::PuppetSpawn(CoopPuppetSpawn {
            key: 9,
            body: "rosto".into(),
            ..CoopPuppetSpawn::default()
        }));
        s.run(500);
        assert_eq!(s.bodies(), ["rosto"]);

        // A pessoa morreu e voltou: o corpo sumiu, e o jogo ainda não aceita outro. Uma recusa curta nem se nota.
        s.game.people.clear();
        s.game.busy = true;
        s.run(GONE_MS + 1_000);
        assert!(s.bodies().is_empty());
        s.game.busy = false;
        s.run(500);
        assert_eq!(s.bodies(), ["rosto"]);

        // Uma recusa longa: o corpo do costume serve, até dar para fazer o dele.
        s.game.people.clear();
        s.game.busy = true;
        s.run(GONE_MS + BIRTH_MS);
        assert_eq!(s.bodies(), [""]);
        s.game.busy = false;
        s.run(RETRY_MS + 1_000);
        assert_eq!(s.bodies(), ["rosto"]);
        s.run(3 * RETRY_MS);
        assert_eq!((s.bodies(), s.game.count), (vec!["rosto"], 4));

        // Um mapa que demora a carregar, com o corpo já pedido: ele volta com o dele.
        s.game.people.clear();
        s.game.busy = true;
        s.run(GONE_MS + 300);
        s.game.loading = true;
        s.run(3 * BIRTH_MS);
        s.game.loading = false;
        s.run(300);
        s.game.busy = false;
        s.run(500);
        assert_eq!(s.bodies(), ["rosto"]);

        // Quem sai da sala não vê mais ninguém na lista: ao voltar, o mesmo amigo não aparece duas vezes.
        assert_eq!(s.coop.mates().len(), 1);
        let body = s.coop.mates_bodies();
        assert!(body.len() == 1 && body[0].is_some_and(|id| s.coop.is_friend(id)));
        s.coop.reset(&mut s.game);
        assert!(s.coop.mates().is_empty() && s.bodies().is_empty());
    }

    const GONE_MS: i64 = 2_000;

    fn open() -> Scene {
        let rules = Rules {
            game: "teste",
            saves: "*",
            unlisted: |_| false,
            guided: false,
            mirrored: false,
            around: 0.0,
            fastest: 0.0,
        };
        let mut s = Scene {
            coop: Coop::new(rules),
            game: Game::default(),
            now: 0,
            seq: 0,
        };
        s.ask(Action::Stream(mb_shim::v1::CoopStream {
            enabled: true,
            ..Default::default()
        }));
        s
    }

    fn foe(key: u32, kind: &str) -> Action {
        Action::PuppetSpawn(CoopPuppetSpawn {
            key,
            base: kind.into(),
            ..CoopPuppetSpawn::default()
        })
    }

    #[test]
    fn a_friend_moves_the_lift_here_and_only_who_moved_it_tells() {
        let door = |id: &str, open| {
            Action::Door(mb_shim::v1::CoopDoor {
                entity_id: id.into(),
                open,
            })
        };
        let told = |s: &mut Scene| {
            s.now += SWITCHES_MS;
            let all = s.all();
            let out = s.coop.tick(&mut s.game, &all, "aqui", s.now);
            (out.events.iter())
                .filter(|e| e.r#type == "coop.door")
                .count()
        };
        let mut s = open();
        s.game.lift = Some(false);
        assert_eq!(told(&mut s), 0);
        s.game.lift = Some(true);
        assert_eq!((told(&mut s), told(&mut s)), (1, 0));
        s.ask(door(&entity_id(7), false));
        assert_eq!(s.game.lift, Some(false));
        assert_eq!(told(&mut s), 0, "foi o amigo");
        s.ask(door(&entity_id(8), true));
        assert_eq!(s.game.lift, Some(false), "não é daqui");
    }

    #[test]
    fn a_body_that_comes_too_late_is_never_taken_for_the_next_one() {
        let mut s = open();
        s.game.slow = true;
        s.ask(foe(10, "lento"));
        s.run(BIRTH_MS + 500);
        s.ask(foe(11, "outro"));
        s.run(300);
        s.game.slow = false;
        s.run(500);
        assert_eq!(s.bodies(), ["outro"], "o atrasado sai do jogo");
        let id = s.coop.room.puppet(11).expect("ligado");
        assert_eq!(s.game.people[&id], "outro");
        assert_eq!(s.coop.room.puppet(10), None);
    }

    #[test]
    fn a_body_that_comes_too_late_still_serves_who_asks_for_it_again() {
        let mut s = open();
        s.game.slow = true;
        s.ask(foe(10, "lento"));
        s.run(BIRTH_MS + 500);
        s.ask(foe(10, "lento"));
        s.run(300);
        s.game.slow = false;
        s.run(500);
        assert_eq!((s.bodies(), s.game.count), (vec!["lento"], 1));
        assert!(s.coop.room.puppet(10).is_some());
    }

    #[test]
    fn what_a_friend_asks_while_the_body_is_born_is_not_lost() {
        let mut s = open();
        s.game.slow = true;
        s.ask(foe(10, "lento"));
        s.run(300);
        // O corpo ainda não existe, e quem está parado não repete o que disse.
        let early = Action::PuppetAction(mb_shim::v1::CoopPuppetAction {
            key: 10,
            action: ASK.into(),
            hand: "a:40200".into(),
        });
        s.ask(early);
        assert!(s.game.asked.is_empty());
        s.game.slow = false;
        s.run(500);
        let id = s.coop.room.puppet(10).expect("nasceu");
        assert_eq!(s.game.asked, [(id, "a:40200".to_string())]);
    }

    #[test]
    fn a_friends_own_body_is_kept_if_it_comes_just_after_giving_up() {
        let mut s = open();
        s.game.slow = true;
        s.ask(Action::PuppetSpawn(CoopPuppetSpawn {
            key: 9,
            body: "rosto".into(),
            ..CoopPuppetSpawn::default()
        }));
        s.run(BIRTH_MS / 2 + 300);
        s.game.slow = false;
        s.run(1_000);
        assert_eq!((s.bodies(), s.game.count), (vec!["rosto"], 1));
    }

    #[test]
    fn a_body_that_never_comes_does_not_hold_the_others_forever() {
        let mut s = open();
        s.game.slow = true;
        s.ask(foe(10, "perdido"));
        s.run(BIRTH_MS + 100);
        s.game.next.clear();
        s.game.slow = false;
        s.ask(foe(11, "outro"));
        s.run(1_000);
        assert!(s.bodies().is_empty(), "ainda pode chegar");
        s.run(OWED_MS);
        s.ask(foe(11, "outro"));
        s.run(500);
        assert_eq!(s.bodies(), ["outro"]);
    }
}
