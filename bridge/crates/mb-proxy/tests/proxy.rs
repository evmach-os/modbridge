//! A proxy carregada de verdade: um programa que importa `hid.dll`, copiado com ela para uma pasta temporária.
#![cfg(windows)]

use std::collections::HashMap;
use std::path::{Path, PathBuf};
use std::process::Command;

/// Pasta temporária que some no fim do teste.
struct Folder(PathBuf);

impl Folder {
    fn new(name: &str) -> Self {
        let dir =
            std::env::temp_dir().join(format!("modbridge-proxy-{name}-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();
        let this = Self(dir);
        this.copy(&example("jogo_teste.exe"), "jogo_teste.exe");
        this
    }

    fn copy(&self, from: &Path, name: &str) {
        std::fs::copy(from, self.0.join(name))
            .unwrap_or_else(|e| panic!("{}: {e}", from.display()));
    }

    fn with_proxy(name: &str) -> Self {
        let this = Self::new(name);
        this.copy(&proxy_dll(), "hid.dll");
        this
    }

    /// Abre o programa e devolve o que ele escreveu e o log.
    fn run(&self, env: &[(&str, &str)]) -> (HashMap<String, String>, String) {
        let out = Command::new(self.0.join("jogo_teste.exe"))
            .current_dir(&self.0)
            .envs(env.iter().copied())
            .output()
            .unwrap();
        let text = String::from_utf8_lossy(&out.stdout).into_owned();
        assert!(
            out.status.success(),
            "o jogo não abriu: {:?}\n{text}",
            out.status
        );
        let log = std::fs::read_to_string(self.0.join("modbridge.log")).unwrap_or_default();
        println!("{text}{log}");
        let values: HashMap<_, _> = text
            .lines()
            .filter_map(|l| l.split_once('='))
            .map(|(k, v)| (k.to_string(), v.to_string()))
            .collect();
        assert_eq!(values["fim"], "ok");
        (values, log)
    }

    fn started(&self) -> bool {
        self.0.join("ligada.txt").exists()
    }
}

impl Drop for Folder {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}

fn profile_dir() -> PathBuf {
    let exe = std::env::current_exe().unwrap();
    exe.ancestors()
        .find(|a| a.join("examples").is_dir())
        .expect("pasta do perfil")
        .to_path_buf()
}

/// Programa ou DLL de `examples/`, compilado junto com este teste.
fn example(name: &str) -> PathBuf {
    profile_dir().join("examples").join(name)
}

/// A proxy compilada por último. O lugar depende da versão do cargo: `deps/` ou `build/mb-proxy/<hash>/out/`.
fn proxy_dll() -> PathBuf {
    let profile = profile_dir();
    let hashed = std::fs::read_dir(profile.join("build/mb-proxy"))
        .into_iter()
        .flatten()
        .flatten();
    hashed
        .map(|d| d.path().join("out"))
        .chain([profile.join("deps"), profile])
        .map(|d| d.join("mb_proxy.dll"))
        .filter_map(|p| {
            // Um link que falhou deixa um arquivo vazio.
            let m = p.metadata().ok().filter(|m| m.len() > 0)?;
            Some((m.modified().ok()?, p))
        })
        .max()
        .expect("mb_proxy.dll não foi compilada")
        .1
}

const PAYLOAD: &str = "modbridge_cyberpunk.dll";
/// GUID da classe HID, igual em todo Windows.
const HID_GUID: &str = "b2551e4d6ff1cf1188cb001111000030";

fn assert_forwards(values: &HashMap<String, String>, folder: &Folder) {
    let hid = values["hid"].to_lowercase();
    assert!(
        hid.ends_with("\\hid.dll") && !hid.contains("system32"),
        "carregou {hid}, não a proxy"
    );
    assert!(folder.0.join("hid.dll").exists());
    assert_eq!(values["guid"], HID_GUID);
    let (same, total) = values["exports"].split_once('/').unwrap();
    assert!(total.parse::<u32>().unwrap() >= 40);
    assert_eq!(same, total, "exports que não chegam à DLL verdadeira");
}

#[test]
fn without_the_proxy_the_program_uses_system32() {
    let folder = Folder::new("sem-proxy");
    let (values, log) = folder.run(&[]);
    assert!(values["hid"].to_lowercase().contains("system32"));
    assert_eq!(values["guid"], HID_GUID);
    assert!(log.is_empty());
}

#[test]
fn forwards_everything_and_starts_the_payload() {
    let folder = Folder::with_proxy("boa");
    folder.copy(&example("dll_boa.dll"), PAYLOAD);
    let (values, log) = folder.run(&[]);
    assert_forwards(&values, &folder);
    assert!(folder.started());
    assert!(log.contains("modbridge_cyberpunk.dll ligada"), "{log}");
}

#[test]
fn missing_payload_only_writes_the_reason() {
    let folder = Folder::with_proxy("falta");
    let (values, log) = folder.run(&[]);
    assert_forwards(&values, &folder);
    assert!(
        log.contains("segue sem o ModBridge") && log.contains("não está na pasta"),
        "{log}"
    );
}

#[test]
fn broken_payload_only_writes_the_reason() {
    let folder = Folder::with_proxy("estragada");
    std::fs::write(folder.0.join(PAYLOAD), b"isto nao e uma DLL").unwrap();
    let (values, log) = folder.run(&[]);
    assert_forwards(&values, &folder);
    assert!(log.contains("não carregou"), "{log}");
}

#[test]
fn payload_without_entry_point_only_writes_the_reason() {
    let folder = Folder::with_proxy("sem-entrada");
    folder.copy(&example("dll_sem_entrada.dll"), PAYLOAD);
    let (values, log) = folder.run(&[]);
    assert_forwards(&values, &folder);
    assert!(log.contains("não tem modbridge_start"), "{log}");
}

#[test]
fn payload_that_refuses_is_reported() {
    let folder = Folder::with_proxy("recusa");
    folder.copy(&example("dll_boa.dll"), PAYLOAD);
    let (values, log) = folder.run(&[("MODBRIDGE_TESTE_CODIGO", "1")]);
    assert_forwards(&values, &folder);
    assert!(log.contains("ficou desligada (código 1)"), "{log}");
}

#[test]
fn proxies_of_other_mods_are_reported() {
    let folder = Folder::with_proxy("outros");
    folder.copy(&example("dll_boa.dll"), PAYLOAD);
    // Outra cópia da proxy com o nome de uma DLL que ninguém do programa carrega: imita hid.dll, não a userenv.
    folder.copy(&proxy_dll(), "userenv.dll");
    // Cópia legítima da Microsoft, como a que vários jogos trazem.
    let root = std::env::var("SystemRoot").unwrap();
    folder.copy(
        &Path::new(&root).join("System32/dbghelp.dll"),
        "dbghelp.dll",
    );
    let (_, log) = folder.run(&[]);
    assert!(
        !log.contains("aviso"),
        "nem a homônima nem a da Microsoft são proxies: {log}"
    );

    // Rodando de uma pasta em que a nossa tem outro nome, a que imita hid.dll aparece no aviso.
    let system32 = Path::new(&root).join("System32");
    let found = mb_loader::proxy::foreign_proxies(&folder.0, &system32, "outra.dll");
    let names: Vec<_> = found.iter().map(|p| p.file.as_str()).collect();
    assert_eq!(names, ["hid.dll"]);
}
