//! O banco de tipos, num banco montado à mão com o formato da versão 71.

use mb_loader::memory::Memory;
use mb_re_types::db::{Db, MARK, Type};

const AT: u64 = 0x10_0000;
const CODE: u64 = 0x50_0000;

struct Bytes(Vec<u8>);

impl Memory for Bytes {
    fn read(&self, at: u64, buf: &mut [u8]) -> bool {
        let from = at.wrapping_sub(AT) as usize;
        let bytes = from
            .checked_add(buf.len())
            .and_then(|to| self.0.get(from..to));
        bytes.map(|b| buf.copy_from_slice(b)).is_some()
    }
}

#[derive(Default)]
struct Text(Vec<u8>);

impl Text {
    fn add(&mut self, text: &str) -> u32 {
        let at = self.0.len() as u32;
        self.0.extend(text.as_bytes());
        self.0.push(0);
        at
    }
}

fn words(to: &mut Vec<u8>, words: &[u32]) {
    to.extend(words.iter().flat_map(|w| w.to_le_bytes()));
}

/// Tipos: 1 `Float`, 2 `jogo.Base` (com `run()`), 3 `jogo.Player : Base` (`life: Float`, `heal(Float)`, `heal()`, `native()`), 4
/// `jogo.Player.Kind` (com a constante `Boss`, que vale -7). `absolute` = como com o jogo aberto.
fn sample(absolute: bool) -> Bytes {
    let mut text = Text::default();
    text.add("");
    let (mut types, mut impls) = (vec![0; 0x48], vec![0; 0x30]);
    // Nome, espaço, de quem herda, dentro de quem, primeira função e quantas, primeiro campo e quantos.
    let all = [
        ("Float", "", 0u64, 0u64, 0u64, 0u32, 0u64, 0u64),
        ("Base", "jogo", 0, 0, 1, 1, 0, 0),
        ("Player", "jogo", 2, 0, 2, 3, 1, 1),
        ("Kind", "", 0, 3, 0, 0, 2, 1),
    ];
    for (i, (name, space, parent, outer, method, methods, field, fields)) in (1u64..).zip(all) {
        let mut t = Vec::new();
        for wide in [
            i | parent << 19 | outer << 38,
            i << 38,
            0,
            0,
            method << 22 | field << 44,
        ] {
            t.extend(wide.to_le_bytes());
        }
        t.resize(0x48, 0);
        types.extend(t);
        let mut t = Vec::new();
        words(&mut t, &[text.add(name), text.add(space), 0, 0]);
        t.extend((fields << 33).to_le_bytes());
        words(&mut t, &[methods]);
        t.resize(0x30, 0);
        impls.extend(t);
    }
    // Parâmetros: 1 = nada (tipo 0), 2 = Float.
    let mut params = vec![0; 12];
    words(&mut params, &[0, 0, 0, 0, 0, 1]);
    // As listas: a de nenhum e a de um Float. Uma fica longe, para os 26 bits do lugar serem usados.
    let mut bytes = Vec::new();
    words(&mut bytes, &[0, 1]);
    bytes.resize(0x3000, 0);
    words(&mut bytes, &[1, 1, 2]);
    let (mut methods, mut method_impls) = (vec![0; 12], vec![0; 12]);
    let all = [
        ("run", 0, 0x100, 0),
        ("heal", 0x3000, 0x200, 0),
        ("heal", 0, 0x300, 0x10),
        ("native", 0, 0, 0),
    ];
    for (i, (name, list, offset, flags)) in (1u64..).zip(all) {
        let ids = (list & 0x1FFF) << 19 | i << 32 | (list >> 13) << 51;
        methods.extend(ids.to_le_bytes());
        words(&mut methods, &[offset]);
        words(&mut method_impls, &[0, flags, text.add(name)]);
    }
    let (mut fields, mut field_impls) = (vec![0; 8], vec![0; 12]);
    fields.extend((3u64 | 1 << 19 | 1 << 38).to_le_bytes());
    words(&mut field_impls, &[0, 0x18, text.add("life")]);
    // O número da constante, 1089, usa um bit de cada um dos três pedaços.
    fields.extend((4u64 | 2 << 19 | 4 << 38 | 1 << 57 | 1 << 63).to_le_bytes());
    let boss = [0x10 << 17, 1 << 26, text.add("Boss") | 1 << 28];
    words(&mut field_impls, &boss);
    let mut inits = vec![0; 1089 * 4];
    words(&mut inits, &[bytes.len() as u32]);
    words(&mut bytes, &[-7i32 as u32]);

    let tables = [
        (1, &types),
        (2, &impls),
        (3, &methods),
        (4, &method_impls),
        (5, &fields),
        (6, &field_impls),
        (10, &params),
        (12, &inits),
        (15, &text.0),
        (16, &bytes),
    ];
    let counts = [
        (3, 5),
        (4, 5),
        (5, 3),
        (6, 5),
        (7, 3),
        (8, 5),
        (12, 3),
        (14, 1090),
        (20, text.0.len()),
        (21, bytes.len()),
    ];
    let mut out = vec![0; 0x100];
    out[..8].copy_from_slice(&MARK);
    for (i, count) in counts {
        out[i * 4..][..4].copy_from_slice(&(count as u32).to_le_bytes());
    }
    for (i, table) in tables {
        let at = out.len() as u64 + if absolute { AT } else { 0 };
        out[0x58 + i * 8..][..8].copy_from_slice(&at.to_le_bytes());
        out.extend(table);
        out.resize(out.len().next_multiple_of(16), 0);
    }
    Bytes(out)
}

