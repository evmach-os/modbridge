//! Identidade da sala: certificado novo a cada sala; o convidado só aceita o que está no convite.

use std::sync::Arc;
use std::time::Duration;

use quinn::crypto::rustls::{QuicClientConfig, QuicServerConfig};
use rustls::client::danger::{HandshakeSignatureValid, ServerCertVerified, ServerCertVerifier};
use rustls::crypto::{CryptoProvider, verify_tls12_signature, verify_tls13_signature};
use rustls::pki_types::{CertificateDer, PrivatePkcs8KeyDer, ServerName, UnixTime};
use rustls::server::danger::{ClientCertVerified, ClientCertVerifier};
use rustls::{DigitallySignedStruct, DistinguishedName, SignatureScheme};

use crate::PeerError;

const ALPN: &[u8] = b"modbridge-coop/1";
/// O nome no certificado (a identidade de verdade é a impressão digital).
pub const SERVER_NAME: &str = "modbridge.coop";

/// O ring, e não o aws-lc: este último pede o NASM para compilar no Windows. Falta nele só a troca de chaves pós-quântica.
#[allow(deprecated)]
fn provider() -> Arc<CryptoProvider> {
    Arc::new(rustls::crypto::ring::default_provider())
}

/// `fixed` = o caminho pode mudar no meio, para um em que só cabem os 1200 bytes.
fn transport(fixed: bool) -> Arc<quinn::TransportConfig> {
    let mut t = quinn::TransportConfig::default();
    t.keep_alive_interval(Some(Duration::from_secs(1)));
    // Uma falha da internet menor que isto só atrasa os avisos. Dada a ligação por caída, o que se disse até a volta não chega: eram 6 s, e uma
    // falha de 8 s perdia mais da metade deles. Vale o menor dos dois lados.
    t.max_idle_timeout(Some(quinn::VarInt::from_u32(15_000).into()));
    // Até a primeira resposta não se sabe o ping. Com o palpite de fábrica (333 ms), cada pacote perdido na entrada custa um segundo ou mais.
    t.initial_rtt(Duration::from_millis(100));
    t.datagram_receive_buffer_size(Some(256 * 1024));
    // Pouca fila de propósito, uns três quadros de uma sala cheia: pose velha na fila vale menos que nada.
    t.datagram_send_buffer_size(12 * 1024);
    t.congestion_controller_factory(Arc::new(crate::pace::Steady::default()));
    t.max_concurrent_uni_streams(0u8.into());
    t.max_concurrent_bidi_streams(1u8.into());
    // 1200 bytes é o mínimo do QUIC e passa nas VPNs; ele descobre sozinho se cabe mais.
    t.initial_mtu(1200);
    if fixed {
        t.mtu_discovery_config(None);
    }
    Arc::new(t)
}

pub fn fingerprint(cert: &[u8]) -> [u8; 32] {
    let d = ring::digest::digest(&ring::digest::SHA256, cert);
    let mut out = [0u8; 32];
    out.copy_from_slice(d.as_ref());
    out
}

/// O certificado de um lado, novo a cada sala.
#[derive(Clone)]
pub struct Identity {
    cert: CertificateDer<'static>,
    key: Vec<u8>,
    pub print: [u8; 32],
}

impl Identity {
    pub fn new() -> Result<Self, PeerError> {
        let made = rcgen::generate_simple_self_signed(vec![SERVER_NAME.to_string()])
            .map_err(|e| PeerError::Internal(e.to_string()))?;
        let cert = made.cert.der().clone();
        Ok(Self {
            print: fingerprint(&cert),
            cert,
            key: made.key_pair.serialize_der(),
        })
    }

    fn key(&self) -> PrivatePkcs8KeyDer<'static> {
        PrivatePkcs8KeyDer::from(self.key.clone())
    }
}

/// A impressão do certificado que o outro lado mostrou.
pub fn shown(connection: &quinn::Connection) -> Option<[u8; 32]> {
    let certs = connection.peer_identity()?;
    let certs = certs.downcast::<Vec<CertificateDer<'static>>>().ok()?;
    certs.first().map(|c| fingerprint(c))
}

/// Os ajustes do QUIC da sala.
pub fn endpoint() -> quinn::EndpointConfig {
    let mut config = quinn::EndpointConfig::default();
    // Com o bit fixo sempre ligado, dá para separar os pacotes do QUIC dos da sala (reach.rs).
    config.grease_quic_bit(false);
    config
}

