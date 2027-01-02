//! # mb-vr-hands
//!
//! O que as mãos do jogador fazem no VR: sacar, golpear, lançar, bloquear, dirigir; e como os dedos ficam. Só contas, sem
//! nada de jogo nem de Windows: quem sabe apertar botões e chamar o jogo é o adapter.
//!
//! ```text
//!  mãos e botões + Around ─► [moves] ─► Out { gestos, estados } ─► tabela do adapter ─► jogo
//! ```
//!
//! | Módulo | O que é |
//! | --- | --- |
//! | [`body`] | os lugares do corpo, com os números do `mb-vr-rules` |
//! | [`belt`] | as armas das duas mãos no corpo, pegar e guardar, e o frasco levado à boca |
//! | [`holster`] | que arma fica em que lugar do corpo |
//! | [`fingers`] | botões e toques → quanto cada dedo fecha |
//! | [`pad`] | controles do headset → controle comum; volante; giro em passos |
//! | [`limb`] | o braço do personagem até a mão da pessoa, com o cotovelo sempre dobrado |
//! | [`inside`] | o corpo de outra pessoa em cima dos olhos de quem joga |
//! | [`skeleton`] | os ossos do personagem, achados pelos nomes |
//! | [`arm`] | a mão da arma e a mão livre vão até os controles; o modo canhoto |
//! | [`friend`] | o corpo de um amigo do co-op: as mãos e a mira dele por cima da animação |
//! | [`hand`] | a mão desenhada: cada dedo, e a ponta do indicador |
//! | [`torso`] | o tronco fora do rosto, agachar e virar o corpo |
//! | [`gait`] | o quadril embaixo da cabeça e os pés fincados no chão |
//! | [`seat`] | quem é levado por um veículo continua nos olhos do personagem |
//! | [`person`] | o corpo da pessoa, visto pelo headset ou por rastreadores, no do personagem |
//! | [`aim`] | o tiro sai pela mão |
//! | [`ready`] | a arma pronta quando a pessoa quer atirar |
//! | [`reload`] | a recarga por partes, em cada tipo de arma, e o que falta em cada uma |
//! | [`melee`] | golpes de arma branca pelo movimento, leves, pesados e estocadas; defender e aparar com o escudo |
//! | [`bow`] | o arco com as duas mãos: pegar a corda, puxar, soltar, e para onde a flecha vai |
//! | [`deflect`] | aparar um golpe com a faca, e a cravada |
//! | [`flip`] | o gatilho da mão da faca vira a lâmina: a pegada invertida |
//! | [`slash`] | o golpe da lâmina que o jogo só conta depois de a mão passar |
//! | [`touch`] | tocar uma tela do mundo com o dedo |
//! | [`pointer`] | o laser dos menus como o ponteiro do jogo, junto com o analógico |
//! | [`reach`] | que coisa a mão quer; responder um diálogo apontando |
//! | [`threat`] | ameaçar com a arma |
//! | [`stance`] | a postura de mãos vazias, que vale também com arma |
//! | [`walk`] | andar para onde a cabeça ou a mão aponta |
//! | [`moves`] | os movimentos de [`Gesture`], e os estados que duram enquanto a mão está ali |

pub mod aim;
pub mod arm;
pub mod belt;
pub mod body;
pub mod bow;
pub mod deflect;
pub mod feel;
pub mod fingers;
pub mod flip;
pub mod friend;
pub mod gadget;
pub mod gait;
pub mod hand;
pub mod hold;
pub mod holster;
pub mod inside;
pub mod limb;
pub mod melee;
pub mod mirror;
pub mod mount;
pub mod moves;
pub mod pad;
pub mod person;
pub mod pointer;
pub mod puppet;
pub mod rack;
pub mod reach;
pub mod ready;
pub mod reload;
pub mod seat;
pub mod seized;
pub mod sent;
pub mod shown;
pub mod signs;
pub mod skeleton;
pub mod slash;
pub mod stance;
pub mod stroll;
pub mod threat;
pub mod throw;
pub mod torso;
pub mod touch;
pub mod walk;

/// O que o jogador tem na mão.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Item {
    /// Não deu para saber: só valem os movimentos que não dependem disso.
    #[default]
    Unknown,
    Empty,
    Gun,
    Blade,
    /// Luta com os próprios braços: punhos, garras, implantes.
    Arms,
}

