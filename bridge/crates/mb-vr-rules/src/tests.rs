use mb_gesture::Pose;

use super::*;

const EYES: [f32; 3] = [1.0, 1.7, 2.0];

fn catalog() -> Catalog {
    Catalog {
        actions: vec!["weapon.draw".into(), "jump".into(), "scan".into()],
        gestures: vec![
            ("draw".into(), "weapon.draw".into()),
            ("scan".into(), "scan".into()),
        ],
    }
}

fn at(place: &str, name: &str) -> RuleSpec {
    RuleSpec {
        name: name.into(),
        place: place.into(),
        ..RuleSpec::default()
    }
}

fn change(gesture: &str, action: &str) -> RuleSpec {
    RuleSpec {
        gesture: gesture.into(),
        action: action.into(),
        ..RuleSpec::default()
    }
}

fn build(rules: &[(u32, RuleSpec)]) -> Rules {
    Rules::build(&catalog(), rules).expect("tabela boa")
}

fn error(rule: RuleSpec) -> String {
    Rules::build(&catalog(), &[(1, rule)]).expect_err("devia recusar")
}

/// Uma pessoa parada, a 100 quadros por segundo.
struct Person {
    rules: Rules,
    reader: Reader,
    frame: Frame,
    fit: Fit,
    fired: Vec<(String, Hand)>,
}

use mb_gesture::Hand::{self, Left, Right};

impl Person {
    fn new(rules: Rules) -> Self {
        let head = Pose {
            position: EYES,
            rotation: [0.0, 0.0, 0.0, 1.0],
        };
        let mut p = Person {
            rules,
            reader: Reader::new(),
            frame: Frame {
                head: Some(head),
                playing: true,
                ..Frame::default()
            },
            fit: Fit::default(),
            fired: Vec::new(),
        };
        p.hand(Left, [-0.3, -0.9, 0.3]);
        p.hand(Right, [0.3, -0.9, 0.3]);
        p.run(0.05);
        p
    }

    /// Direita, cima e frente a partir dos olhos.
    fn hand(&mut self, h: Hand, [x, y, z]: [f32; 3]) {
        self.frame.hands[usize::from(h == Right)].pose = Some(Pose {
            position: [EYES[0] + x, EYES[1] + y, EYES[2] - z],
            rotation: [0.0, 0.0, 0.0, 1.0],
        });
    }

    fn press(&mut self, h: Hand, b: Button, how: f32) {
        self.frame.hands[usize::from(h == Right)].buttons[b as usize] = how;
    }

    fn run(&mut self, seconds: f64) -> Out {
        let mut out = Out::default();
        for _ in 0..(seconds * 100.0).round() as usize {
            self.frame.time_s += 0.01;
            let (rules, fired) = (&self.rules, &mut self.fired);
            out = self.reader.step(rules, &self.frame, &self.fit, |f| {
                fired.push((rules.rule(f.rule).name.clone(), f.hand));
            });
        }
        out
    }

    fn take(&mut self) -> Vec<String> {
        std::mem::take(&mut self.fired)
            .into_iter()
            .map(|(name, _)| name)
            .collect()
    }
}

const BACK: [f32; 3] = [0.0, -0.5, -0.2];
const HIP: [f32; 3] = [0.22, -0.66, 0.0];

#[test]
fn a_press_at_the_back_comes_out_once_and_takes_the_button() {
    let mut p = Person::new(build(&[(1, at("back", "chamar"))]));
    p.hand(Right, BACK);
    let out = p.run(0.01);
    assert!(out.entered[1] && out.inside[1] && !out.inside[0]);
    assert!(!p.run(0.01).entered[1], "avisa uma vez");
    p.press(Right, Button::Trigger, 1.0);
    assert_eq!(p.run(0.1).taken, [0, 0], "outro botão");
    p.press(Right, Button::Grip, 1.0);
    assert_eq!(p.run(0.5).taken, [0, Button::Grip.bit()]);
    p.hand(Right, [0.3, -0.3, 0.5]);
    assert_eq!(p.run(0.1).taken[1], Button::Grip.bit(), "pega até soltar");
    p.press(Right, Button::Grip, 0.0);
    p.run(0.02);
    assert_eq!(p.run(0.1).taken, [0, 0]);
    assert_eq!(p.fired, [("chamar".to_string(), Right)]);
}

