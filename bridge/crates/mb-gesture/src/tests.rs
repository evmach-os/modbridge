use std::f32::consts::TAU;

use super::*;
use crate::motion::{arm_down, gesture, hand, rest};

const HZ: f64 = 90.0;

/// Roda `f(t)` por `seconds` e devolve os gestos.
fn run(seconds: f64, f: impl Fn(f64) -> Sample) -> Vec<Recognized> {
    run_at(HZ, seconds, f)
}

fn run_at(hz: f64, seconds: f64, f: impl Fn(f64) -> Sample) -> Vec<Recognized> {
    let mut r = Recognizer::new();
    (0..(seconds * hz) as usize)
        .flat_map(|i| r.update(&f(i as f64 / hz)))
        .collect()
}

fn yaw(deg: f32) -> [f32; 4] {
    let h = deg.to_radians() / 2.0;
    [0.0, h.sin(), 0.0, h.cos()]
}

fn pitch(deg: f32) -> [f32; 4] {
    let h = deg.to_radians() / 2.0;
    [h.sin(), 0.0, 0.0, h.cos()]
}

fn head(t: f64, rotation: [f32; 4]) -> Sample {
    let mut s = rest(t);
    s.head.as_mut().unwrap().rotation = rotation;
    s
}

fn right(t: f64, h: HandSample) -> Sample {
    Sample {
        right: h,
        ..rest(t)
    }
}

/// Gira a pessoa inteira em volta do eixo vertical.
fn turn(mut s: Sample, deg: f32) -> Sample {
    let q = yaw(deg);
    let mul = |b: [f32; 4]| {
        [
            q[3] * b[0] + q[1] * b[2],
            q[3] * b[1] + q[1] * b[3],
            q[3] * b[2] - q[1] * b[0],
            q[3] * b[3] - q[1] * b[1],
        ]
    };
    for p in [
        &mut s.head,
        &mut s.left.pose,
        &mut s.left.aim,
        &mut s.right.pose,
        &mut s.right.aim,
    ]
    .into_iter()
    .flatten()
    {
        p.position = rotate(q, p.position);
        p.rotation = mul(p.rotation);
    }
    s
}

#[test]
fn motion_hands_follow_the_openxr_axes() {
    for side in [Hand::Left, Hand::Right] {
        let p = hand(
            side,
            [0.0, 0.0, 0.5],
            [0.0, 1.0, 0.0],
            [0.0, 0.0, 1.0],
            0.0,
            0.0,
        )
        .pose
        .unwrap();
        let close = |a: V3, b: V3| assert!(len(sub(a, b)) < 1e-3, "{side:?}: {a:?} != {b:?}");
        close(rotate(p.rotation, [0.0, -1.0, 0.0]), [0.0, 1.0, 0.0]);
        let out = if side == Hand::Left { 1.0 } else { -1.0 };
        close(rotate(p.rotation, [out, 0.0, 0.0]), [0.0, 0.0, -1.0]);
        // Palma para a frente e dedos para cima: o polegar aponta para o outro lado do corpo.
        let thumb = rotate(p.rotation, [0.0, 0.0, -1.0]);
        close(
            thumb,
            [if side == Hand::Left { 1.0 } else { -1.0 }, 0.0, 0.0],
        );
    }
}

#[test]
fn each_gesture_fires_once_with_the_right_hand_and_nothing_else() {
    for g in Gesture::ALL {
        for side in [Hand::Left, Hand::Right] {
            for hz in [45.0, 72.0, 90.0, 120.0] {
                let got = run_at(hz, motion::GESTURE_S, |t| gesture(g, side, t, t));
                assert_eq!(
                    got,
                    [Recognized {
                        gesture: g,
                        hand: side
                    }],
                    "{g:?} {side:?} a {hz} Hz"
                );
            }
        }
    }
}

#[test]
fn gestures_work_facing_any_way() {
    for g in Gesture::ALL {
        for deg in [90.0, 180.0, -135.0] {
            let got = run(motion::GESTURE_S, |t| {
                turn(gesture(g, Hand::Right, t, t), deg)
            });
            assert_eq!(
                got,
                [Recognized {
                    gesture: g,
                    hand: Hand::Right
                }],
                "{g:?} virado {deg}"
            );
        }
    }
}

