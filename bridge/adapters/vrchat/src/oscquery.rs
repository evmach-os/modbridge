//! OSCQuery (<https://github.com/Vidvox/OSCQueryProposal>, VRChat 2023.3.1+):
//!
//! - **servidor HTTP/1.1 mínimo** (tokio, sem dependências extras) que responde a árvore de
//!   endereços do bridge (`GET /`, com o contêiner `/avatar` — é o que faz o VRChat mandar
//!   `/avatar/change` e `/avatar/parameters/*` para nós) e o `HOST_INFO` (`GET /?HOST_INFO`);
//! - **anúncio mDNS** (`mdns-sd`) dos serviços `_osc._udp.local.` (porta UDP de recebimento) e
//!   `_oscjson._tcp.local.` (porta HTTP), com a instância `ModBridge-<pid>`;
//! - **procura** do OSCQuery do VRChat (`VRChat-Client-*` em `_oscjson._tcp`) e leitura da
//!   árvore `/avatar` para saber o avatar atual e os tipos/acesso dos parâmetros;
//! - um cliente HTTP mínimo ([`http_get`]) usado nessa leitura e nos testes.

use std::collections::HashMap;
use std::io;
use std::net::{IpAddr, Ipv4Addr, SocketAddr};
use std::sync::Arc;
use std::time::Duration;

use mb_proto::v1::Value;
use mdns_sd::{ServiceDaemon, ServiceEvent, ServiceInfo};
use serde_json::{Map, Value as Json, json};
use tokio::io::{AsyncReadExt, AsyncWriteExt};
use tokio::net::{TcpListener, TcpStream};
use tokio::sync::mpsc;
use tokio::task::JoinHandle;
use tokio_util::sync::CancellationToken;
use tracing::{debug, info};

use crate::osc::{AVATAR_PARAMETERS_PREFIX, ParamKind};
use crate::state::TreeParam;

/// Tipo mDNS do serviço OSC (UDP).
pub const OSC_SERVICE_TYPE: &str = "_osc._udp.local.";
/// Tipo mDNS do serviço OSCQuery (HTTP).
pub const OSCJSON_SERVICE_TYPE: &str = "_oscjson._tcp.local.";
/// Prefixo das instâncias anunciadas pelo VRChat.
pub const VRCHAT_INSTANCE_PREFIX: &str = "VRChat-Client-";

const MAX_REQUEST_HEAD: usize = 16 * 1024;
const MAX_RESPONSE: usize = 8 * 1024 * 1024;
const REQUEST_TIMEOUT: Duration = Duration::from_secs(5);

/// Árvore de endereços do bridge: só o contêiner `/avatar` (com `change` e `parameters`), que é
/// o que o VRChat procura para decidir mandar os dados do avatar (ACCESS 2 = só escrita: o
/// VRChat escreve, nós recebemos).
pub fn root_tree() -> Json {
    json!({
        "DESCRIPTION": "ModBridge (adaptador VRChat)",
        "FULL_PATH": "/",
        "ACCESS": 0,
        "CONTENTS": {
            "avatar": {
                "DESCRIPTION": "dados do avatar local (o VRChat manda; o ModBridge recebe)",
                "FULL_PATH": "/avatar",
                "ACCESS": 0,
                "CONTENTS": {
                    "change": {
                        "DESCRIPTION": "id do avatar ao trocar",
                        "FULL_PATH": "/avatar/change",
                        "ACCESS": 2,
                        "TYPE": "s"
                    },
                    "parameters": {
                        "DESCRIPTION": "parâmetros do avatar",
                        "FULL_PATH": "/avatar/parameters",
                        "ACCESS": 0,
                        "CONTENTS": {}
                    }
                }
            }
        }
    })
}

/// `HOST_INFO` do bridge.
pub fn host_info(name: &str, osc_ip: IpAddr, osc_port: u16) -> Json {
    json!({
        "NAME": name,
        "EXTENSIONS": {
            "ACCESS": true,
            "CLIPMODE": false,
            "RANGE": false,
            "TYPE": true,
            "VALUE": false,
            "DESCRIPTION": true
        },
        "OSC_IP": osc_ip.to_string(),
        "OSC_PORT": osc_port,
        "OSC_TRANSPORT": "UDP"
    })
}