#[test]
fn a_button_pressed_outside_or_before_the_table_does_nothing() {
    let mut p = Person::new(build(&[(1, at("back", "chamar"))]));
    p.press(Right, Button::Grip, 1.0);
    p.run(0.1);
    p.hand(Right, BACK);
    p.run(0.3);
    p.rules = build(&[(1, at("back", "outra"))]);
    p.run(0.3);
    // Uma pausa do jogo também não vira aperto.
    p.frame.time_s += 5.0;
    p.run(0.1);
    assert!(p.take().is_empty());
    p.press(Right, Button::Grip, 0.0);
    p.run(0.1);
    p.press(Right, Button::Grip, 1.0);
    p.run(0.1);
    assert_eq!(p.take(), ["outra"]);
}

#[test]
fn hold_release_and_move_share_one_place() {
    let rule = |name: &str, when| RuleSpec {
        when,
        ..at("chest", name)
    };
    let mut p = Person::new(build(&[
        (1, rule("toque", When::Release)),
        (
            1,
            RuleSpec {
                hold_ms: 400,
                ..rule("segurou", When::Hold)
            },
        ),
        (
            1,
            RuleSpec {
                distance: 0.25,
                ..rule("puxou", When::Move)
            },
        ),
    ]));
    let chest = [0.13, -0.36, 0.10];
    let tap = |p: &mut Person, hold: f64, to: [f32; 3]| {
        p.hand(Left, chest);
        p.press(Left, Button::Grip, 1.0);
        p.run(hold);
        p.hand(Left, to);
        p.run(0.1);
        p.press(Left, Button::Grip, 0.0);
        p.run(0.1);
        p.take()
    };
    assert_eq!(tap(&mut p, 0.1, chest), ["toque"]);
    assert_eq!(
        tap(&mut p, 0.6, chest),
        ["segurou"],
        "não é também um toque"
    );
    assert_eq!(tap(&mut p, 0.1, [0.13, -0.36, 0.5]), ["puxou"]);
    // Saiu sem chegar longe: desistiu.
    assert!(tap(&mut p, 0.1, [0.13, -0.36, 0.30]).is_empty());
}

#[test]
fn the_hand_that_goes_out_of_sight_at_the_back_still_counts() {
    let mut p = Person::new(build(&[(1, at("back", "chamar"))]));
    p.hand(Right, BACK);
    p.run(0.05);
    p.frame.hands[1].pose = None;
    p.run(0.5);
    p.press(Right, Button::Grip, 1.0);
    p.run(0.05);
    assert_eq!(p.take(), ["chamar"]);
    p.press(Right, Button::Grip, 0.0);
    p.run(1.0);
    p.press(Right, Button::Grip, 1.0);
    p.run(0.05);
    assert!(p.take().is_empty(), "sumida há muito tempo");
}

#[test]
fn hands_mirror_for_the_left_handed() {
    let main = RuleSpec {
        hand: RuleHand::Main,
        ..at("hip", "sacar")
    };
    let mut p = Person::new(build(&[(1, main)]));
    p.fit.left_handed = true;
    p.hand(Left, [-HIP[0], HIP[1], HIP[2]]);
    p.hand(Right, HIP);
    p.press(Left, Button::Grip, 1.0);
    p.press(Right, Button::Grip, 1.0);
    p.run(0.05);
    assert_eq!(p.fired, [("sacar".to_string(), Left)]);
}

