//! Erros de VR. As mensagens vão direto para o usuário: dizem o que houve e o que fazer.

#[derive(Debug, Clone, PartialEq, thiserror::Error)]
pub enum VrError {
    #[error(
        "nenhum runtime OpenXR ativo neste PC ({0}). Instale ou ative um: Virtual Desktop Streamer, SteamVR ou Meta Quest Link"
    )]
    RuntimeMissing(String),

    #[error(
        "o runtime {0} não encontrou o headset. Ligue o headset, conecte ao PC (no Virtual Desktop: abra o Streamer no PC e entre nele pelo Quest) e tente de novo"
    )]
    HeadsetMissing(String),

    #[error("o runtime {runtime} não oferece {feature}, que o ModBridge precisa")]
    Unsupported { runtime: String, feature: String },

    #[error(
        "o headset está em outra placa de vídeo: o jogo usa {game}, o runtime pede {runtime}. Escolha a mesma placa para os dois no Windows (Configurações > Tela > Elementos gráficos)"
    )]
    WrongAdapter { game: String, runtime: String },

    /// A sessão acabou, mas o runtime continua: dá para abrir outra.
    #[error("a sessão de VR caiu: o headset desconectou ou o runtime reiniciou")]
    SessionLost,

    /// É preciso conectar ao runtime de novo.
    #[error("o runtime OpenXR fechou ou foi atualizado")]
    InstanceLost,

    #[error("falha no runtime OpenXR em {call}: {detail}")]
    Runtime { call: &'static str, detail: String },

    #[error("falha no Direct3D 12 em {call}: {detail}")]
    Graphics { call: &'static str, detail: String },

    /// Erro de quem usa o crate, não do headset.
    #[error("uso incorreto da sessão de VR: {0}")]
    Misuse(&'static str),

    #[error("a sessão de VR não encerrou a tempo; foi destruída assim mesmo")]
    CloseTimeout,
}

impl VrError {
    /// A sessão não serve mais e precisa ser aberta de novo.
    pub fn is_lost(&self) -> bool {
        matches!(self, Self::SessionLost | Self::InstanceLost)
    }
}

pub type Result<T, E = VrError> = std::result::Result<T, E>;