#[test]
fn a_gesture_repeats_only_after_being_undone() {
    let twice = |t: f64| {
        if t < 1.0 || t > 2.0 {
            gesture(Gesture::Stop, Hand::Right, t, t)
        } else {
            rest(t)
        }
    };
    assert_eq!(run(3.0, twice).len(), 2);
    assert_eq!(
        run(5.0, |t| gesture(Gesture::Stop, Hand::Right, t, t)).len(),
        1
    );
    assert_eq!(
        run(5.0, |t| gesture(Gesture::Wave, Hand::Right, t, t)).len(),
        1,
        "acenar sem parar é um aceno só"
    );
}

#[test]
fn palm_down_beckon_counts() {
    let got = run(2.0, |t| {
        let c = 0.7 + 0.7 * (t as f32 * TAU * 1.5).sin();
        right(
            t,
            hand(
                Hand::Right,
                [0.15, -0.3, 0.45],
                [0.0, -c.sin(), c.cos()],
                [0.0, -c.cos(), -c.sin()],
                0.0,
                0.0,
            ),
        )
    });
    assert_eq!(
        got,
        [Recognized {
            gesture: Gesture::Beckon,
            hand: Hand::Right
        }]
    );
}

#[test]
fn offering_works_with_something_in_hand() {
    let got = run(2.0, |t| {
        let mut s = gesture(Gesture::Offer, Hand::Right, t, t);
        s.right.holding = true;
        s.right.grip = 1.0;
        s
    });
    assert_eq!(
        got,
        [Recognized {
            gesture: Gesture::Offer,
            hand: Hand::Right
        }]
    );
}

// ------------------------------------------------------------------ o que não pode disparar

#[test]
fn standing_still_and_looking_around() {
    assert_eq!(run(10.0, rest), []);
    assert_eq!(
        run(10.0, |t| head(t, yaw(70.0 * (t as f32 * 3.0).sin()))),
        []
    );
    assert_eq!(
        run(10.0, |t| head(t, pitch(80.0 * (t as f32 * 2.0).sin()))),
        []
    );
}

#[test]
fn walking_and_running_with_swinging_arms() {
    for (amp, freq, up) in [(0.25, 0.9, -0.75), (0.35, 1.4, -0.45)] {
        let got = run(10.0, |t| {
            let swing = amp * (t as f32 * TAU * freq).sin();
            let bob = 0.03 * (t as f32 * TAU * freq * 2.0).sin();
            let mut s = rest(t);
            s.head.as_mut().unwrap().position[1] += bob;
            for (side, k) in [(Hand::Left, -1.0), (Hand::Right, 1.0)] {
                let fingers = if up > -0.5 {
                    [0.0, 0.3, 1.0]
                } else {
                    [0.0, -1.0, 0.2]
                };
                // Correndo a mão vai fechada.
                let grip = if up > -0.5 { 0.8 } else { 0.0 };
                let h = hand(
                    side,
                    [k * 0.25, up + bob, 0.1 + k * swing],
                    fingers,
                    [-k, 0.0, 0.0],
                    grip,
                    grip,
                );
                if side == Hand::Left {
                    s.left = h
                } else {
                    s.right = h
                }
            }
            s
        });
        assert_eq!(got, [], "balanço de {amp} m");
    }
}

#[test]
fn turning_the_body_with_a_raised_hand_is_not_a_wave() {
    let got = run(6.0, |t| {
        let s = right(
            t,
            hand(
                Hand::Right,
                [0.3, 0.0, 0.3],
                [0.0, 1.0, 0.0],
                [0.0, 0.0, 1.0],
                1.0,
                1.0,
            ),
        );
        turn(s, 60.0 * t as f32)
    });
    assert_eq!(got, []);
}

#[test]
fn scratching_the_head_and_adjusting_the_headset() {
    // Mão junto da cabeça, indo e vindo pouco.
    let got = run(5.0, |t| {
        let w = 0.02 * (t as f32 * TAU * 4.0).sin();
        right(
            t,
            hand(
                Hand::Right,
                [0.1 + w, 0.1, 0.05],
                [-0.6, 0.8, 0.0],
                [-1.0, 0.0, -0.3],
                0.0,
                0.0,
            ),
        )
    });
    assert_eq!(got, []);
    let got = run(5.0, |t| {
        let h = |side, k: f32| {
            hand(
                side,
                [k * 0.12, 0.0, 0.1],
                [0.0, 0.7, 0.4],
                [-k, 0.0, 0.0],
                0.3,
                0.0,
            )
        };
        Sample {
            left: h(Hand::Left, -1.0),
            right: h(Hand::Right, 1.0),
            ..rest(t)
        }
    });
    assert_eq!(got, []);
}