/// Onde o jogador está.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Spot {
    #[default]
    Unknown,
    OnFoot,
    /// A pé, com as duas mãos ocupadas pelo jogo.
    Carrying,
    /// Num veículo, sem dirigir: passageiro, torre, entrando ou saindo.
    Riding,
    Driving,
    /// Dirigindo, com a arma pronta.
    DriverCombat,
    Menu,
}

impl Spot {
    /// Na ordem dos números.
    pub const ALL: [Self; 7] = [
        Self::Unknown,
        Self::OnFoot,
        Self::Carrying,
        Self::Riding,
        Self::Driving,
        Self::DriverCombat,
        Self::Menu,
    ];

    pub fn at_the_wheel(self) -> bool {
        matches!(self, Self::Driving | Self::DriverCombat)
    }

    /// O jogador comanda o personagem? `following` = a câmera dele segue a cabeça; `seen` = o headset está na imagem.
    ///
    /// Num veículo a câmera é do jogo, mas quem joga é o usuário: sem isto o lateral viraria RB, que segurado abre o rádio.
    pub fn playing(self, following: bool, seen: bool) -> bool {
        self != Self::Menu && (following || self.in_vehicle() && seen)
    }

    pub fn in_vehicle(self) -> bool {
        self == Self::Riding || self.at_the_wheel()
    }

    /// As regras dos projetos valem? É o [`mb_vr_rules::Frame::playing`].
    pub fn rules_apply(self) -> bool {
        self == Self::OnFoot
    }
}

/// Um movimento que sai uma vez. Os nomes são os que os projetos usam em `VrRule.gesture`.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Gesture {
    Draw,
    Holster,
    /// Pegou no peito e lançou.
    Throw,
    /// Pegou no peito e levou ao pescoço.
    Heal,
    Reload,
    Swing,
    /// Golpe curto com a arma de fogo.
    Bash,
    /// Combinações de punho fechado, na mão da arma e na outra.
    FistMain,
    FistOther,
    Drop,
}

impl Gesture {
    pub const ALL: [Self; 10] = [
        Self::Draw,
        Self::Holster,
        Self::Throw,
        Self::Heal,
        Self::Reload,
        Self::Swing,
        Self::Bash,
        Self::FistMain,
        Self::FistOther,
        Self::Drop,
    ];

    pub fn name(self) -> &'static str {
        match self {
            Self::Draw => "draw",
            Self::Holster => "holster",
            Self::Throw => "throw",
            Self::Heal => "heal",
            Self::Reload => "reload",
            Self::Swing => "swing",
            Self::Bash => "bash",
            Self::FistMain => "fist",
            Self::FistOther => "other_fist",
            Self::Drop => "drop",
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_vr_rules::{Action, Catalog, NONE, PROTECTED, RuleSpec, Rules};

    /// Como o adapter dá uma ação a cada gesto: o `match` não deixa esquecer nenhum.
    fn usual(g: Gesture) -> &'static str {
        match g {
            Gesture::Draw => "weapon.draw",
            Gesture::Holster => "weapon.holster",
            Gesture::Throw => "grenade.throw",
            Gesture::Heal => "heal",
            Gesture::Reload => "weapon.reload",
            Gesture::Swing => "melee.attack",
            Gesture::Bash => "melee.quick",
            Gesture::FistMain => "arms.toggle",
            Gesture::FistOther => "launcher.toggle",
            Gesture::Drop => "weapon.drop",
        }
    }

    #[test]
    fn a_project_can_turn_off_every_gesture_and_none_traps_the_player() {
        let gestures = Gesture::ALL.map(|g| (g.name().to_string(), usual(g).to_string()));
        let catalog = Catalog {
            gestures: gestures.to_vec(),
            ..Catalog::default()
        };
        let off = Gesture::ALL.map(|g| {
            let spec = RuleSpec {
                gesture: g.name().into(),
                action: NONE.into(),
                ..RuleSpec::default()
            };
            (1, spec)
        });
        let rules = Rules::build(&catalog, &off).expect("todas valem");
        for (i, g) in Gesture::ALL.into_iter().enumerate() {
            assert!(!PROTECTED.contains(&usual(g)));
            assert_eq!(
                rules.gesture(i).map(|r| rules.rule(r).action),
                Some(Action::Nothing)
            );
        }
    }

    #[test]
    fn rules_only_apply_on_foot() {
        for spot in [
            Spot::Unknown,
            Spot::Carrying,
            Spot::Riding,
            Spot::Driving,
            Spot::DriverCombat,
            Spot::Menu,
        ] {
            assert!(!spot.rules_apply(), "{spot:?}");
        }
        assert!(Spot::OnFoot.rules_apply());
    }
}
