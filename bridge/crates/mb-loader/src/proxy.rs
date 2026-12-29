//! Dados da proxy DLL (a DLL em si é o crate `mb-proxy`) e aviso de proxies de outros mods.
//!
//! Várias DLLs do sistema são procuradas primeiro na pasta do executável. Uma DLL nossa com o mesmo nome é carregada
//! no lugar e repassa tudo para a verdadeira por **exports encaminhados**: na tabela de exports, em vez de um
//! endereço, vai o texto `<caminho da DLL verdadeira>.<função>`, e o próprio Windows resolve.
//!
//! Vantagens sobre `LoadLibrary` + `GetProcAddress` nossos: não há código no caminho das chamadas, nada roda no
//! `DllMain` para isso, quem pede o endereço recebe o da função verdadeira (outros ganchos continuam funcionando) e um
//! export que falta nesta versão do Windows só falha se alguém o pedir, como na DLL original.

use std::path::Path;

use crate::pe::{Export, Pe};

/// `System32` por um caminho que não depende da letra nem do nome da pasta do Windows, porque o texto do export é
/// gravado na compilação.
const SYSTEM32: &str = r"\\.\GLOBALROOT\SystemRoot\System32";
/// O mesmo para um jogo de 32 bits. Por este caminho o Windows não troca uma pasta pela outra sozinho.
const SYSTEM32_OF_32_BITS: &str = r"\\.\GLOBALROOT\SystemRoot\SysWOW64";

/// DLL do sistema imitada pela proxy.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ProxySpec {
    /// Nome do arquivo, com extensão (ex.: `hid.dll`).
    pub dll: String,
    pub exports: Vec<Export>,
}

impl ProxySpec {
    /// Lê a lista de exports: uma linha `<número> <nome>` por função, ou só o número se ela não tiver nome.
    /// `#` começa um comentário.
    pub fn parse(dll: &str, list: &str) -> Result<Self, String> {
        let mut exports = Vec::new();
        for (n, line) in list.lines().enumerate() {
            let line = line.split('#').next().unwrap_or_default().trim();
            if line.is_empty() {
                continue;
            }
            let mut parts = line.split_whitespace();
            let ordinal = parts
                .next()
                .and_then(|o| o.parse().ok())
                .ok_or_else(|| format!("linha {}: esperado <número> <nome>", n + 1))?;
            exports.push(Export {
                ordinal,
                name: parts.next().map(str::to_string),
            });
        }
        if exports.is_empty() {
            return Err(format!("nenhum export na lista de {dll}"));
        }
        Ok(Self {
            dll: dll.to_string(),
            exports,
        })
    }

    /// Monta a partir da DLL verdadeira.
    pub fn from_dll(dll: &str, bytes: &[u8]) -> Result<Self, String> {
        let exports = Pe::parse(bytes)
            .map_err(|e| format!("{dll}: {e}"))?
            .exports();
        if exports.is_empty() {
            return Err(format!("{dll} não exporta nada"));
        }
        Ok(Self {
            dll: dll.to_string(),
            exports,
        })
    }

    /// O inverso de [`ProxySpec::parse`].
    pub fn to_list(&self) -> String {
        let mut list = String::new();
        for e in &self.exports {
            list.push_str(
                format!("{} {}", e.ordinal, e.name.as_deref().unwrap_or_default()).trim_end(),
            );
            list.push('\n');
        }
        list
    }

    /// Diretivas `/EXPORT` do `link.exe`, uma por função, encaminhando para a DLL do `System32` do jogo de `bits` (32 ou 64).
    ///
    /// Têm de ir na seção `.drectve` de um objeto: na linha de comando e no `.def`, o `link.exe` procura a função
    /// encaminhada entre os símbolos locais e falha.
    pub fn link_directives(&self, bits: u32) -> String {
        let folder = if bits == 32 {
            SYSTEM32_OF_32_BITS
        } else {
            SYSTEM32
        };
        self.exports
            .iter()
            .map(|e| match &e.name {
                Some(name) => format!(
                    r" /EXPORT:{name}={folder}\{}.{name},@{}",
                    self.dll, e.ordinal
                ),
                None => format!(
                    r" /EXPORT:ordinal{0}={folder}\{1}.#{0},@{0},NONAME",
                    e.ordinal, self.dll
                ),
            })
            .collect()
    }
}

