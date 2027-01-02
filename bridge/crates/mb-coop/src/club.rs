//! O co-op dentro da sessão ([`mb_shim::session`]): guarda a sala entre um quadro e outro e entrega cada coisa na hora em que a sessão a
//! pede. O jogo só diz quem está no mundo e como mexer nele ([`Engine`]).

use std::time::Instant;

use mb_shim::session::Fault;
use mb_shim::v1::{
    Command, CommandResult, CoopPoseFrame, CoopRequest, Event, ResultCode, command_result::Payload,
};

use crate::{Coop, Engine, Mate, Rules, Someone};

pub struct Club {
    coop: Coop,
    since: Instant,
    events: Vec<Event>,
    poses: Option<CoopPoseFrame>,
}

fn done(result: CommandResult) -> Result<Option<Payload>, Fault> {
    if result.code == ResultCode::Ok as i32 {
        Ok(result.payload)
    } else {
        let code = ResultCode::try_from(result.code).unwrap_or(ResultCode::Error);
        Err((code, result.message))
    }
}

impl Club {
    pub fn new(rules: Rules) -> Self {
        Self {
            coop: Coop::new(rules),
            since: Instant::now(),
            events: Vec::new(),
            poses: None,
        }
    }

    /// Ver [`Coop::record`].
    pub fn record(&mut self, tape: crate::tape::Tape) {
        self.coop.record(tape);
    }

    pub fn is_open(&self) -> bool {
        self.coop.is_open()
    }

    /// É esta pessoa quem hospeda?
    pub fn is_host(&self) -> bool {
        self.coop.is_host()
    }

    /// Onde este amigo está no jogo dele, mesmo que o corpo daqui tenha ficado para trás.
    pub fn whereabouts(&self, id: u32) -> Option<[f32; 3]> {
        self.coop.whereabouts(id)
    }

    /// Onde está o amigo que a pessoa caída assiste ([`Coop::beside`]).
    pub fn beside(&self) -> Option<[f32; 3]> {
        self.coop.beside()
    }

    /// Os amigos com corpo aqui, para o HUD.
    pub fn mates(&self) -> Vec<Mate> {
        self.coop.mates()
    }

    fn now(&self) -> i64 {
        self.since.elapsed().as_millis() as i64
    }

    /// `None` = a resposta sai depois, com [`Club::step`].
    pub fn answer(
        &mut self,
        game: &mut impl Engine,
        command: &Command,
        request: &CoopRequest,
        all: &[Someone],
    ) -> Option<Result<Option<Payload>, Fault>> {
        let now = self.now();
        (self.coop.answer(game, command, request, all, now)).map(done)
    }

    /// As regras da luta que a sala escolheu, e quanto vale o dano de cada categoria.
    pub fn fight(&self) -> crate::FightRules {
        self.coop.fight()
    }

    pub fn harm(&self) -> crate::ByRank {
        self.coop.harm()
    }

    /// Com a sala fechada: há inimigos com a vida que ela lhes deu? Então [`Club::settle`] é chamada até não haver.
    pub fn owes(&self) -> bool {
        self.coop.owes()
    }

    pub fn settle(&mut self, game: &mut impl Engine, all: &[Someone]) {
        self.coop.settle(game, all);
    }

    /// Um quadro, com quem está no mundo e o mapa da pessoa. Devolve as respostas que faltavam.
    pub fn step(
        &mut self,
        game: &mut impl Engine,
        all: &[Someone],
        place: &str,
    ) -> Vec<(u64, Result<Option<Payload>, Fault>)> {
        let now = self.now();
        let out = self.coop.tick(game, all, place, now);
        self.events.extend(out.events);
        if out.poses.is_some() {
            self.poses = out.poses;
        }
        let late = out.results.into_iter();
        late.map(|r| (r.request_id, done(r))).collect()
    }

    pub fn news(&mut self) -> Vec<Event> {
        std::mem::take(&mut self.events)
    }

    /// As poses dos amigos chegaram; saem as daqui, se for a hora.
    pub fn poses(&mut self, arrived: &[CoopPoseFrame]) -> Option<CoopPoseFrame> {
        let now = self.now();
        for frame in arrived {
            self.coop.incoming(frame, now);
        }
        self.poses.take()
    }

    /// A conexão caiu, ou a partida fechou.
    pub fn close(&mut self, game: &mut impl Engine) {
        self.coop.reset(game);
    }
}