/// Resposta HTTP montada por [`handle_request`].
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct HttpReply {
    /// Código HTTP.
    pub status: u16,
    /// `Content-Type`.
    pub content_type: &'static str,
    /// Corpo.
    pub body: String,
    /// Pedido `HEAD` (sem corpo).
    pub head_only: bool,
}

impl HttpReply {
    fn json(body: &Json) -> Self {
        Self {
            status: 200,
            content_type: "application/json",
            body: body.to_string(),
            head_only: false,
        }
    }

    fn text(status: u16, body: &str) -> Self {
        Self {
            status,
            content_type: "text/plain; charset=utf-8",
            body: body.to_string(),
            head_only: false,
        }
    }

    /// Bytes da resposta (HTTP/1.1, `Connection: close`).
    pub fn to_bytes(&self) -> Vec<u8> {
        let mut head = format!(
            "HTTP/1.1 {} {}\r\n",
            self.status,
            reason_phrase(self.status)
        );
        if self.status != 204 {
            head.push_str(&format!(
                "Content-Type: {}\r\nContent-Length: {}\r\n",
                self.content_type,
                self.body.len()
            ));
        }
        head.push_str("Cache-Control: no-cache\r\nConnection: close\r\n\r\n");
        let mut out = head.into_bytes();
        if !self.head_only && self.status != 204 {
            out.extend_from_slice(self.body.as_bytes());
        }
        out
    }
}

fn reason_phrase(status: u16) -> &'static str {
    match status {
        200 => "OK",
        204 => "No Content",
        400 => "Bad Request",
        404 => "Not Found",
        405 => "Method Not Allowed",
        _ => "Error",
    }
}

/// Responde um pedido HTTP (cabeçalho completo, até a linha vazia).
pub fn handle_request(head: &str, tree: &Json, host_info: &Json) -> HttpReply {
    let line = head.lines().next().unwrap_or("");
    let mut parts = line.split_whitespace();
    let method = parts.next().unwrap_or("");
    let target = parts.next().unwrap_or("");
    let head_only = method.eq_ignore_ascii_case("HEAD");
    if !method.eq_ignore_ascii_case("GET") && !head_only {
        return HttpReply::text(405, "só GET");
    }
    if target.is_empty() {
        return HttpReply::text(400, "pedido sem caminho");
    }
    let mut reply = route(target, tree, host_info);
    reply.head_only = head_only;
    reply
}

/// Resolve o alvo de um `GET` (`/caminho?ATRIBUTO`).
pub fn route(target: &str, tree: &Json, host_info: &Json) -> HttpReply {
    // Forma absoluta (`http://host:porta/caminho`).
    let target = match target.find("://") {
        Some(i) => {
            let rest = &target[i + 3..];
            match rest.find('/') {
                Some(j) => &rest[j..],
                None => "/",
            }
        }
        None => target,
    };
    let target = target.split('#').next().unwrap_or("");
    let (path, query) = target.split_once('?').unwrap_or((target, ""));
    let attributes: Vec<&str> = query
        .split('&')
        .map(|q| q.split('=').next().unwrap_or("").trim())
        .filter(|q| !q.is_empty())
        .collect();
    if attributes
        .iter()
        .any(|a| a.eq_ignore_ascii_case("HOST_INFO"))
    {
        return HttpReply::json(host_info);
    }
    let Some(node) = find_node(tree, path) else {
        return HttpReply::text(404, "OSC Path not found");
    };
    let Some(attr) = attributes.first() else {
        return HttpReply::json(node);
    };
    let key = attr.to_ascii_uppercase();
    match node.get(&key) {
        Some(v) => {
            let mut m = Map::new();
            m.insert(key, v.clone());
            HttpReply::json(&Json::Object(m))
        }
        None => HttpReply::text(204, ""),
    }
}

fn find_node<'a>(tree: &'a Json, path: &str) -> Option<&'a Json> {
    let mut node = tree;
    for segment in path.split('/').filter(|s| !s.is_empty()) {
        node = node.get("CONTENTS")?.get(segment)?;
    }
    Some(node)
}

fn find_header_end(buf: &[u8]) -> Option<usize> {
    buf.windows(4).position(|w| w == b"\r\n\r\n").map(|p| p + 4)
}

