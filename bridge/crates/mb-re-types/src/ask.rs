//! Só para os testes: perguntar coisas ao jogo aberto, por escrito, sem compilar de novo.
//!
//! ```text
//! chainsaw.CharacterManager::get_Instance.getPlayerContextRef.get_HitPoint.get_CurrentHitPoint
//! $jogador.@<HitPoint>k__BackingField          um campo
//! $jogador.*                                    todos os campos
//! via.Application::set_MaxDeltaTime(1.5)        números, true e false
//! $jogador.setPosition([1.0 2.0 3.0])           vetores, separados por espaços
//! $novo = $jogador.get_ID                       guarda para as próximas perguntas do mesmo quadro
//! $jogador.addRef($novo)                        um guardado como argumento
//! $caixa.join(&$arma+0x18, &$peca+0x18)         um valor grande, pelo lugar dele dentro de um guardado
//! $jogador.getItems.#2.get_ItemId               o terceiro de uma lista
//! $copia.new(5, 1)                              refaz um objeto já guardado, pelo construtor dele
//! $nome = "um texto"                           um texto novo do motor
//! $tipo = %chainsaw.ItemID                      o `System.Type` de uma classe
//! ?chainsaw.Gun.onFire                          onde está a função, a partir do começo do executável
//! ?2e70363                                      que função está ali: o jogo só preenche os endereços depois de aberto
//! ```

use std::collections::HashMap;

use mb_loader::memory::{Memory, ProcessMemory, module_base};

use crate::db::{Db, Method, Type};
use crate::engine::Object;

/// Um valor do jogo: o tipo e os bytes.
#[derive(Clone)]
pub struct Value {
    of: Type,
    bytes: [u8; 64],
}

pub struct Asker {
    pub types: Db,
}

#[derive(Clone, Copy)]
enum Arg {
    Whole(u64),
    Real(f32),
    Many([f32; 4]),
}

#[repr(C, align(16))]
struct Out([u8; 256]);

#[repr(C, align(16))]
struct Room([f32; 4]);

impl Value {
    fn word(&self) -> u64 {
        u64::from_le_bytes(std::array::from_fn(|i| self.bytes[i]))
    }
}

/// `nome(1, 2.5)` → o nome e os valores.
fn call<'a>(text: &'a str, known: &HashMap<String, Object>) -> Result<(&'a str, Vec<Arg>), String> {
    let Some((name, args)) = text.strip_suffix(')').and_then(|t| t.split_once('(')) else {
        return Ok((text, Vec::new()));
    };
    let args = args.split(',').map(str::trim).filter(|a| !a.is_empty());
    let args = args.map(|a| match a {
        "true" => Ok(Arg::Whole(1)),
        "false" | "null" => Ok(Arg::Whole(0)),
        a if a.starts_with("&$") => {
            let (name, more) = a[2..].split_once("+0x").ok_or("diga &$nome+0x18")?;
            let more = u64::from_str_radix(more, 16).map_err(|e| format!("{more}: {e}"))?;
            let known = known.get(name).ok_or_else(|| format!("{a}: não há"))?;
            Ok(Arg::Whole(known.expose_provenance() as u64 + more))
        }
        a if a.starts_with('$') => {
            let known = known.get(&a[1..]).ok_or_else(|| format!("{a}: não há"))?;
            Ok(Arg::Whole(known.expose_provenance() as u64))
        }
        a if a.starts_with('[') => {
            let mut all = [0.0; 4];
            let numbers = a.trim_matches(['[', ']']).split_whitespace();
            for (to, n) in all.iter_mut().zip(numbers) {
                *to = n.parse().map_err(|e| format!("{n}: {e}"))?;
            }
            Ok(Arg::Many(all))
        }
        a if a.contains('.') => a.parse().map(Arg::Real).map_err(|e| format!("{a}: {e}")),
        a => match a.strip_prefix("0x") {
            Some(hex) => u64::from_str_radix(hex, 16).ok(),
            None => a.parse::<i64>().ok().map(|v| v as u64),
        }
        .map(Arg::Whole)
        .ok_or_else(|| format!("não entendi {a}")),
    });
    Ok((name, args.collect::<Result<_, _>>()?))
}

/// Corta nos pontos que não estão entre parênteses nem dentro de `<…>`.
fn steps(text: &str) -> Vec<&str> {
    let (mut all, mut start, mut depth) = (Vec::new(), 0, 0);
    for (i, c) in text.char_indices() {
        match c {
            '(' | '<' => depth += 1,
            ')' | '>' => depth -= 1,
            '.' if depth == 0 => {
                all.push(&text[start..i]);
                start = i + 1;
            }
            _ => {}
        }
    }
    all.push(&text[start..]);
    all
}

impl Asker {
    pub fn new(types: Db) -> Self {
        Self { types }
    }

