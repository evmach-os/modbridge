//! `modbridge-imagem.exe`: a imagem de um jogo de 32 bits, num programa de 64. **Não conhece nenhum jogo.**
//!
//! O DLSS e a geração de quadros da NVIDIA só existem em 64 bits. O jogo entrega cada quadro pela memória da placa
//! ([`mb_d3d9::send`]), e este programa o mostra por cima, numa janela que não recebe foco, mouse nem teclado. Se ele fechar, volta a
//! aparecer a imagem do jogo. Quem o abre é o próprio jogo: `modbridge-imagem.exe <processo> <pasta do vr.toml>`.

#![windows_subsystem = "windows"]

#[cfg(all(windows, target_arch = "x86_64"))]
mod cover;
#[cfg(all(windows, target_arch = "x86_64"))]
mod feed;
#[cfg(all(windows, target_arch = "x86_64", debug_assertions))]
mod proof;
#[cfg(all(windows, target_arch = "x86_64"))]
mod run;
#[cfg(all(windows, target_arch = "x86_64"))]
mod see;

#[cfg(all(windows, target_arch = "x86_64"))]
fn main() -> std::process::ExitCode {
    run::main()
}

#[cfg(not(all(windows, target_arch = "x86_64")))]
fn main() {}