struct Pages {
    tree: Json,
    host_info: Json,
}

/// Servidor HTTP do OSCQuery do bridge.
#[derive(Debug)]
pub struct OscQueryHttp {
    local_addr: SocketAddr,
    cancel: CancellationToken,
    task: Option<JoinHandle<()>>,
}

impl OscQueryHttp {
    /// Abre o servidor em `bind` (porta 0 = escolhida pelo sistema). `name` vai em
    /// `HOST_INFO.NAME`; `osc_addr` é onde o bridge recebe OSC (IP não especificado vira
    /// `127.0.0.1` no `HOST_INFO`).
    pub async fn start(bind: SocketAddr, name: &str, osc_addr: SocketAddr) -> io::Result<Self> {
        let listener = TcpListener::bind(bind).await?;
        let local_addr = listener.local_addr()?;
        let osc_ip = if osc_addr.ip().is_unspecified() {
            IpAddr::V4(Ipv4Addr::LOCALHOST)
        } else {
            osc_addr.ip()
        };
        let pages = Arc::new(Pages {
            tree: root_tree(),
            host_info: host_info(name, osc_ip, osc_addr.port()),
        });
        let cancel = CancellationToken::new();
        let task = tokio::spawn(serve(listener, pages, cancel.clone()));
        debug!(addr = %local_addr, "servidor OSCQuery (HTTP) aberto");
        Ok(Self {
            local_addr,
            cancel,
            task: Some(task),
        })
    }

    /// Endereço real do servidor.
    pub fn local_addr(&self) -> SocketAddr {
        self.local_addr
    }

    /// Fecha o servidor.
    pub async fn stop(mut self) {
        self.cancel.cancel();
        if let Some(task) = self.task.take() {
            let _ = task.await;
        }
    }
}

impl Drop for OscQueryHttp {
    fn drop(&mut self) {
        self.cancel.cancel();
    }
}

async fn serve(listener: TcpListener, pages: Arc<Pages>, cancel: CancellationToken) {
    loop {
        tokio::select! {
            _ = cancel.cancelled() => break,
            accepted = listener.accept() => {
                match accepted {
                    Ok((stream, peer)) => {
                        let pages = pages.clone();
                        tokio::spawn(async move {
                            if let Err(e) = handle_connection(stream, &pages).await {
                                debug!(%peer, error = %e, "OSCQuery: conexão HTTP com erro");
                            }
                        });
                    }
                    Err(e) => {
                        debug!(error = %e, "OSCQuery: accept falhou");
                        tokio::time::sleep(Duration::from_millis(50)).await;
                    }
                }
            }
        }
    }
}

async fn handle_connection(mut stream: TcpStream, pages: &Pages) -> io::Result<()> {
    let head = match tokio::time::timeout(REQUEST_TIMEOUT, read_head(&mut stream)).await {
        Ok(r) => r?,
        Err(_) => {
            return Err(io::Error::new(
                io::ErrorKind::TimedOut,
                "cabeçalho HTTP não chegou a tempo",
            ));
        }
    };
    let reply = handle_request(&head, &pages.tree, &pages.host_info);
    stream.write_all(&reply.to_bytes()).await?;
    stream.flush().await?;
    let _ = stream.shutdown().await;
    Ok(())
}

async fn read_head(stream: &mut TcpStream) -> io::Result<String> {
    let mut buf: Vec<u8> = Vec::with_capacity(1024);
    let mut chunk = [0u8; 1024];
    loop {
        let n = stream.read(&mut chunk).await?;
        if n == 0 {
            return Err(io::Error::new(
                io::ErrorKind::UnexpectedEof,
                "conexão fechada antes do fim do cabeçalho",
            ));
        }
        buf.extend_from_slice(&chunk[..n]);
        if let Some(end) = find_header_end(&buf) {
            buf.truncate(end);
            return Ok(String::from_utf8_lossy(&buf).into_owned());
        }
        if buf.len() > MAX_REQUEST_HEAD {
            return Err(io::Error::new(
                io::ErrorKind::InvalidData,
                "cabeçalho HTTP grande demais",
            ));
        }
    }
}