    /// A última função que começa antes deste lugar do executável, e quanto falta para chegar nele.
    fn at(&self, at: u64) -> Option<String> {
        let to = module_base() + at;
        let all = (1..self.types.len() as u32).map(Type);
        let every = all.flat_map(|t| self.types.methods(t).into_iter().map(move |m| (t, m)));
        let from = |m: &Method| m.address.filter(|a| *a <= to);
        let (t, m) = every.max_by_key(|(_, m)| from(m))?;
        let more = to - from(&m)?;
        Some(format!("{}.{} +{more:x}", self.types.name(t)?, m.name))
    }

    /// `known`: os nomes que começam com `$`.
    ///
    /// # Safety
    /// Só dentro de uma etapa do motor, com o ambiente da thread. A pergunta chama o que mandar: é para quem está testando.
    pub unsafe fn ask(
        &self,
        context: Object,
        text: &str,
        known: &HashMap<String, Object>,
    ) -> Result<String, String> {
        // SAFETY: o mesmo contrato.
        unsafe { self.ask_and_keep(context, text, &mut known.clone()) }
    }

    /// Como [`Self::ask`], mas `$nome = pergunta` guarda a resposta em `known`. O objeto só vale até o fim da etapa.
    ///
    /// # Safety
    /// A de [`Self::ask`].
    pub unsafe fn ask_and_keep(
        &self,
        context: Object,
        text: &str,
        known: &mut HashMap<String, Object>,
    ) -> Result<String, String> {
        if let Some((name, text)) = text.strip_prefix('$').and_then(|t| t.split_once(" = ")) {
            // SAFETY: o mesmo contrato.
            let value = unsafe { self.value(context, text, known) }?;
            let at = std::ptr::with_exposed_provenance_mut(value.word() as usize);
            known.insert(name.into(), at);
            return Ok(self.show(&value));
        }
        if let Some(function) = text.strip_prefix('?') {
            if let Ok(at) = u64::from_str_radix(function, 16) {
                return self.at(at).ok_or_else(|| "nenhuma função antes daí".into());
            }
            return self.place(function);
        }
        if let Some(text) = text.strip_suffix(".*") {
            // SAFETY: o mesmo contrato.
            let value = unsafe { self.value(context, text, known) }?;
            return Ok(self.fields(&value));
        }
        // SAFETY: o mesmo contrato.
        let value = unsafe { self.value(context, text, known) }?;
        Ok(self.show(&value))
    }

    unsafe fn value(
        &self,
        context: Object,
        text: &str,
        known: &HashMap<String, Object>,
    ) -> Result<Value, String> {
        let quoted = text.strip_prefix('"').and_then(|t| t.strip_suffix('"'));
        if quoted.is_some() || text.starts_with('%') {
            let words = crate::words::Words::find(&self.types)?;
            let made = match quoted {
                Some(t) => words.text(context, t),
                None => words.class(context, &text[1..]),
            };
            let at = made.ok_or("o motor não fez")?.addr() as u64;
            return self.object(at).ok_or_else(|| "não é um objeto".into());
        }
        let (mut value, rest) = if let Some((of, rest)) = text.split_once("::") {
            let at = self
                .types
                .find(of)
                .ok_or_else(|| format!("não achei {of}"))?;
            let all = steps(rest);
            // SAFETY: contrato desta função.
            (
                unsafe { self.call(context, at, None, all[0], known) }?,
                all[1..].to_vec(),
            )
        } else {
            let all = steps(text);
            let name = all[0].trim_start_matches('$');
            let known = known.get(name).filter(|o| !o.is_null());
            let at = known.ok_or_else(|| format!("${name}: não há"))?.addr() as u64;
            (self.object(at).ok_or("não é um objeto")?, all[1..].to_vec())
        };
        for step in rest {
            if let Some(field) = step.strip_prefix('@') {
                value = self.field(&value, field)?;
                continue;
            }
            let this = self.real(&value)?;
            if let Some(i) = step.strip_prefix('#') {
                let i: usize = i.parse().map_err(|e| format!("{i}: {e}"))?;
                let at = std::ptr::with_exposed_provenance_mut(this.word() as usize);
                let list = self.name(this.of).contains("List`1");
                let all = match list {
                    true => crate::list::objects(at),
                    false => crate::list::array(at),
                };
                let at = all.get(i).ok_or("não há tantos")?.addr() as u64;
                value = self.object(at).ok_or("não é um objeto")?;
                continue;
            }
            // SAFETY: contrato desta função.
            value = unsafe { self.call(context, this.of, Some(&this), step, known) }?;
        }
        Ok(value)
    }