#[test]
fn aiming_and_shooting_a_weapon() {
    let got = run(6.0, |t| {
        let mut h = hand(
            Hand::Right,
            [0.1, -0.1, 0.6],
            [0.0, 0.0, 1.0],
            [-1.0, 0.0, 0.0],
            1.0,
            0.0,
        );
        h.holding = true;
        h.trigger = if (t * 3.0).fract() < 0.3 { 1.0 } else { 0.0 };
        right(t, h)
    });
    assert_eq!(got, []);
}

#[test]
fn punching_and_reaching() {
    // Socos: punho fechado, vai e vem rápido para a frente.
    let got = run(5.0, |t| {
        let f = 0.35 + 0.25 * (t as f32 * TAU * 2.0).sin();
        right(
            t,
            hand(
                Hand::Right,
                [0.15, -0.2, f],
                [0.0, 0.0, 1.0],
                [0.0, -1.0, 0.0],
                1.0,
                1.0,
            ),
        )
    });
    assert_eq!(got, []);
    // Estender a mão aberta uma vez, com a palma de lado, e recolher.
    let got = run(4.0, |t| {
        let f = 0.1 + 0.45 * (t as f32 * TAU / 4.0).sin().max(0.0);
        right(
            t,
            hand(
                Hand::Right,
                [0.15, -0.35, f],
                [0.0, 0.0, 1.0],
                [-1.0, 0.0, 0.0],
                0.0,
                0.0,
            ),
        )
    });
    assert_eq!(got, []);
}

#[test]
fn passing_by_the_pose_of_a_gesture_is_not_enough() {
    for (g, s) in [
        (Gesture::Stop, 0.25),
        (Gesture::Point, 0.25),
        (Gesture::Offer, 0.45),
        (Gesture::Wave, 0.7),
        (Gesture::Beckon, 0.7),
    ] {
        let got = run(3.0, |t| {
            if t > 1.0 && t < 1.0 + s {
                gesture(g, Hand::Right, t - 1.0, t)
            } else {
                rest(t)
            }
        });
        assert_eq!(got, [], "{g:?} por {s} s");
    }
}

#[test]
fn closing_the_hand_slowly_or_at_the_waist_is_not_a_grab() {
    let slow = |t: f64| {
        let c = (t as f32 / 1.5).min(1.0);
        right(
            t,
            hand(
                Hand::Right,
                [0.2, -0.4, 0.5],
                [0.0, -0.3, 1.0],
                [-1.0, -0.3, 0.0],
                c,
                c,
            ),
        )
    };
    assert_eq!(run(3.0, slow), []);
    let waist = |t: f64| {
        let mut h = arm_down(Hand::Right);
        (h.grip, h.trigger) = if t > 1.0 { (1.0, 1.0) } else { (0.0, 0.0) };
        right(t, h)
    };
    assert_eq!(run(3.0, waist), []);
}

#[test]
fn lost_tracking_gaps_and_bad_numbers_restart_the_gesture() {
    // Metade das poses some: nunca completa o tempo parado.
    let blink = |t: f64| {
        let mut s = gesture(Gesture::Stop, Hand::Right, t, t);
        if (t * 4.0).fract() < 0.1 {
            s.right.pose = None;
        }
        s
    };
    assert_eq!(run(3.0, blink), []);
    assert_eq!(
        run_at(3.0, 5.0, |t| gesture(Gesture::Stop, Hand::Right, t, t)),
        [],
        "quadros longe demais um do outro"
    );

    let mut r = Recognizer::new();
    let mut bad = gesture(Gesture::Stop, Hand::Right, 0.0, 0.0);
    bad.right.pose.as_mut().unwrap().position[0] = f32::NAN;
    assert_eq!(r.update(&bad), []);
    bad.head = None;
    assert_eq!(r.update(&bad), []);
    let got: Vec<_> = (1..90)
        .flat_map(|i| r.update(&gesture(Gesture::Stop, Hand::Right, 0.0, i as f64 / HZ)))
        .collect();
    assert_eq!(got.len(), 1, "volta a reconhecer depois do dado ruim");
}