/// `GET` HTTP/1.1 mínimo (sem TLS, `Connection: close`). Devolve `(status, corpo)`. Entende
/// `Content-Length`, `Transfer-Encoding: chunked` e corpo até o fim da conexão.
pub async fn http_get(
    addr: SocketAddr,
    path: &str,
    timeout: Duration,
) -> io::Result<(u16, String)> {
    match tokio::time::timeout(timeout, http_get_inner(addr, path)).await {
        Ok(r) => r,
        Err(_) => Err(io::Error::new(
            io::ErrorKind::TimedOut,
            format!(
                "GET {path} em {addr}: sem resposta em {} ms",
                timeout.as_millis()
            ),
        )),
    }
}

async fn http_get_inner(addr: SocketAddr, path: &str) -> io::Result<(u16, String)> {
    let mut stream = TcpStream::connect(addr).await?;
    let path = if path.is_empty() { "/" } else { path };
    let request = format!(
        "GET {path} HTTP/1.1\r\nHost: {addr}\r\nAccept: application/json\r\nConnection: close\r\n\r\n"
    );
    stream.write_all(request.as_bytes()).await?;
    let mut buf: Vec<u8> = Vec::new();
    let mut chunk = [0u8; 4096];
    loop {
        let n = stream.read(&mut chunk).await?;
        if n == 0 {
            break;
        }
        buf.extend_from_slice(&chunk[..n]);
        if let Some(done) = parse_response(&buf, false) {
            return done;
        }
        if buf.len() > MAX_RESPONSE {
            return Err(io::Error::new(
                io::ErrorKind::InvalidData,
                "resposta HTTP grande demais",
            ));
        }
    }
    parse_response(&buf, true).unwrap_or_else(|| {
        Err(io::Error::new(
            io::ErrorKind::UnexpectedEof,
            "resposta HTTP incompleta",
        ))
    })
}

/// `Some` quando a resposta está completa (ou, com `eof`, quando não vem mais nada).
fn parse_response(buf: &[u8], eof: bool) -> Option<io::Result<(u16, String)>> {
    let Some(end) = find_header_end(buf) else {
        return eof.then(|| {
            Err(io::Error::new(
                io::ErrorKind::UnexpectedEof,
                "resposta HTTP sem cabeçalho completo",
            ))
        });
    };
    let head = String::from_utf8_lossy(&buf[..end]);
    let mut lines = head.split("\r\n");
    let status_line = lines.next().unwrap_or("");
    let Some(status) = status_line
        .split_whitespace()
        .nth(1)
        .and_then(|s| s.parse::<u16>().ok())
    else {
        return Some(Err(io::Error::new(
            io::ErrorKind::InvalidData,
            format!("linha de status HTTP inválida: {status_line}"),
        )));
    };
    let mut content_length: Option<usize> = None;
    let mut chunked = false;
    for line in lines {
        if let Some((k, v)) = line.split_once(':') {
            let k = k.trim();
            if k.eq_ignore_ascii_case("content-length") {
                content_length = v.trim().parse::<usize>().ok();
            } else if k.eq_ignore_ascii_case("transfer-encoding")
                && v.to_ascii_lowercase().contains("chunked")
            {
                chunked = true;
            }
        }
    }
    let body = &buf[end..];
    if chunked {
        return match decode_chunked(body) {
            Some(b) => Some(Ok((status, String::from_utf8_lossy(&b).into_owned()))),
            None => eof.then(|| {
                Err(io::Error::new(
                    io::ErrorKind::UnexpectedEof,
                    "corpo HTTP (chunked) incompleto",
                ))
            }),
        };
    }
    if let Some(len) = content_length {
        if body.len() >= len {
            return Some(Ok((
                status,
                String::from_utf8_lossy(&body[..len]).into_owned(),
            )));
        }
        return eof.then(|| {
            Err(io::Error::new(
                io::ErrorKind::UnexpectedEof,
                "corpo HTTP incompleto",
            ))
        });
    }
    if status == 204 || status == 304 {
        return Some(Ok((status, String::new())));
    }
    eof.then(|| Ok((status, String::from_utf8_lossy(body).into_owned())))
}

