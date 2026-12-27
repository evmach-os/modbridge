//! Programa de teste do VR, fora de qualquer jogo. `--ajuda` mostra as opções.

#[cfg(windows)]
mod cena;
#[cfg(windows)]
mod gpu;
#[cfg(windows)]
mod programa;

#[cfg(windows)]
fn main() -> std::process::ExitCode {
    programa::main()
}

#[cfg(not(windows))]
fn main() {
    eprintln!("O teste de VR só roda no Windows.");
}