#[test]
fn finds_types_functions_and_fields_by_name() {
    for absolute in [false, true] {
        let db = Db::load(&sample(absolute), AT, CODE).unwrap();
        let player = db.find("jogo.Player").unwrap();
        assert_eq!(player, Type(3));
        assert_eq!(db.find("jogo.Player.Kind"), Some(Type(4)));
        assert_eq!(db.find("Player"), None);
        assert_eq!(db.parent(player), db.find("jogo.Base"));
        assert_eq!(db.record(player) - db.record(Type(1)), 2 * 0x48);

        let life = db.field("jogo.Player", "life").unwrap();
        assert_eq!(
            (life.offset, life.of, life.is_static),
            (0x18, Type(1), false)
        );
        assert!(db.field("jogo.Player", "mana").is_err());
        assert_eq!(db.constants("jogo.Player.Kind"), [("Boss".to_string(), -7)]);
        assert!(db.constants("jogo.Player").is_empty() && db.constants("jogo.X").is_empty());
    }
}

#[test]
fn chooses_a_function_by_its_parameters_and_climbs_the_classes() {
    let db = Db::load(&sample(true), AT, CODE).unwrap();
    let address = |name, params: &[&str]| db.address("jogo.Player", name, params);
    assert_eq!(address("heal", &["Float"]), Ok(CODE + 0x200));
    assert_eq!(address("heal", &[]), Ok(CODE + 0x300));
    assert_eq!(address("run", &[]), Ok(CODE + 0x100));
    assert!(address("heal", &["jogo.Base"]).is_err());
    assert!(address("native", &[]).unwrap_err().contains("sem código"));
    assert!(address("fly", &[]).is_err());
    let is_static: Vec<bool> = db.methods(Type(3)).iter().map(|m| m.is_static).collect();
    assert_eq!(is_static, [false, true, false]);
}

#[test]
fn refuses_another_version_or_a_cut_bank() {
    let mut other = sample(true);
    other.0[4] = 70;
    assert!(Db::load(&other, AT, CODE).is_err());
    let mut cut = sample(true);
    cut.0.truncate(0x400);
    assert!(Db::load(&cut, AT, CODE).is_err());
}