/// Decodifica `Transfer-Encoding: chunked`; `None` se ainda não chegou o pedaço final.
fn decode_chunked(mut body: &[u8]) -> Option<Vec<u8>> {
    let mut out = Vec::new();
    loop {
        let line_end = body.windows(2).position(|w| w == b"\r\n")?;
        let size_text = std::str::from_utf8(&body[..line_end]).ok()?;
        let size_text = size_text.split(';').next().unwrap_or("").trim();
        let size = usize::from_str_radix(size_text, 16).ok()?;
        body = &body[line_end + 2..];
        if size == 0 {
            return Some(out);
        }
        if body.len() < size + 2 {
            return None;
        }
        out.extend_from_slice(&body[..size]);
        body = &body[size + 2..];
    }
}

/// Lê, da árvore OSCQuery do VRChat (nó `/avatar` ou a raiz), o id do avatar atual
/// (`/avatar/change`) e os parâmetros (`/avatar/parameters/...`, com `TYPE`, `ACCESS`, `VALUE`).
/// Nomes com `/` (ex.: `Go/Float`) aparecem como contêineres aninhados; o nome vem do
/// `FULL_PATH`.
pub(crate) fn parse_vrchat_avatar(node: &Json) -> (Option<String>, Vec<TreeParam>) {
    let mut avatar_id = None;
    let mut params = Vec::new();
    walk(node, &mut avatar_id, &mut params, 0);
    params.sort_by(|a, b| a.name.cmp(&b.name));
    (avatar_id, params)
}

fn walk(node: &Json, avatar_id: &mut Option<String>, params: &mut Vec<TreeParam>, depth: usize) {
    if depth > 32 {
        return;
    }
    let full_path = node.get("FULL_PATH").and_then(Json::as_str).unwrap_or("");
    let ty = node.get("TYPE").and_then(Json::as_str);
    if full_path == "/avatar/change" {
        if let Some(id) = first_value(node).and_then(Json::as_str) {
            if !id.is_empty() {
                *avatar_id = Some(id.to_string());
            }
        }
    } else if let (Some(name), Some(ty)) = (full_path.strip_prefix(AVATAR_PARAMETERS_PREFIX), ty) {
        if !name.is_empty() {
            let kind = ParamKind::from_type_tag(ty);
            let readonly = node.get("ACCESS").and_then(Json::as_u64) == Some(1);
            let value = kind.and_then(|k| first_value(node).and_then(|v| json_to_value(v, k)));
            params.push(TreeParam {
                name: name.to_string(),
                kind,
                readonly,
                value,
            });
        }
    }
    if let Some(contents) = node.get("CONTENTS").and_then(Json::as_object) {
        for child in contents.values() {
            walk(child, avatar_id, params, depth + 1);
        }
    }
}

fn first_value(node: &Json) -> Option<&Json> {
    node.get("VALUE")
        .and_then(Json::as_array)
        .and_then(|a| a.first())
}

fn json_to_value(v: &Json, kind: ParamKind) -> Option<Value> {
    match kind {
        ParamKind::Bool => v
            .as_bool()
            .or_else(|| v.as_f64().map(|f| f != 0.0))
            .map(Value::bool),
        ParamKind::Int => v
            .as_i64()
            .or_else(|| v.as_f64().map(|f| f.round() as i64))
            .map(Value::int),
        ParamKind::Float => v.as_f64().map(|f| Value::double(f64::from(f as f32))),
    }
}

/// Lê a árvore `/avatar` do OSCQuery do VRChat, tentando os endereços em ordem (o VRChat no
/// Windows só atende `127.0.0.1`). Devolve o endereço que respondeu, o id do avatar e os
/// parâmetros.
pub(crate) async fn fetch_vrchat_avatar(
    addrs: &[SocketAddr],
    timeout: Duration,
) -> Result<(SocketAddr, Option<String>, Vec<TreeParam>), String> {
    let mut last_err = "nenhum endereço".to_string();
    for addr in addrs {
        match http_get(*addr, "/avatar", timeout).await {
            Ok((200, body)) => match serde_json::from_str::<Json>(&body) {
                Ok(json) => {
                    let (id, params) = parse_vrchat_avatar(&json);
                    return Ok((*addr, id, params));
                }
                Err(e) => last_err = format!("{addr}: JSON inválido: {e}"),
            },
            Ok((status, _)) => last_err = format!("{addr}: HTTP {status}"),
            Err(e) => last_err = format!("{addr}: {e}"),
        }
    }
    Err(last_err)
}

