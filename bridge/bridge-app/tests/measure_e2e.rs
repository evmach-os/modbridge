//! O tempo dos quadros, de ponta a ponta: um jogo de mentira usa o `mb-shim` como uma DLL usaria, o bridge grava o registro, e o
//! `modbridge medir` de verdade mede os dois.
#![cfg(windows)]

use std::collections::HashMap;
use std::process::{Command, Stdio};
use std::time::Duration;

use mb_shim::frames::{Ring, Scene};
use mb_shim::link::{Identity, Link};
use mb_shim::v1::Side;
use modbridge_bridge_app::measure::log::OFF;
use modbridge_bridge_app::{BridgeOptions, start_bridge};

static RING: Ring = Ring::new();

fn scene() -> Scene {
    Scene {
        width: 2064,
        height: 2208,
        vr: "um olho".into(),
        upscaler: "o do jogo".into(),
        generated: "não".into(),
        ..Scene::default()
    }
}

fn play(link_to: String) -> Link {
    let id = Identity {
        game: "teste".into(),
        game_version: "1.0".into(),
        shim_version: "2.0".into(),
        instance_id: "teste-1".into(),
        side: Side::Both,
        process_id: std::process::id(),
    };
    let link = Link::start(id, link_to, true, Vec::new(), HashMap::new());
    let hooks = vec!["câmera".into()];
    mb_shim::frames::report(&link, &RING, hooks, scene).expect("a thread dos quadros");
    std::thread::spawn(|| {
        for i in 0u32..=u32::MAX {
            // Um engasgo a cada 50 quadros.
            let ms = if i % 50 == 49 { 45 } else { 5 };
            std::thread::sleep(Duration::from_millis(ms));
            RING.frame(Some((150, 0)), false);
        }
    });
    link
}

#[tokio::test(flavor = "multi_thread")]
async fn frames_reach_the_register_and_the_meter() {
    let home = std::env::temp_dir().join(format!("modbridge-medir-{}", std::process::id()));
    _ = std::fs::remove_dir_all(&home);
    let folder = home.join("desempenho");
    let bridge = start_bridge(BridgeOptions {
        mock: false,
        slow_log: Some(folder.clone()),
        ..BridgeOptions::for_tests()
    })
    .await
    .expect("bridge");
    let link = play(bridge.gamelink_addr().to_string());
    let control = format!("tcp://{}", bridge.control_tcp_addr().expect("tcp"));
    let run = |more: &[&str]| {
        let mut command = Command::new(env!("CARGO_BIN_EXE_modbridge"));
        command
            .args(["medir", "--sem-placa", "--control", &control])
            .args(more)
            .env("MODBRIDGE_HOME", &home)
            .stdin(Stdio::piped())
            .stdout(Stdio::piped());
        command
    };
    let read = |text: &[u8]| -> serde_json::Value { serde_json::from_slice(text).expect("JSON") };

    // Um resultado só, em JSON.
    let mut command = run(&["--segundos", "4", "--json"]);
    let out = tokio::task::spawn_blocking(move || command.output().expect("roda"));
    let out = out.await.expect("roda");
    assert!(out.status.success(), "{out:?}");
    let told = read(&out.stdout);
    let game = &told["games"][0];
    assert_eq!(game["game"], "teste", "{told:#}");
    assert_eq!(
        (&game["version"], &game["connector"]),
        (&"1.0".into(), &"2.0".into())
    );
    let frames = &game["frames"];
    assert!(frames["count"].as_u64() > Some(100), "{frames}");
    assert!(frames["over20"].as_u64() > Some(0) && frames["quick"] == false);
    assert!(frames["low01"].as_f64() > Some(40.0), "{frames}");
    assert_eq!(
        game["scenes"][0]
            .as_str()
            .map(|s| s.contains("2064 x 2208")),
        Some(true)
    );
    assert_eq!(game["connectorMs"]["mean"], 0.15);
    assert!(told["answers"]["bridge"]["count"].as_u64() > Some(20));
    assert!(told["answers"]["game"]["count"].as_u64() > Some(10));
    assert!(told["parts"]["game"]["memoryMb"]["mean"].as_f64() > Some(0.0));
    let text = String::from_utf8_lossy(&out.stdout).to_lowercase();
    for name in ["USERNAME", "COMPUTERNAME"] {
        let secret = std::env::var(name).unwrap_or_default().to_lowercase();
        assert!(
            secret.len() < 4 || !text.contains(&secret),
            "{name} no resultado"
        );
    }

    // Ao vivo, até alguém fechar a entrada; e guardado.
    let mut child = run(&["--segundos", "0", "--ao-vivo", "--guardar"])
        .spawn()
        .expect("roda");
    tokio::time::sleep(Duration::from_millis(3500)).await;
    drop(child.stdin.take());
    let out = tokio::task::spawn_blocking(move || child.wait_with_output().expect("acaba"));
    let out = out.await.expect("acaba");
    let lines: Vec<_> = out
        .stdout
        .split(|b| *b == b'\n')
        .filter(|l| !l.is_empty())
        .map(read)
        .collect();
    assert!(lines.len() >= 3, "{lines:?}");
    let (last, before) = lines.split_last().expect("linhas");
    assert_eq!(last["kind"], "result");
    assert!(before.iter().all(|l| l["kind"] == "now"));
    assert!(
        before.iter().any(|l| l["frames"].as_u64() > Some(0)),
        "{before:?}"
    );
    let kept: Vec<_> = std::fs::read_dir(folder.join("medidas"))
        .expect("guardada")
        .flatten()
        .collect();
    assert_eq!(kept.len(), 1);
    assert_eq!(
        read(&std::fs::read(kept[0].path()).expect("lê"))["kind"],
        "result"
    );

    // O registro sai ao fechar, sem esperar o minuto, e com o fim da sessão.
    drop(link);
    tokio::time::sleep(Duration::from_millis(300)).await;
    assert!(!folder.join(OFF).exists());
    bridge.shutdown("fim").await;
    let files = std::fs::read_dir(&folder).expect("pasta").flatten();
    let csv = files
        .map(|f| f.path())
        .find(|p| p.extension().is_some_and(|e| e == "csv"));
    let text = std::fs::read_to_string(csv.expect("o registro")).expect("lê");
    let of = |kind: &str| text.lines().filter(|l| l.starts_with(kind)).count();
    assert_eq!(
        (of("sessao;"), of("minuto;"), of("resumo;")),
        (1, 1, 1),
        "{text}"
    );
    assert!((1..=10).contains(&of("quadro;")), "{text}");
    assert!(
        text.contains(";teste;") && text.contains(";câmera;2064;2208;um olho;"),
        "{text}"
    );
    std::fs::remove_dir_all(&home).expect("limpa");
}
