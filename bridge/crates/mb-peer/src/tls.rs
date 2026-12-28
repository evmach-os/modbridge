//! Identidade da sala: certificado novo a cada sala; o convidado só aceita o que está no convite.

use std::sync::Arc;
use std::time::Duration;

use quinn::crypto::rustls::{QuicClientConfig, QuicServerConfig};
use rustls::client::danger::{HandshakeSignatureValid, ServerCertVerified, ServerCertVerifier};
use rustls::crypto::{CryptoProvider, verify_tls12_signature, verify_tls13_signature};
use rustls::pki_types::{CertificateDer, PrivatePkcs8KeyDer, ServerName, UnixTime};
use rustls::{DigitallySignedStruct, SignatureScheme};

use crate::PeerError;

const ALPN: &[u8] = b"modbridge-coop/1";
/// O nome no certificado (a identidade de verdade é a impressão digital).
pub const SERVER_NAME: &str = "modbridge.coop";

/// O ring, e não o aws-lc: este último pede o NASM para compilar no Windows. Falta nele só a troca de chaves pós-quântica.
#[allow(deprecated)]
fn provider() -> Arc<CryptoProvider> {
    Arc::new(rustls::crypto::ring::default_provider())
}

fn transport() -> Arc<quinn::TransportConfig> {
    let mut t = quinn::TransportConfig::default();
    t.keep_alive_interval(Some(Duration::from_secs(1)));
    t.max_idle_timeout(Some(quinn::VarInt::from_u32(6_000).into()));
    t.datagram_receive_buffer_size(Some(256 * 1024));
    // Pouca fila de propósito, uns três quadros de uma sala cheia: pose velha na fila vale menos que nada.
    t.datagram_send_buffer_size(12 * 1024);
    t.congestion_controller_factory(Arc::new(crate::pace::Steady::default()));
    t.max_concurrent_uni_streams(0u8.into());
    t.max_concurrent_bidi_streams(1u8.into());
    // 1200 bytes é o mínimo do QUIC e passa nas VPNs; ele descobre sozinho se cabe mais.
    t.initial_mtu(1200);
    Arc::new(t)
}

pub fn fingerprint(cert: &[u8]) -> [u8; 32] {
    let d = ring::digest::digest(&ring::digest::SHA256, cert);
    let mut out = [0u8; 32];
    out.copy_from_slice(d.as_ref());
    out
}

pub fn server() -> Result<(quinn::ServerConfig, [u8; 32]), PeerError> {
    let internal = |e: &dyn std::fmt::Display| PeerError::Internal(e.to_string());
    let made = rcgen::generate_simple_self_signed(vec![SERVER_NAME.to_string()])
        .map_err(|e| internal(&e))?;
    let cert = made.cert.der().clone();
    let print = fingerprint(&cert);
    let key = PrivatePkcs8KeyDer::from(made.key_pair.serialize_der());
    let mut tls = rustls::ServerConfig::builder_with_provider(provider())
        .with_protocol_versions(&[&rustls::version::TLS13])
        .map_err(|e| internal(&e))?
        .with_no_client_auth()
        .with_single_cert(vec![cert], key.into())
        .map_err(|e| internal(&e))?;
    tls.alpn_protocols = vec![ALPN.to_vec()];
    let mut config = quinn::ServerConfig::with_crypto(Arc::new(
        QuicServerConfig::try_from(tls).map_err(|e| internal(&e))?,
    ));
    config.transport_config(transport());
    Ok((config, print))
}

pub fn client(fingerprint: [u8; 32]) -> Result<quinn::ClientConfig, PeerError> {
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
        .with_no_client_auth();
    tls.alpn_protocols = vec![ALPN.to_vec()];
    let mut config = quinn::ClientConfig::new(Arc::new(
        QuicClientConfig::try_from(tls).map_err(|e| internal(&e))?,
    ));
    config.transport_config(transport());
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