/// Proxy de outro mod na pasta do jogo.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ForeignProxy {
    /// Nome do arquivo.
    pub file: String,
    /// Quem diz ser (descrição e empresa gravadas no arquivo).
    pub description: String,
}

/// Procura em `dir` DLLs de outros autores que se passam por DLLs do `System32`.
///
/// Ter o mesmo nome não basta: jogos trazem cópias legítimas (`dbghelp.dll` da Microsoft) e bibliotecas homônimas
/// (`icuuc.dll`). Conta como proxy a que não é da Microsoft **e** exporta pelo menos metade das funções da original.
/// `own` é o nome da nossa.
pub fn foreign_proxies(dir: &Path, system32: &Path, own: &str) -> Vec<ForeignProxy> {
    let Ok(entries) = std::fs::read_dir(dir) else {
        return Vec::new();
    };
    let mut found: Vec<ForeignProxy> = entries
        .flatten()
        .filter_map(|entry| {
            let file = entry.file_name().into_string().ok()?;
            let is_dll = Path::new(&file)
                .extension()
                .is_some_and(|e| e.eq_ignore_ascii_case("dll"));
            if !is_dll || file.eq_ignore_ascii_case(own) {
                return None;
            }
            let original = std::fs::read(system32.join(&file)).ok()?;
            let bytes = std::fs::read(entry.path()).ok()?;
            let pe = Pe::parse(&bytes).ok()?;
            let version = pe.version().unwrap_or_default();
            if version.company.starts_with("Microsoft")
                || !imitates(&pe, &Pe::parse(&original).ok()?)
            {
                return None;
            }
            let description = match (version.description.as_str(), version.company.as_str()) {
                ("", "") => "autor desconhecido".to_string(),
                (d, "") => d.to_string(),
                ("", c) => c.to_string(),
                (d, c) => format!("{d} ({c})"),
            };
            Some(ForeignProxy { file, description })
        })
        .collect();
    found.sort_by(|a, b| a.file.cmp(&b.file));
    found
}

fn imitates(candidate: &Pe<'_>, original: &Pe<'_>) -> bool {
    let theirs: std::collections::HashSet<String> = candidate
        .exports()
        .into_iter()
        .filter_map(|e| e.name)
        .collect();
    let system: Vec<String> = original
        .exports()
        .into_iter()
        .filter_map(|e| e.name)
        .collect();
    let shared = system.iter().filter(|n| theirs.contains(*n)).count();
    shared > 0 && shared * 2 >= system.len()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn list_round_trip_and_link_directives() {
        let list = "# hid\n1 HidD_FlushQueue\n\n7\n";
        let spec = ProxySpec::parse("hid.dll", list).unwrap();
        assert_eq!(spec.exports.len(), 2);
        assert_eq!(ProxySpec::parse("hid.dll", &spec.to_list()).unwrap(), spec);
        assert_eq!(
            spec.link_directives(64),
            concat!(
                r" /EXPORT:HidD_FlushQueue=\\.\GLOBALROOT\SystemRoot\System32\hid.dll.HidD_FlushQueue,@1",
                r" /EXPORT:ordinal7=\\.\GLOBALROOT\SystemRoot\System32\hid.dll.#7,@7,NONAME",
            )
        );
        assert!(
            spec.link_directives(32).starts_with(
                r" /EXPORT:HidD_FlushQueue=\\.\GLOBALROOT\SystemRoot\SysWOW64\hid.dll."
            )
        );
    }

    #[test]
    fn bad_lists_are_refused() {
        assert!(ProxySpec::parse("x.dll", "# nada\n").is_err());
        assert!(ProxySpec::parse("x.dll", "Nome 1\n").is_err());
    }
}