    fn place(&self, function: &str) -> Result<String, String> {
        let (of, name) = function.rsplit_once('.').ok_or("diga Tipo.função")?;
        let at = self
            .types
            .find(of)
            .ok_or_else(|| format!("não achei {of}"))?;
        let all = self.types.methods(at).into_iter();
        let all = all.filter(|m| name == "*" || m.name == name).map(|m| {
            let rva = m.address.map(|a| a - module_base()).unwrap_or(0);
            let params: Vec<_> = m.params.iter().map(|p| self.name(*p)).collect();
            format!("{rva:x} {}({}) v{}", m.name, params.join(", "), m.slot)
        });
        Ok(all.collect::<Vec<_>>().join("\n"))
    }

    fn name(&self, of: Type) -> String {
        self.types.name(of).unwrap_or_default()
    }

    /// Um objeto, com o tipo que ele diz ter.
    fn object(&self, at: u64) -> Option<Value> {
        let of = self
            .types
            .at_record(ProcessMemory.ptr(ProcessMemory.ptr(at)?)?)?;
        let mut bytes = [0; 64];
        bytes[..8].copy_from_slice(&at.to_le_bytes());
        Some(Value { of, bytes })
    }

    fn is_value(&self, of: Type) -> bool {
        let up = self.types.parent(of).map(|p| self.name(p));
        matches!(up.as_deref(), Some("System.ValueType" | "System.Enum"))
    }

    fn real(&self, value: &Value) -> Result<Value, String> {
        if self.is_value(value.of) {
            return Err(format!("{} não é um objeto", self.name(value.of)));
        }
        self.object(value.word())
            .ok_or_else(|| format!("{} nulo", self.name(value.of)))
    }

    fn method(&self, of: Type, name: &str, count: usize) -> Result<Method, String> {
        let mut at = Some(of);
        while let Some(t) = at {
            let mut all = self.types.methods(t).into_iter();
            if let Some(m) = all.find(|m| m.name == name && m.params.len() == count) {
                return Ok(m);
            }
            at = self.types.parent(t);
        }
        Err(format!(
            "{}.{name} com {count} parâmetros: não achei",
            self.name(of)
        ))
    }

    unsafe fn call(
        &self,
        context: Object,
        of: Type,
        this: Option<&Value>,
        text: &str,
        known: &HashMap<String, Object>,
    ) -> Result<Value, String> {
        let (name, args) = call(text, known)?;
        let name = if name == "new" { ".ctor" } else { name };
        let method = self.method(of, name, args.len())?;
        let at = method
            .address
            .ok_or_else(|| format!("{name}: sem código"))? as usize;
        let returns = self.name(method.returns);
        let big =
            self.is_value(method.returns) && !small(&returns) && !self.is_enum(method.returns);
        let mut out = Out([0; 256]);
        // O que vai antes: o lugar da resposta, o ambiente e o objeto.
        let mut all = Vec::new();
        if big {
            all.push(Arg::Whole(out.0.as_mut_ptr().expose_provenance() as u64));
        }
        all.push(Arg::Whole(context.expose_provenance() as u64));
        if !method.is_static {
            all.push(Arg::Whole(this.ok_or("falta o objeto")?.word()));
        }
        all.extend(args);
        if all.len() > 10 {
            return Err("parâmetros demais".into());
        }
        all.resize(10, Arg::Whole(0));
        // Um vetor vai pelo endereço dele, alinhado.
        let many: [Room; 10] = std::array::from_fn(|i| match all[i] {
            Arg::Many(v) => Room(v),
            _ => Room([0.0; 4]),
        });
        let whole = |i: usize| match all[i] {
            Arg::Whole(v) => v,
            Arg::Real(v) => v.to_bits().into(),
            Arg::Many(_) => (&raw const many[i]).expose_provenance() as u64,
        };
        let real = |i: usize| f64::from_bits(whole(i));
        // Os quatro primeiros vão nos dois jogos de registradores: a função lê o que espera.
        // SAFETY: contrato de `ask`.
        let (whole_out, real_out) = unsafe {
            invoke(
                at,
                [0, 1, 2, 3].map(whole),
                [0, 1, 2, 3].map(real),
                [4, 5, 6, 7, 8, 9].map(whole),
            )
        };
        let mut bytes = [0; 64];
        if big {
            bytes.copy_from_slice(&out.0[..64]);
        } else if matches!(returns.as_str(), "System.Single" | "System.Double") {
            bytes[..8].copy_from_slice(&real_out.to_bits().to_le_bytes());
        } else {
            bytes[..8].copy_from_slice(&whole_out.to_le_bytes());
        }
        Ok(Value {
            of: method.returns,
            bytes,
        })
    }

    fn is_enum(&self, of: Type) -> bool {
        self.types
            .parent(of)
            .is_some_and(|p| self.name(p) == "System.Enum")
    }