#[test]
fn places_follow_the_body_the_head_or_the_other_hand() {
    let own = |name: &str, anchor, at| RuleSpec {
        name: name.into(),
        anchor,
        at: Some(at),
        ..RuleSpec::default()
    };
    let mut p = Person::new(build(&[
        (1, own("testa", Anchor::Head, [0.0, 0.05, 0.15])),
        (1, own("relogio", Anchor::OtherHand, [0.0, 0.0, 0.0])),
    ]));
    let tap = |p: &mut Person| {
        p.press(Right, Button::Grip, 1.0);
        p.run(0.05);
        p.press(Right, Button::Grip, 0.0);
        p.run(0.05);
        p.take()
    };
    p.hand(Right, [-0.3, -0.85, 0.3]);
    assert_eq!(tap(&mut p), ["relogio"]);
    // Olhando para a esquerda, a frente da testa fica à esquerda.
    let half = std::f32::consts::FRAC_PI_4;
    p.frame.head = Some(Pose {
        position: EYES,
        rotation: [0.0, half.sin(), 0.0, half.cos()],
    });
    p.hand(Right, [-0.15, 0.05, 0.0]);
    p.run(0.05);
    assert_eq!(tap(&mut p), ["testa"]);
}

#[test]
fn glancing_aside_does_not_move_the_hip() {
    let mut p = Person::new(build(&[(1, at("hip", "sacar"))]));
    let half: f32 = 0.25;
    p.frame.head = Some(Pose {
        position: EYES,
        rotation: [0.0, half.sin(), 0.0, half.cos()],
    });
    p.hand(Right, HIP);
    p.press(Right, Button::Grip, 1.0);
    p.run(0.05);
    assert_eq!(p.take(), ["sacar"]);
}

#[test]
fn between_projects_priority_wins_then_who_came_first() {
    let press = |rules| {
        let mut p = Person::new(rules);
        p.hand(Right, BACK);
        p.press(Right, Button::Grip, 1.0);
        p.run(0.05);
        p.take()
    };
    let rules = build(&[(1, at("back", "a")), (2, at("back", "b"))]);
    assert_eq!((rules.blocked_by(0), rules.blocked_by(1)), (None, Some(0)));
    assert_eq!(press(rules), ["a"]);
    let b = RuleSpec {
        priority: 5,
        ..at("back", "b")
    };
    let rules = build(&[(1, at("back", "a")), (2, b)]);
    assert_eq!((rules.blocked_by(0), rules.blocked_by(1)), (Some(1), None));
    assert_eq!(press(rules), ["b"]);
    // Só se cruzam: ninguém fica bloqueado, e o aperto é de um só.
    let near = RuleSpec {
        name: "perto".into(),
        at: Some([0.05, -0.5, -0.2]),
        ..RuleSpec::default()
    };
    let rules = build(&[(1, near), (2, at("back", "b"))]);
    assert_eq!(rules.blocked_by(1), None);
    assert_eq!(press(rules), ["perto"]);
}

#[test]
fn default_gestures_change_action_or_turn_off() {
    let rules = build(&[
        (1, change("draw", NONE)),
        (2, change("draw", "jump")),
        (2, change("scan", "")),
    ]);
    let draw = rules.gesture(0).expect("mudou");
    assert_eq!(rules.rule(draw).action, Action::Nothing);
    assert_eq!(rules.blocked_by(1), Some(0));
    let scan = rules.rule(rules.gesture(1).expect("mudou"));
    assert_eq!(
        (scan.action, scan.owner, scan.name.as_str()),
        (Action::Project, 2, "scan")
    );
    assert_eq!(
        build(&[(2, change("draw", "jump"))]).rule(0).action,
        Action::Game(1)
    );
    assert_eq!(
        Rules::default().gesture(0),
        None,
        "sem regra, vale o padrão"
    );
}

#[test]
fn a_place_can_just_swallow_the_button() {
    let mut p = Person::new(build(&[(
        1,
        RuleSpec {
            action: NONE.into(),
            ..at("hip", "quieto")
        },
    )]));
    p.hand(Right, HIP);
    p.press(Right, Button::Grip, 1.0);
    assert_eq!(p.run(0.05).taken[1], Button::Grip.bit());
    assert!(p.take().is_empty());
}