/// Daemon mDNS: anuncia os serviços do bridge e procura o VRChat.
pub(crate) struct Mdns {
    daemon: ServiceDaemon,
    fullnames: Vec<String>,
}

impl std::fmt::Debug for Mdns {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("Mdns")
            .field("fullnames", &self.fullnames)
            .finish()
    }
}

impl Mdns {
    /// Inicia o daemon mDNS (porta 5353, compartilhada).
    pub(crate) fn new() -> Result<Self, String> {
        ServiceDaemon::new()
            .map(|daemon| Self {
                daemon,
                fullnames: Vec::new(),
            })
            .map_err(|e| format!("mDNS indisponível: {e}"))
    }

    /// Anuncia `_osc._udp` (porta OSC) e `_oscjson._tcp` (porta HTTP) com a instância dada. Os
    /// endereços IP são os das interfaces da máquina (atualizados sozinhos).
    pub(crate) fn advertise(
        &mut self,
        instance: &str,
        osc_port: u16,
        http_port: u16,
    ) -> Result<(), String> {
        let host_label: String = instance
            .chars()
            .map(|c| {
                if c.is_ascii_alphanumeric() {
                    c.to_ascii_lowercase()
                } else {
                    '-'
                }
            })
            .collect();
        let host = format!("{host_label}.local.");
        for (ty, port) in [
            (OSC_SERVICE_TYPE, osc_port),
            (OSCJSON_SERVICE_TYPE, http_port),
        ] {
            let info = ServiceInfo::new(
                ty,
                instance,
                &host,
                "",
                port,
                HashMap::<String, String>::new(),
            )
            .map_err(|e| format!("serviço mDNS {ty} inválido: {e}"))?
            .enable_addr_auto();
            let fullname = info.get_fullname().to_string();
            self.daemon
                .register(info)
                .map_err(|e| format!("não foi possível anunciar {fullname}: {e}"))?;
            self.fullnames.push(fullname);
        }
        Ok(())
    }

    /// Procura instâncias `VRChat-Client-*` em `_oscjson._tcp` e manda, para cada uma resolvida,
    /// a lista de endereços HTTP a tentar (`127.0.0.1` primeiro).
    pub(crate) fn browse_vrchat(
        &self,
        tx: mpsc::UnboundedSender<Vec<SocketAddr>>,
        cancel: CancellationToken,
    ) -> Result<(), String> {
        let rx = self
            .daemon
            .browse(OSCJSON_SERVICE_TYPE)
            .map_err(|e| format!("não foi possível procurar {OSCJSON_SERVICE_TYPE}: {e}"))?;
        tokio::spawn(async move {
            loop {
                tokio::select! {
                    _ = cancel.cancelled() => break,
                    event = rx.recv_async() => { match event {
                        Ok(ServiceEvent::ServiceResolved(service)) => {
                            let instance = service.fullname.split('.').next().unwrap_or("").to_string();
                            if !instance.starts_with(VRCHAT_INSTANCE_PREFIX) {
                                continue;
                            }
                            let port = service.port;
                            let mut addrs = vec![SocketAddr::from((Ipv4Addr::LOCALHOST, port))];
                            for ip in service.addresses.iter().map(|a| a.to_ip_addr()) {
                                let candidate = SocketAddr::new(ip, port);
                                if !addrs.contains(&candidate) {
                                    addrs.push(candidate);
                                }
                            }
                            info!(%instance, port, "VRChat: OSCQuery do jogo encontrado por mDNS");
                            if tx.send(addrs).is_err() {
                                break;
                            }
                        }
                        Ok(ServiceEvent::ServiceRemoved(_, fullname)) => {
                            debug!(%fullname, "mDNS: serviço OSCQuery removido");
                        }
                        Ok(_) => {}
                        Err(_) => break,
                    } }
                }
            }
        });
        Ok(())
    }

    /// Retira os anúncios e encerra o daemon.
    pub(crate) fn shutdown(&self) {
        for fullname in &self.fullnames {
            if let Err(e) = self.daemon.unregister(fullname) {
                debug!(%fullname, error = %e, "mDNS: falha ao retirar o anúncio");
            }
        }
        if let Err(e) = self.daemon.shutdown() {
            debug!(error = %e, "mDNS: falha ao encerrar o daemon");
        }
    }
}
