//! Consulta o banco de tipos no arquivo de um jogo, sem abri-lo:
//! `cargo run --release -p mb-re-types --example banco -- jogo.exe via.Camera chainsaw.PlayerCameraController`
//!
//! `:via.Camera` mostra quem tem um campo ou uma função que dá esse tipo, e `?camera` os tipos com isso no nome, `#get_Player` quem tem essa função, e `@1cf631f` a função em que uma queda aconteceu. `=via.RotationOrder` mostra
//! os valores de um `enum`, e `!via.Camera/get_FOV` onde a função está no executável (com `/tipo` para cada parâmetro, se houver outra igual).

use mb_loader::classes::Image;
use mb_loader::memory::Memory;
use mb_re_types::{
    db::{Db, Type},
    find::places,
};

struct File(Image);

impl Memory for File {
    fn read(&self, at: u64, buf: &mut [u8]) -> bool {
        let from = at.wrapping_sub(self.0.base) as usize;
        let bytes = from
            .checked_add(buf.len())
            .and_then(|to| self.0.bytes.get(from..to));
        bytes.map(|b| buf.copy_from_slice(b)).is_some()
    }
}

fn main() -> Result<(), String> {
    let mut args = std::env::args().skip(1);
    let path = args.next().ok_or("diga o executável do jogo")?;
    let bytes = std::fs::read(path).map_err(|e| e.to_string())?;
    let mut image = Image::from_file(&bytes).ok_or("não é um executável de 64 bits")?;
    // Só vêm as seções; o cabeçalho diz qual delas é o código.
    image.bytes[..0x400].copy_from_slice(&bytes[..0x400]);
    let file = File(image);
    let found = places(&file.0.bytes)?;
    println!("{found:x?}");
    let base = file.0.base;
    let types = Db::load(&file, base + found.types, base + found.code)?;
    println!("{} tipos", types.len());
    let all = || (1..types.len() as u32).map(Type);
    for name in args {
        if let Some(part) = name.strip_prefix('?') {
            let names = all().filter_map(|t| types.name(t));
            let same = names.filter(|n| n.to_lowercase().contains(&part.to_lowercase()));
            same.for_each(|n| println!("{n}"));
            continue;
        }
        if let Some(of) = name.strip_prefix('=') {
            for (name, value) in types.constants(of) {
                println!("{value} {name}");
            }
            continue;
        }
        if let Some(at) = name.strip_prefix('@') {
            let at = base + u64::from_str_radix(at, 16).map_err(|e| e.to_string())?;
            let every = all().flat_map(|t| types.methods(t).into_iter().map(move |m| (t, m)));
            let before = every.filter(|(_, m)| m.address.is_some_and(|a| a <= at));
            if let Some((t, m)) = before.max_by_key(|(_, m)| m.address) {
                let of = types.name(t).unwrap_or_default();
                let more = at - m.address.unwrap_or(at);
                println!("{of}.{} +{more:x}", m.name);
            }
            continue;
        }
        if let Some(what) = name.strip_prefix('!') {
            let words: Vec<_> = what.split('/').collect();
            if let [of, function, params @ ..] = &words[..] {
                match types.address(of, function, params) {
                    Ok(at) => println!("{:x} {what}", at - base),
                    Err(why) => println!("{why}"),
                }
            }
            continue;
        }
        if let Some(part) = name.strip_prefix('#') {
            for t in all() {
                let methods = types.methods(t).into_iter().filter(|m| m.name == part);
                methods.for_each(|m| {
                    println!(
                        "{}.{part}: {} v{}",
                        types.name(t).unwrap_or_default(),
                        m.params.len(),
                        m.slot
                    )
                });
            }
            continue;
        }
        if let Some(of) = name.strip_prefix(':').and_then(|n| types.find(n)) {
            for (t, name) in all().filter_map(|t| Some((t, types.name(t)?))) {
                let fields = types.fields(t).into_iter().filter(|f| f.of == of);
                let methods = types.methods(t).into_iter().filter(|m| m.returns == of);
                let names = fields.map(|f| f.name).chain(methods.map(|m| m.name + "()"));
                names.for_each(|n| println!("{name}.{n}"));
            }
            continue;
        }
        let Some(of) = types.find(&name) else {
            println!("{name}: não existe");
            continue;
        };
        let named = |t| types.name(t).unwrap_or_default();
        println!(
            "{name} : {}",
            types.parent(of).map(named).unwrap_or_default()
        );
        for f in types.fields(of) {
            println!(
                "  +{:x} {}{}: {}",
                f.offset,
                if f.is_static { "static " } else { "" },
                f.name,
                named(f.of)
            );
        }
        for m in types.methods(of) {
            let params: Vec<_> = m.params.iter().map(|t| named(*t)).collect();
            let at = m
                .address
                .map(|a| format!("{:x}", a - base))
                .unwrap_or_default();
            println!(
                "  {at} {}{}({}): {}",
                if m.is_static { "static " } else { "" },
                m.name,
                params.join(", "),
                named(m.returns)
            );
        }
    }
    Ok(())
}