#[test]
fn a_bad_rule_says_which_and_why() {
    let own = |v: f32| RuleSpec {
        name: "x".into(),
        at: Some([v, 0.0, 0.0]),
        ..RuleSpec::default()
    };
    for (rule, why) in [
        (RuleSpec::default(), "nº 1"),
        (at("joelho", "x"), "existem: temple"),
        (
            RuleSpec {
                name: "x".into(),
                ..RuleSpec::default()
            },
            "falta o lugar",
        ),
        (own(2.0), "at vai de"),
        (own(f32::NAN), "at vai de"),
        (
            RuleSpec {
                place: "hip".into(),
                ..own(0.0)
            },
            "não os dois",
        ),
        (
            RuleSpec {
                anchor: Anchor::Head,
                ..at("hip", "x")
            },
            "anchor",
        ),
        (
            RuleSpec {
                radius: 0.9,
                ..at("hip", "x")
            },
            "radius vai de",
        ),
        (
            RuleSpec {
                hold_ms: 50,
                ..at("hip", "x")
            },
            "hold_ms vai de",
        ),
        (
            RuleSpec {
                distance: f32::INFINITY,
                ..at("hip", "x")
            },
            "distance vai de",
        ),
        (
            RuleSpec {
                priority: 101,
                ..at("hip", "x")
            },
            "priority vai de",
        ),
        (
            RuleSpec {
                action: "voar".into(),
                ..at("hip", "x")
            },
            "tem: weapon.draw, jump",
        ),
        (at("hip", &"x".repeat(65)), "64 letras"),
        (change("voar", NONE), "tem: draw, scan"),
        (
            RuleSpec {
                place: "hip".into(),
                ..change("draw", NONE)
            },
            "com `gesture` só valem",
        ),
    ] {
        let got = error(rule.clone());
        assert!(got.contains(why), "{rule:?}: {got}");
    }
    let both = |a, b| Rules::build(&catalog(), &[(1, a), (1, b)]).expect_err("devia recusar");
    assert!(both(at("hip", "a"), at("back", "a")).contains("duas regras com o nome"));
    let left = RuleSpec {
        hand: RuleHand::Left,
        ..at("hip", "b")
    };
    assert!(both(left, at("hip", "a")).contains("mesmo movimento"));
    let many = |owner, n: usize| {
        (0..n).map(move |i| {
            (
                owner,
                RuleSpec {
                    priority: i as i32,
                    ..own_at(i)
                },
            )
        })
    };
    let all: Vec<_> = many(1, MAX_RULES + 1).collect();
    assert!(
        Rules::build(&catalog(), &all)
            .expect_err("demais")
            .contains("até 32")
    );
    let all: Vec<_> = many(1, 32).chain(many(2, 32)).chain(many(3, 1)).collect();
    assert!(
        Rules::build(&catalog(), &all)
            .expect_err("demais")
            .contains("limite é 64")
    );
}

fn own_at(i: usize) -> RuleSpec {
    RuleSpec {
        name: format!("r{i}"),
        at: Some([i as f32 / 100.0, 0.0, 0.0]),
        ..RuleSpec::default()
    }
}

