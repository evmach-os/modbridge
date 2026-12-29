//! O que não depende da Steam: o texto do convite, e a caixa onde ele espera.

use std::time::{Duration, Instant};

/// O que marca o convite na linha de comando do jogo.
const MARK: &str = "-modbridge-convite";
/// Como todo convite começa (`mb-peer`).
const PREFIX: &str = "MB1-";
/// A Steam aceita 256 letras, contando o zero do fim (`k_cchMaxRichPresenceValueLength`).
const STEAM_MAX: usize = 255;
pub const MAX_INVITE: usize = STEAM_MAX - MARK.len() - 1;

/// Um convite que ninguém buscou neste tempo é de uma sala que já não interessa.
const KEEPS: Duration = Duration::from_secs(30 * 60);
/// O ModBridge aberto pergunta a cada poucos segundos. Calado por este tempo, está fechado.
const SILENT: Duration = Duration::from_secs(10);

fn is_invite(text: &str) -> bool {
    let body = text.strip_prefix(PREFIX);
    text.len() <= MAX_INVITE
        && body.is_some_and(|b| !b.is_empty() && b.bytes().all(|c| c.is_ascii_alphanumeric()))
}

/// O que a Steam entrega ao amigo.
pub fn connect_line(invite: &str) -> Option<String> {
    let invite = invite.trim();
    is_invite(invite).then(|| format!("{MARK} {invite}"))
}

/// O convite dentro de uma linha de comando ou do aviso da Steam.
pub fn invite_in(line: &str) -> Option<String> {
    let mut words = line
        .split(|c: char| c.is_whitespace() || c == '"')
        .filter(|w| !w.is_empty());
    words.find(|w| *w == MARK)?;
    words.next().filter(|w| is_invite(w)).map(str::to_string)
}

/// O convite aceito, até o ModBridge buscá-lo.
#[derive(Default)]
pub struct Mail {
    invite: Option<(String, Instant)>,
    asked: Option<Instant>,
    /// Já pedimos que o ModBridge abrisse por este convite.
    called: bool,
}

impl Mail {
    pub fn arrived(&mut self, invite: String, now: Instant) {
        self.invite = Some((invite, now));
        self.called = false;
    }

    pub fn take(&mut self, now: Instant) -> Option<String> {
        self.asked = Some(now);
        let (invite, at) = self.invite.take()?;
        (now - at < KEEPS).then_some(invite)
    }

    /// Hora de abrir o ModBridge? Só uma vez por convite.
    pub fn nobody_home(&mut self, now: Instant) -> bool {
        let Some((_, at)) = self.invite else {
            return false;
        };
        let last = self.asked.map_or(at, |a| a.max(at));
        if self.called || now - last < SILENT {
            return false;
        }
        self.called = true;
        true
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const INVITE: &str = "MB1-ABC123";

    #[test]
    fn the_invite_survives_the_command_line() {
        let line = connect_line(&format!(" {INVITE}\r\n")).unwrap();
        for whole in [
            line.clone(),
            format!("\"C:\\Jogos\\Um jogo\\jogo.exe\" -tela {line} -fim"),
            format!("\"C:\\jogo.exe\" \"{line}\""),
        ] {
            assert_eq!(invite_in(&whole).as_deref(), Some(INVITE), "{whole}");
        }
    }

    #[test]
    fn anything_else_is_refused() {
        for wrong in [
            "",
            "MB1-",
            "MB2-ABC",
            "MB1-A B",
            "MB1-A;calc",
            &format!("MB1-{}", "A".repeat(MAX_INVITE)),
        ] {
            assert_eq!(connect_line(wrong), None, "{wrong}");
        }
        for wrong in [
            "",
            "jogo.exe MB1-ABC",
            "jogo.exe -modbridge-convite",
            "-modbridge-convite outro",
        ] {
            assert_eq!(invite_in(wrong), None, "{wrong}");
        }
    }

    #[test]
    fn it_fits_in_what_steam_carries() {
        let longest = format!("{PREFIX}{}", "A".repeat(MAX_INVITE - PREFIX.len()));
        assert_eq!(connect_line(&longest).unwrap().len(), STEAM_MAX);
    }

    #[test]
    fn it_waits_and_is_delivered_once() {
        let (mut mail, now) = (Mail::default(), Instant::now());
        assert_eq!(mail.take(now), None);
        mail.arrived("a".into(), now);
        mail.arrived("b".into(), now);
        assert_eq!(mail.take(now + SILENT).as_deref(), Some("b"));
        assert_eq!(mail.take(now + SILENT), None);
        mail.arrived("c".into(), now);
        assert_eq!(mail.take(now + KEEPS), None, "velho demais");
    }

    #[test]
    fn modbridge_is_called_once_and_only_when_silent() {
        let (mut mail, now) = (Mail::default(), Instant::now());
        assert!(!mail.nobody_home(now + KEEPS), "sem convite");
        mail.arrived("a".into(), now);
        assert!(!mail.nobody_home(now + SILENT / 2));
        assert!(mail.nobody_home(now + SILENT));
        assert!(!mail.nobody_home(now + SILENT * 9));
        // Aberto, ele pergunta sempre e leva o convite antes disso.
        mail.take(now + SILENT * 9);
        mail.arrived("b".into(), now + SILENT * 9);
        assert!(!mail.nobody_home(now + SILENT * 9 + SILENT / 2));
    }
}
