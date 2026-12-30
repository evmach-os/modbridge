//! Os pedidos de quem joga, e as letras deles: segurar F8 e apertar T (tela), V (VR), D (modo de 3D), G (quadros gerados), O ou P (teste do
//! olho principal). Quem escuta o teclado é o [`mb_menu::keys`], que também abre o menu e conta os 3 segundos da troca.

use mb_menu::Code;

/// Pedido do usuário.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Command {
    /// Liga ou desliga a tela virtual.
    Screen,
    /// Liga ou desliga o VR.
    Vr,
    /// Do monitor para o VR, ou de volta. Se o headset não vier, diz por quê e o jogo segue no monitor.
    Swap,
    /// Com o headset, entre o mundo em volta e a tela parada.
    Flat,
    Recenter,
    /// Troca o 3D entre `full` e `depth`.
    Stereo,
    /// Teste do olho principal: começa, ou mostra a outra opção.
    Eye,
    /// Fica com a opção que está aparecendo.
    PickEye,
    /// Passa para a próxima proporção de quadros gerados. Vai para o `vr.toml`.
    Frames,
    /// Liga o VR, ou deixa como está.
    Enter,
    /// Sai do VR, ou deixa como está.
    Leave,
    /// Centraliza quando a cabeça parar por um instante.
    Settle,
    /// O menu mudou o `vr.toml`, ou tem algo a mostrar: olhar agora.
    Look,
}

/// Cada letra: o nome em `[keys]`, a de costume e o que ela pede.
pub(crate) const LETTERS: [(&str, u8, Command); 6] = [
    ("screen", b'T', Command::Screen),
    ("vr", b'V', Command::Vr),
    ("stereo", b'D', Command::Stereo),
    ("eye", b'O', Command::Eye),
    ("pick", b'P', Command::PickEye),
    ("frames", b'G', Command::Frames),
];

pub(crate) fn letters() -> Vec<mb_menu::keys::Letter> {
    LETTERS
        .map(|(name, code, _)| (name, Code(code.into())))
        .to_vec()
}

/// O que fazer com o que o menu ou uma letra pediu.
pub(crate) fn command(event: mb_menu::Event) -> Option<Command> {
    use mb_menu::Event;
    Some(match event {
        Event::Letter(i) => LETTERS.get(i)?.2,
        Event::Recenter => Command::Recenter,
        Event::Swap => Command::Swap,
        Event::Flat => Command::Flat,
        Event::File | Event::Show => Command::Look,
    })
}