pub fn server(me: &Identity, fixed: bool) -> Result<quinn::ServerConfig, PeerError> {
    let internal = |e: &dyn std::fmt::Display| PeerError::Internal(e.to_string());
    let provider = provider();
    let mut tls = rustls::ServerConfig::builder_with_provider(provider.clone())
        .with_protocol_versions(&[&rustls::version::TLS13])
        .map_err(|e| internal(&e))?
        .with_client_cert_verifier(Arc::new(AnyGuest { provider }))
        .with_single_cert(vec![me.cert.clone()], me.key().into())
        .map_err(|e| internal(&e))?;
    tls.alpn_protocols = vec![ALPN.to_vec()];
    let mut config = quinn::ServerConfig::with_crypto(Arc::new(
        QuicServerConfig::try_from(tls).map_err(|e| internal(&e))?,
    ));
    config.transport_config(transport(fixed));
    Ok(config)
}

pub fn client(
    fingerprint: [u8; 32],
    me: &Identity,
    fixed: bool,
) -> Result<quinn::ClientConfig, PeerError> {
    let internal = |e: &dyn std::fmt::Display| PeerError::Internal(e.to_string());
    let provider = provider();
    let mut tls = rustls::ClientConfig::builder_with_provider(provider.clone())
        .with_protocol_versions(&[&rustls::version::TLS13])
        .map_err(|e| internal(&e))?
        .dangerous()
        .with_custom_certificate_verifier(Arc::new(Pinned {
            fingerprint,
            provider,
        }))
        .with_client_auth_cert(vec![me.cert.clone()], me.key().into())
        .map_err(|e| internal(&e))?;
    tls.alpn_protocols = vec![ALPN.to_vec()];
    let mut config = quinn::ClientConfig::new(Arc::new(
        QuicClientConfig::try_from(tls).map_err(|e| internal(&e))?,
    ));
    config.transport_config(transport(fixed));
    Ok(config)
}

/// Aceita um único certificado: o do convite. As assinaturas do aperto de mão continuam conferidas.
#[derive(Debug)]
struct Pinned {
    fingerprint: [u8; 32],
    provider: Arc<CryptoProvider>,
}

impl ServerCertVerifier for Pinned {
    fn verify_server_cert(
        &self,
        end_entity: &CertificateDer<'_>,
        _intermediates: &[CertificateDer<'_>],
        _server_name: &ServerName<'_>,
        _ocsp: &[u8],
        _now: UnixTime,
    ) -> Result<ServerCertVerified, rustls::Error> {
        if fingerprint(end_entity) == self.fingerprint {
            Ok(ServerCertVerified::assertion())
        } else {
            Err(rustls::Error::General("o host não é o do convite".into()))
        }
    }

    fn verify_tls12_signature(
        &self,
        message: &[u8],
        cert: &CertificateDer<'_>,
        dss: &DigitallySignedStruct,
    ) -> Result<HandshakeSignatureValid, rustls::Error> {
        verify_tls12_signature(
            message,
            cert,
            dss,
            &self.provider.signature_verification_algorithms,
        )
    }

    fn verify_tls13_signature(
        &self,
        message: &[u8],
        cert: &CertificateDer<'_>,
        dss: &DigitallySignedStruct,
    ) -> Result<HandshakeSignatureValid, rustls::Error> {
        verify_tls13_signature(
            message,
            cert,
            dss,
            &self.provider.signature_verification_algorithms,
        )
    }

    fn supported_verify_schemes(&self) -> Vec<SignatureScheme> {
        self.provider
            .signature_verification_algorithms
            .supported_schemes()
    }
}

/// Pede um certificado a quem entra, mas não exige nem julga: a sala compara a impressão dele quando sabe qual esperar.
#[derive(Debug)]
struct AnyGuest {
    provider: Arc<CryptoProvider>,
}

impl ClientCertVerifier for AnyGuest {
    fn root_hint_subjects(&self) -> &[DistinguishedName] {
        &[]
    }

    fn client_auth_mandatory(&self) -> bool {
        false
    }

    fn verify_client_cert(
        &self,
        _end_entity: &CertificateDer<'_>,
        _intermediates: &[CertificateDer<'_>],
        _now: UnixTime,
    ) -> Result<ClientCertVerified, rustls::Error> {
        Ok(ClientCertVerified::assertion())
    }

    fn verify_tls12_signature(
        &self,
        message: &[u8],
        cert: &CertificateDer<'_>,
        dss: &DigitallySignedStruct,
    ) -> Result<HandshakeSignatureValid, rustls::Error> {
        let known = &self.provider.signature_verification_algorithms;
        verify_tls12_signature(message, cert, dss, known)
    }

    fn verify_tls13_signature(
        &self,
        message: &[u8],
        cert: &CertificateDer<'_>,
        dss: &DigitallySignedStruct,
    ) -> Result<HandshakeSignatureValid, rustls::Error> {
        let known = &self.provider.signature_verification_algorithms;
        verify_tls13_signature(message, cert, dss, known)
    }

    fn supported_verify_schemes(&self) -> Vec<SignatureScheme> {
        self.provider
            .signature_verification_algorithms
            .supported_schemes()
    }
}