    fn field(&self, of: &Value, name: &str) -> Result<Value, String> {
        let object = self.real(of)?;
        let mut at = Some(object.of);
        while let Some(t) = at {
            let mut all = self.types.fields(t).into_iter();
            if let Some(f) = all.find(|f| f.name == name && !f.is_static) {
                let place =
                    object.word() + self.types.fields_at(t).unwrap_or(0) + u64::from(f.offset);
                return Ok(self.load(place, f.of));
            }
            at = self.types.parent(t);
        }
        Err(format!("{}.{name}: não há", self.name(object.of)))
    }

    fn load(&self, at: u64, of: Type) -> Value {
        let mut bytes = [0; 64];
        ProcessMemory.read(at, &mut bytes);
        Value { of, bytes }
    }

    fn fields(&self, of: &Value) -> String {
        let Ok(object) = self.real(of) else {
            return "nulo".into();
        };
        let (mut at, mut text) = (Some(object.of), self.name(object.of));
        while let Some(t) = at {
            for f in self.types.fields(t).into_iter().filter(|f| !f.is_static) {
                let place =
                    object.word() + self.types.fields_at(t).unwrap_or(0) + u64::from(f.offset);
                text += &format!("\n  {} = {}", f.name, self.show(&self.load(place, f.of)));
            }
            at = self.types.parent(t);
        }
        text
    }

    fn show(&self, v: &Value) -> String {
        let name = self.name(v.of);
        let real = |i: usize| f32::from_le_bytes(std::array::from_fn(|n| v.bytes[i * 4 + n]));
        match name.as_str() {
            "System.Void" => "feito".into(),
            "System.Boolean" => (v.bytes[0] != 0).to_string(),
            "System.Byte" => v.bytes[0].to_string(),
            "System.Single" => real(0).to_string(),
            "System.Int32" => (v.word() as i32).to_string(),
            "System.UInt32" => (v.word() as u32).to_string(),
            "System.Int64" | "System.UInt64" => v.word().to_string(),
            "System.String" => format!("{:?}", string(v.word())),
            "via.vec2" => format!("{:?}", [0, 1].map(real)),
            "via.vec3" => format!("{:?}", [0, 1, 2].map(real)),
            "via.Quaternion" | "via.vec4" => format!("{:?}", [0, 1, 2, 3].map(real)),
            _ if self.is_enum(v.of) => format!("{name} {}", v.word() as i32),
            _ if self.is_value(v.of) => format!("{name} {:02x?}", &v.bytes[..32]),
            _ if v.word() == 0 => format!("{name} nulo"),
            _ => match self.object(v.word()) {
                Some(real) => format!("{} em {:x}", self.name(real.of), v.word()),
                None => format!("{name}? em {:x}", v.word()),
            },
        }
    }
}

/// Os que cabem no registrador.
fn small(name: &str) -> bool {
    let name = name.strip_prefix("System.").unwrap_or("");
    let all = [
        "Void", "Boolean", "Char", "SByte", "Byte", "Int16", "UInt16", "Int32", "UInt32", "Int64",
        "UInt64", "Single", "Double", "IntPtr", "UIntPtr",
    ];
    all.contains(&name)
}

/// O texto de um `System.String`.
pub fn string(at: u64) -> String {
    let len = ProcessMemory.u32(at + 0x10).unwrap_or(0).min(200);
    let bytes = ProcessMemory
        .block(at + 0x14, len as usize * 2)
        .unwrap_or_default();
    let units = bytes
        .as_chunks::<2>()
        .0
        .iter()
        .map(|b| u16::from_le_bytes(*b));
    String::from_utf16_lossy(&units.collect::<Vec<u16>>())
}

unsafe fn invoke(at: usize, whole: [u64; 4], real: [f64; 4], more: [u64; 6]) -> (u64, f64) {
    let (out, real_out): (u64, f64);
    // SAFETY: quem chama garante a função; a pilha fica alinhada e com o espaço que o Windows pede.
    unsafe {
        std::arch::asm!(
            "mov r12, rsp",
            "sub rsp, 96",
            "and rsp, -16",
            "movups xmm4, [{more}]",
            "movups [rsp + 32], xmm4",
            "movups xmm4, [{more} + 16]",
            "movups [rsp + 48], xmm4",
            "movups xmm4, [{more} + 32]",
            "movups [rsp + 64], xmm4",
            "call rax",
            "mov rsp, r12",
            more = in(reg) more.as_ptr(),
            inout("rax") at => out,
            in("rcx") whole[0],
            in("rdx") whole[1],
            in("r8") whole[2],
            in("r9") whole[3],
            inout("xmm0") real[0] => real_out,
            in("xmm1") real[1],
            in("xmm2") real[2],
            in("xmm3") real[3],
            out("xmm4") _,
            out("r12") _,
            clobber_abi("system"),
        );
    }
    (out, real_out)
}