#[test]
fn no_rule_can_trap_the_player() {
    // Os gestos que o jogo declarar com estas ações são só dele, seja qual for o nome.
    for action in PROTECTED {
        let catalog = Catalog {
            gestures: vec![("gesto".into(), action.into())],
            ..catalog()
        };
        for wanted in [NONE, "", "jump"] {
            let why =
                Rules::build(&catalog, &[(1, change("gesto", wanted))]).expect_err("devia recusar");
            assert!(why.contains(action) && why.contains("preso"), "{why}");
        }
    }
    // O pior projeto possível: todos os botões, em toda parte, com a maior prioridade.
    let greedy: Vec<_> = [Anchor::Body, Anchor::Head, Anchor::OtherHand]
        .into_iter()
        .flat_map(|anchor| Button::ALL.map(|button| (anchor, button)))
        .enumerate()
        .map(|(i, (anchor, button))| {
            let at = Some([0.0, -0.4, 0.2]);
            let spec = RuleSpec {
                action: NONE.into(),
                priority: 100,
                radius: 0.5,
                anchor,
                button,
                at,
                ..RuleSpec::default()
            };
            (
                1,
                RuleSpec {
                    name: format!("r{i}"),
                    ..spec
                },
            )
        })
        .collect();
    let mut p = Person::new(build(&greedy));
    p.hand(Left, [-0.1, -0.4, 0.2]);
    p.hand(Right, [0.1, -0.4, 0.2]);
    for h in [Left, Right] {
        for b in Button::ALL {
            p.press(h, b, 1.0);
        }
    }
    assert_eq!(p.run(0.1).taken, [0b111; 2], "jogando, pega os três");
    // Abriu o menu, ou entrou no carro, com tudo apertado: o jogo os recebe já na mesma leitura.
    p.frame.playing = false;
    assert_eq!(p.run(0.01), Out::default());
    // Voltou sem soltar: não são tomados de novo.
    p.frame.playing = true;
    assert_eq!(p.run(0.1).taken, [0; 2]);
}

#[test]
fn the_frame_thread_sees_a_new_table_and_the_default_again() {
    let (slot, mut follow) = (Slot::default(), Follow::default());
    assert!(follow.get(&slot).is_empty());
    slot.set(build(&[(1, at("back", "chamar"))]));
    assert_eq!(follow.get(&slot).rule(0).name, "chamar");
    slot.clear();
    assert!(follow.get(&slot).is_empty());
}

#[test]
fn a_gesture_that_lasts_can_only_be_turned_off() {
    let mut catalog = catalog();
    catalog
        .gestures
        .push(("guard".into(), "melee.block".into()));
    for action in ["jump", ""] {
        let why = Rules::build(&catalog, &[(1, change("guard", action))]).expect_err("não troca");
        assert!(why.contains("só pode ser desligado"), "{why}");
    }
    let off = Rules::build(&catalog, &[(1, change("guard", NONE))]).expect("desliga");
    assert_eq!(
        off.gesture(2).map(|r| off.rule(r).action),
        Some(Action::Nothing)
    );
}

#[test]
fn a_waiting_rule_asks_for_its_button_only_in_its_place() {
    let trigger = RuleSpec {
        button: Button::Trigger,
        ..at("back", "chamar")
    };
    let mut p = Person::new(build(&[(1, trigger)]));
    assert_eq!(p.run(0.05).wants, [0, 0]);
    p.hand(Right, BACK);
    assert_eq!(
        p.run(0.01).wants,
        [0, Button::Trigger.bit()],
        "na mesma leitura"
    );
    p.press(Right, Button::Trigger, 0.5);
    let out = p.run(0.05);
    assert_eq!((out.wants[1], out.taken[1]), (Button::Trigger.bit(), 0));
    p.press(Right, Button::Trigger, 1.0);
    p.run(0.01);
    let out = p.run(0.01);
    assert_eq!(
        (out.wants[1], out.taken[1]),
        (0, Button::Trigger.bit()),
        "agora é dela"
    );
    p.press(Right, Button::Trigger, 0.0);
    p.run(0.02);
    p.hand(Right, [0.3, -0.3, 0.5]);
    assert_eq!(p.run(0.01).wants, [0, 0]);
    // Um aperto que veio de fora não é da regra.
    p.press(Right, Button::Trigger, 1.0);
    p.run(0.02);
    p.hand(Right, BACK);
    assert_eq!(p.run(0.02).wants, [0, 0]);
    p.hand(Right, [0.3, -0.3, 0.5]);
    p.press(Right, Button::Trigger, 0.0);
    p.run(0.02);
    p.hand(Right, BACK);
    p.frame.playing = false;
    assert_eq!(p.run(0.02).wants, [0, 0], "num menu");
    assert_eq!(p.take(), ["chamar"]);
}
