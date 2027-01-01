//! De onde a sessão de VR tira a imagem do jogo: da captura daqui, num jogo em DirectX 12, ou de quem já a entrega em texturas que o 12
//! enxerga ([`Feed`]), como a de um jogo em DirectX 11. Com a entrega, nenhum gancho do DirectX 12 entra no jogo.

use std::sync::Arc;
use std::sync::atomic::{AtomicU64, Ordering::*};

use windows::Win32::Graphics::Direct3D12::ID3D12Device;
use windows::core::Result;

use crate::cadence::Measured;
use crate::capture::{Capture, Counters, Picture};
use crate::flat::Feed;
use crate::hooks;
use crate::window::Window;

pub struct Source {
    capture: Arc<Capture>,
    feed: Option<Arc<dyn Feed>>,
    /// Imagens tiradas da entrega.
    taken: AtomicU64,
}

impl Source {
    pub fn new(capture: Arc<Capture>, feed: Option<Arc<dyn Feed>>) -> Self {
        Self {
            capture,
            feed,
            taken: AtomicU64::new(0),
        }
    }

    /// Passa a acompanhar a imagem do jogo.
    pub(crate) fn follow(&self) -> std::result::Result<(), String> {
        match &self.feed {
            Some(_) => Ok(()),
            None => hooks::install(&self.capture),
        }
    }

    /// A captura, para quem procura a fila da swapchain. Vazio com a entrega, que não precisa dela.
    pub(crate) fn hooked(&self) -> Option<&Capture> {
        self.feed.is_none().then_some(&*self.capture)
    }

    /// O device em que as imagens estão. Vazio = ainda não se sabe.
    pub fn device(&self) -> Option<ID3D12Device> {
        match &self.feed {
            Some(feed) => feed.device(),
            None => self.capture.source().map(|(device, _)| device),
        }
    }

    /// O mesmo, no começo: a entrega só monta as texturas dela quando alguém as quer.
    pub(crate) fn find(&self) -> Result<Option<ID3D12Device>> {
        if let Some(feed) = &self.feed {
            feed.set_want(true);
            feed.prepare()?;
        }
        Ok(self.device())
    }

    pub fn set_want(&self, want: bool) {
        match &self.feed {
            Some(feed) => feed.set_want(want),
            None => self.capture.set_want(want),
        }
    }

    pub fn prepare(&self) -> Result<()> {
        match &self.feed {
            Some(feed) => feed.prepare(),
            None => self.capture.prepare(),
        }
    }

    pub fn take(&self) -> Option<Picture> {
        let Some(feed) = &self.feed else {
            return self.capture.take();
        };
        let picture = feed.take()?;
        self.taken.fetch_add(1, Relaxed);
        Some(picture)
    }

    pub fn give_back(&self, picture: Picture, used: bool) {
        match &self.feed {
            Some(feed) => feed.give_back(picture, used),
            None => self.capture.give_back(picture, used),
        }
    }

    /// Nada nosso segura o device do jogo depois disto.
    pub fn clear(&self) {
        match &self.feed {
            Some(feed) => feed.set_want(false),
            None => self.capture.clear(),
        }
    }

    pub fn rearm(&self) {
        self.capture.rearm();
    }

    pub fn is_lost(&self) -> bool {
        self.feed.is_none() && self.capture.is_lost()
    }

    pub fn failure(&self) -> Option<String> {
        self.capture.failure()
    }

    pub fn refusing(&self) -> bool {
        self.feed.is_none() && self.capture.refusing()
    }

    pub fn counters(&self) -> Counters {
        if self.feed.is_none() {
            return self.capture.counters();
        }
        let taken = self.taken.load(Relaxed);
        Counters {
            presents: taken,
            copied: taken,
            images: taken,
            ..Counters::default()
        }
    }

    pub(crate) fn measured(&self) -> Vec<Measured> {
        match &self.feed {
            Some(_) => Vec::new(),
            None => self.capture.measured(),
        }
    }

    pub fn closed_window(&self) -> Option<Window> {
        match &self.feed {
            Some(feed) => feed.window().filter(|w| !w.exists()),
            None => self.capture.closed_window(),
        }
    }

    /// Fim: nada mais é copiado do jogo.
    pub fn stop(&self) {
        self.capture.stop();
        if let Some(feed) = &self.feed {
            feed.set_want(false);
        }
    }
}
