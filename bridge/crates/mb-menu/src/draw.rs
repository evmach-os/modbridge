//! O desenho do menu, com as letras do Windows: a mesma folha no monitor (em qualquer versão do DirectX) e no headset, em outro tamanho.

use windows::Win32::Foundation::COLORREF;
use windows::Win32::Graphics::Gdi::{DRAW_TEXT_FORMAT, DT_CENTER, DT_LEFT, DT_RIGHT};
use windows::core::Result;

use crate::canvas::{Canvas, measure, rgb};
use crate::menu::View;
use crate::perf::{BARS, Panel, TALLEST};

pub const BACK: COLORREF = rgb(0x1c, 0x1f, 0x24);
pub const LINE: COLORREF = rgb(0x34, 0x3a, 0x44);
pub const INK: COLORREF = rgb(0xee, 0xf0, 0xf3);
pub const SOFT: COLORREF = rgb(0xa6, 0xae, 0xba);
pub const PICKED: COLORREF = rgb(0x6a, 0xa5, 0xff);
pub const ON_PICKED: COLORREF = rgb(0x0b, 0x14, 0x20);

/// As medidas da folha no headset, em pontos. No monitor, em partes disto.
pub const WIDTH: u32 = 1000;
pub const HEAD: u32 = 116;
pub const ROW: u32 = 92;
/// Três linhas de explicação e uma dos comandos. Sempre igual: as linhas não saem do lugar ao andar por elas.
pub const FOOT: u32 = 222;
/// As letras da explicação e dos comandos.
const HINT: u32 = 36;
const KEYS_SIZE: u32 = 32;
/// Onde começam os comandos, no rodapé.
const LAST: u32 = 164;
const SIDE: u32 = 44;
/// Um recado: a altura da folha.
const NOTE: u32 = 150;
/// Quanto a folha encolhe num monitor de 1080 linhas.
const ON_1080: f32 = 0.72;
/// A menor letra que ainda se lê.
const LEAST: i32 = 12;

/// O rodapé do monitor. O jogo segue andando, e a pessoa precisa saber.
pub const KEYS: &str = "Setas e Enter escolhem   Esc volta   O jogo não pausa";
/// O do headset.
pub const STICKS: &str = "Analógico escolhe   A confirma   B volta   O jogo não pausa";

/// O tamanho inteiro, no headset.
pub fn size(view: &View) -> (u32, u32) {
    match view {
        View::Rows { rows, .. } => (WIDTH, HEAD + rows.len() as u32 * ROW + FOOT),
        View::Note(_) => (WIDTH, NOTE),
    }
}

/// Quanto encolher numa imagem deste tamanho, para caber inteira.
fn scale(view: &View, screen: [u32; 2]) -> f32 {
    let (wide, tall) = size(view);
    let [w, h] = screen.map(|v| v as f32 * 0.94);
    let usual = screen[1] as f32 / 1080.0 * ON_1080;
    usual.min(w / wide as f32).min(h / tall as f32)
}

/// Onde a folha fica na imagem (`[x, y, largura, altura]`): no meio, e um recado no alto.
pub fn place(view: &View, screen: [u32; 2]) -> [u32; 4] {
    let s = scale(view, screen);
    let (wide, tall) = size(view);
    let [w, h] = [wide, tall].map(|v| ((v as f32 * s) as u32).max(1));
    let y = match view {
        View::Rows { .. } => screen[1].saturating_sub(h) / 2,
        View::Note(_) => screen[1] / 7,
    };
    [screen[0].saturating_sub(w) / 2, y, w, h]
}

/// A linha em que este ponto da imagem cai. `at` de 0 a 1.
pub fn hit(view: &View, screen: [u32; 2], at: [f32; 2]) -> Option<usize> {
    let View::Rows { rows, .. } = view else {
        return None;
    };
    let [left, top, w, _] = place(view, screen);
    let s = scale(view, screen);
    let [x, y] = [at[0] * screen[0] as f32, at[1] * screen[1] as f32];
    let down = (y - top as f32) / s - HEAD as f32;
    let inside = (left as f32..(left + w) as f32).contains(&x) && down >= 0.0;
    Some((down / ROW as f32) as usize).filter(|i| inside && *i < rows.len())
}

/// A folha para uma imagem deste tamanho, já no de [`place`].
pub fn on_screen(view: &View, screen: [u32; 2]) -> Result<Canvas> {
    let [_, _, w, h] = place(view, screen);
    paint(view, (w, h), scale(view, screen), KEYS)
}

/// A do headset.
pub fn in_headset(view: &View) -> Result<Canvas> {
    paint(view, size(view), 1.0, STICKS)
}

fn paint(view: &View, size: (u32, u32), scale: f32, foot: &str) -> Result<Canvas> {
    let canvas = Canvas::new(size)?;
    let (w, h) = (size.0 as i32, size.1 as i32);
    let of = |v: u32| (v as f32 * scale).round() as i32;
    let font = |v: u32, weight| (of(v).max(LEAST), weight);
    let thin = of(3).max(1);
    canvas.fill([0, 0, w, h], LINE);
    canvas.fill([thin, thin, w - thin, h - thin], BACK);
    let side = of(SIDE);
    match view {
        View::Note(text) => {
            let letters = [of(44).max(LEAST), LEAST];
            canvas.text_to_fit(text, [side, 0, w - side, h], letters, INK, DT_CENTER);
        }
        View::Rows {
            title,
            rows,
            selected,
            hint,
            more,
        } => {
            canvas.text(
                title,
                [side, 0, w - side, of(HEAD)],
                font(46, 600),
                INK,
                DT_LEFT,
            );
            let arrows = match more {
                [false, false] => "",
                [true, false] => "há mais acima",
                [false, true] => "há mais abaixo",
                [true, true] => "há mais acima e abaixo",
            };
            canvas.text(
                arrows,
                [side, 0, w - side, of(HEAD)],
                font(28, 400),
                SOFT,
                DT_RIGHT,
            );
            for (i, row) in rows.iter().enumerate() {
                let [top, bottom] = [i, i + 1].map(|n| of(HEAD + n as u32 * ROW));
                let on = i == *selected;
                if on {
                    canvas.fill([of(20), top + of(5), w - of(20), bottom - of(5)], PICKED);
                }
                let ink = |other| if on { ON_PICKED } else { other };
                let (label, value) = (font(40, 600), font(32, 400));
                // O valor fica com o que precisa, até metade; o nome, com o resto.
                let wide = |text: &str, font| -> Result<i32> {
                    Ok(if text.is_empty() {
                        0
                    } else {
                        measure(text, w, font)?[0] + of(8)
                    })
                };
                let whole = w - 2 * side;
                let name = wide(&row.label, label)?.min(whole);
                let mine = wide(&row.value, value)?.min((whole - name).max(whole * 45 / 100));
                let cut = w - side - mine;
                let write =
                    |text: &str, [from, to]: [i32; 2], font, color, how: DRAW_TEXT_FORMAT| {
                        canvas.text(text, [from, top, to, bottom], font, color, how);
                    };
                write(&row.label, [side, cut - of(8)], label, ink(INK), DT_LEFT);
                write(&row.value, [cut, w - side], value, ink(SOFT), DT_RIGHT);
            }
            let top = h - of(FOOT);
            let last = top + of(LAST);
            canvas.fill([side, top, w - side, top + thin.min(2)], LINE);
            let area = [side, top + of(10), w - side, last];
            canvas.lines(hint, area, font(HINT, 400), INK);
            canvas.text(
                foot,
                [side, last, w - side, h - of(8)],
                font(KEYS_SIZE, 400),
                SOFT,
                DT_LEFT,
            );
        }
    }
    Ok(canvas)
}

/// As linhas mais largas do painel. A folha tem sempre esta largura: os números mudam a cada segundo, e ela não pode mexer com eles.
const WIDEST: [[&str; 2]; 3] = [
    ["240 / 480 fps   188 ms", ""],
    ["DLSS", "Ultradesempenho, 3840x2160"],
    ["Imagem", "3840x2160"],
];

/// O painel de desempenho, com letras de `letter` pontos.
pub fn panel(panel: &Panel, letter: i32) -> Result<Canvas> {
    let ruler = Canvas::new((1, 1))?;
    let wide = |text: &str| ruler.extent(text, letter)[0];
    let (side, tall) = (letter * 2 / 3, letter * 3 / 2);
    let chart = if panel.bars.is_empty() { 0 } else { tall * 2 };
    let rows = WIDEST.map(|[a, b]| wide(a) + wide(b) + letter);
    let w = rows.into_iter().max().unwrap_or(0) + 2 * side;
    let lines = panel.rows.len() as i32 + 1;
    let h = lines * tall + chart + side;
    let canvas = Canvas::new((w as u32, h as u32))?;
    canvas.fill([0, 0, w, h], BACK);
    let line = |i: i32| {
        let top = side / 2 + i * tall;
        [side, top, w - side, top + tall]
    };
    canvas.text(&panel.head, line(0), (letter, 600), INK, DT_LEFT);
    for (i, (label, value)) in (1..).zip(&panel.rows) {
        let [left, top, right, bottom] = line(i);
        // O nome comprido de um amigo termina em reticências antes do número dele.
        let middle = (right - wide(value) - letter).max(left);
        canvas.text(
            label,
            [left, top, middle, bottom],
            (letter, 400),
            SOFT,
            DT_LEFT,
        );
        canvas.text(
            value,
            [left, top, right, bottom],
            (letter, 600),
            INK,
            DT_RIGHT,
        );
    }
    if chart > 0 {
        let [left, top, right, _] = line(lines);
        let (top, bottom) = (top + side / 2, top + chart);
        canvas.fill([left, bottom, right, bottom + 1], LINE);
        let step = (right - left) as f32 / BARS as f32;
        // O mais novo à direita, mesmo com poucos.
        let first = BARS - panel.bars.len().min(BARS);
        for (i, ms) in (first..).zip(&panel.bars) {
            let ms = f32::from(*ms);
            let high = ((bottom - top) as f32 * (ms / TALLEST).min(1.0)).round() as i32;
            let x = |i: usize| left + (i as f32 * step).round() as i32;
            // Acima de 1/30 de segundo, a pessoa sente.
            let color = if ms > 34.0 {
                crate::canvas::HURT
            } else {
                PICKED
            };
            canvas.fill(
                [x(i), bottom - high.max(1), x(i + 1).max(x(i) + 1), bottom],
                color,
            );
        }
    }
    Ok(canvas)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::menu::Row;

    fn rows(count: usize) -> View {
        let row = Row {
            label: "Mostrar equipamentos no corpo".into(),
            value: "Reprojeção, 1 para cada 3".into(),
        };
        View::Rows {
            title: "ModBridge".into(),
            rows: vec![row; count],
            selected: 1,
            hint: "Em volta de você, a cena acontece em 3D. Precisa reabrir o jogo".into(),
            more: [true, false],
        }
    }

    /// Com `MB_VR_PNG`, grava as folhas para olhar (PPM).
    fn save(name: &str, canvas: &Canvas) {
        let Some(dir) = std::env::var_os("MB_VR_PNG") else {
            return;
        };
        let mut out = format!("P6 {} {} 255\n", canvas.size.0, canvas.size.1).into_bytes();
        for p in canvas.pixels().as_chunks::<4>().0 {
            out.extend([p[2], p[1], p[0]]);
        }
        std::fs::write(std::path::Path::new(&dir).join(name), out).unwrap();
    }

    /// O que não cabe nesta folha.
    fn cut(view: &View, w: i32, scale: f32, foot: &str) -> Vec<String> {
        let View::Rows {
            title, rows, hint, ..
        } = view
        else {
            panic!()
        };
        let of = |v: u32| (v as f32 * scale).round() as i32;
        let whole = w - 2 * of(SIDE);
        let size = |text: &str, most, (tall, weight): (u32, u32)| {
            measure(text, most, (of(tall).max(LEAST), weight)).unwrap()
        };
        let mut bad = Vec::new();
        let mut check = |ok: bool, text: &str| {
            if !ok {
                bad.push(text.to_string());
            }
        };
        check(size(title, w * 4, (46, 600))[0] <= whole, title);
        check(size(foot, w * 4, (KEYS_SIZE, 400))[0] <= whole, foot);
        check(size(hint, whole, (HINT, 400))[1] <= of(LAST - 10), hint);
        for r in rows {
            let [a, b] = [(&r.label, (40, 600)), (&r.value, (32, 400))]
                .map(|(text, font)| size(text, w * 4, font)[0]);
            check(
                a + b + 2 * of(8) <= whole,
                &format!("{} | {}", r.label, r.value),
            );
        }
        bad
    }

    /// Todas as páginas de todos os jogos, com cada escolha de cada linha, no monitor e em VR.
    #[test]
    fn nothing_is_cut_in_any_page_of_any_game() {
        use crate::menu::{Catalog, Key, Menu, Order, Page::*};
        use crate::settings::{self, Image};
        use std::time::Instant;
        let all =
            std::path::Path::new(env!("CARGO_MANIFEST_DIR")).join("../../../host/tests/conectores");
        let mut games: Vec<_> = std::fs::read_dir(all)
            .unwrap()
            .filter_map(|d| std::fs::read_to_string(d.unwrap().path().join("manifest.json")).ok())
            .collect();
        games.push(String::new());
        let mut bad = std::collections::BTreeSet::new();
        let mut hints = std::collections::BTreeSet::new();
        let mut seen = std::collections::HashSet::new();
        for manifest in &games {
            for own in [false, true] {
                let image = Image {
                    dlss: true,
                    latency: true,
                    own,
                    one_eye: true,
                    panel: true,
                };
                let mut monitor = settings::monitor(image);
                // Há jogo em que as do vídeo pedem para reabrir.
                monitor.iter_mut().for_each(|s| s.reopen = true);
                let mut menu = Menu::new(Catalog {
                    vr: true,
                    room: true,
                    mods: settings::of_manifest(manifest, &[]),
                    monitor,
                    headset: settings::headset(image),
                    comfort: settings::comfort(true, Some(true), "button"),
                });
                let asks = vec![crate::Asks {
                    peer: "1".into(),
                    name: "Ana".into(),
                }];
                let rooms = [
                    None,
                    Some(crate::Room::default()),
                    Some(crate::Room {
                        can_open: true,
                        ..Default::default()
                    }),
                    Some(crate::Room {
                        open: true,
                        asks,
                        can_invite: true,
                        can_copy: true,
                        ..Default::default()
                    }),
                ];
                let pages = [Main, Mods, Room, Asked, Leave, Video, Comfort];
                for (vr, room, page) in [false, true].into_iter().flat_map(|vr| {
                    let rooms = rooms.iter();
                    rooms.flat_map(move |r| pages.map(|p| (vr, r.clone(), p)))
                }) {
                    (menu.vr, menu.room) = (vr, room);
                    // Com o DLSS do ModBridge ligado, a nitidez também aparece.
                    let mut text = String::from(
                        "[monitor]\ndlss = \"dlaa\"\ndlss_from = \"mod\"\n[dlss]\nmode = \"dlaa\"\n",
                    );
                    menu.file = settings::table(&text);
                    menu.show(Some(page));
                    // Mais que as linhas da maior página, e que as escolhas da maior linha.
                    for _ in 0..30 {
                        for _ in 0..9 {
                            let view = menu.view(Instant::now()).unwrap();
                            let View::Rows { hint, .. } = &view else {
                                panic!()
                            };
                            hints.insert(hint.clone());
                            // Muitas folhas se repetem, e medir letras é lento.
                            if seen.insert(format!("{view:?}")) {
                                bad.extend(cut(&view, WIDTH as i32, 1.0, STICKS));
                                for screen in [[1280, 720], [1920, 1080], [3840, 2160]] {
                                    let wide = place(&view, screen)[2] as i32;
                                    bad.extend(cut(&view, wide, scale(&view, screen), KEYS));
                                }
                            }
                            let Some(Order::Set(section, writes)) = menu.key(Key::Right) else {
                                break;
                            };
                            for (key, value) in &writes {
                                text = settings::with_value(&text, &section, key, value);
                            }
                            menu.file = settings::table(&text);
                        }
                        menu.key(Key::Down);
                    }
                }
            }
        }
        assert!(hints.len() > 20, "{hints:?}");
        assert!(bad.is_empty(), "{bad:#?}");
    }

    /// As três folhas do painel, para olhar.
    #[test]
    fn the_panel_grows_with_the_level() {
        let row = |a: &str, b: &str| (a.to_string(), b.to_string());
        let some = [
            row("Frame", "16,7 ms"),
            row("1%", "41 fps"),
            row("Latência", "24 ms"),
            row("CPU", "35%"),
            row("GPU", "97%"),
        ];
        let more = [
            row("Temp. GPU", "71 °C"),
            row("VRAM", "7373 MB"),
            row("Imagem", "2560x1440"),
            row("DLSS", "Qualidade, 1707x960"),
            row("FG", "NVIDIA"),
            row("Ana", "75 ms, perde 0,5%"),
        ];
        let of = |head: &str, rows: &[(String, String)], bars| Panel {
            head: head.into(),
            rows: rows.to_vec(),
            bars,
        };
        let bars = (0..BARS).map(|i| if i % 37 == 20 { 45 } else { 15 + (i % 4) as u8 });
        let all = [
            of("60 / 120 fps   24 ms", &[], Vec::new()),
            of("60 / 120 fps", &some, Vec::new()),
            of(
                "60 / 120 fps",
                &[&some[..], &more[..]].concat(),
                bars.collect(),
            ),
        ];
        let mut last = 0;
        for (i, one) in all.iter().enumerate() {
            let canvas = panel(one, 36).unwrap();
            assert!(canvas.size.1 > last);
            last = canvas.size.1;
            save(&format!("painel-{i}.ppm"), &canvas);
        }
        // A largura não muda com os números, os nomes nem com o quanto se mostra.
        let long = [
            row("Frame", "4,2 ms"),
            row("DLSS", "Ultradesempenho, 3840x2160"),
            row("Um nome de amigo bem mais comprido", "188 ms, perde 10,5%"),
        ];
        let long = of("240 / 480 fps   188 ms", &long, Vec::new());
        let widths = all.iter().chain([&long]).map(|p| panel(p, 36).unwrap());
        let widths: Vec<u32> = widths.map(|c| c.size.0).collect();
        assert!(widths.iter().all(|w| *w == widths[0]), "{widths:?}");
        save("painel-comprido.ppm", &panel(&long, 36).unwrap());
        // Na menor imagem, o maior ainda cabe.
        let small = panel(&all[2], 14).unwrap().size;
        assert!(small.0 < 640 && small.1 < 700, "{small:?}");
    }

    /// A linha dos quadros gerados só tem números com o jogo aberto: aqui, os maiores.
    #[test]
    fn the_pace_is_not_cut() {
        use crate::pace::{Lack, Pace, Rate};
        let most = |made, answer| Rate {
            game: 240,
            made,
            answer,
        };
        let mut bad = Vec::new();
        for now in [None, Some(most(0, None)), Some(most(240, Some(188)))] {
            let lacks = [None].into_iter().chain(Lack::ALL.map(Some));
            for (i, lack) in lacks.flat_map(|l| (0..8).map(move |i| (i, l))) {
                let [instead, nvidia, vr] = [0, 1, 2].map(|b| i >> b & 1 == 1);
                let (value, hint) = Pace { now, instead, lack }.words(nvidia, vr);
                let view = View::Rows {
                    title: "Configuração de vídeo".into(),
                    rows: vec![Row {
                        label: "Na tela agora".into(),
                        value,
                    }],
                    selected: 0,
                    hint,
                    more: [false; 2],
                };
                bad.extend(cut(&view, WIDTH as i32, 1.0, STICKS));
                for screen in [[1280, 720], [1920, 1080], [3840, 2160]] {
                    let wide = place(&view, screen)[2] as i32;
                    bad.extend(cut(&view, wide, scale(&view, screen), KEYS));
                }
            }
        }
        assert!(bad.is_empty(), "{bad:#?}");
        // A folha como a pessoa a vê, com os quadros gerados funcionando e sem funcionar.
        for (name, made) in [("ritmo-bom.ppm", 60), ("ritmo-parado.ppm", 0)] {
            let now = Some(Rate {
                game: 60,
                made,
                answer: Some(24),
            });
            let (value, hint) = Pace {
                now,
                instead: false,
                lack: None,
            }
            .words(true, false);
            let row = |label: &str, value: &str| Row {
                label: label.into(),
                value: value.into(),
            };
            let view = View::Rows {
                title: "Configuração de vídeo".into(),
                rows: vec![
                    row("DLSS", "Qualidade"),
                    row("Quadros gerados", "NVIDIA"),
                    row("Na tela agora", &value),
                    row("Baixa latência", "Automática"),
                    row("Voltar", ""),
                ],
                selected: 2,
                hint,
                more: [false; 2],
            };
            save(name, &in_headset(&view).unwrap());
        }
    }

    #[test]
    fn it_fits_from_720_to_4k_and_each_row_is_where_it_is_drawn() {
        for screen in [
            [1280, 720],
            [1920, 1080],
            [2560, 1080],
            [3840, 2160],
            [640, 480],
        ] {
            for count in [2, 5, crate::menu::MOST] {
                let view = rows(count);
                let [x, y, w, h] = place(&view, screen);
                assert!(
                    x + w <= screen[0] && y + h <= screen[1],
                    "{screen:?} {count}"
                );
                let canvas = on_screen(&view, screen).unwrap();
                assert_eq!(canvas.size, (w, h));
                save(&format!("menu-{}-{count}.ppm", screen[1]), &canvas);
                let pixels = canvas.pixels();
                let picked = [0xff, 0xa5, 0x6a];
                for row in 0..count {
                    // O começo da linha, onde não há letra.
                    let s = h as f32 / size(&view).1 as f32;
                    let dy = ((HEAD + row as u32 * ROW + ROW / 2) as f32 * s) as u32;
                    let dx = (30.0 * s) as u32;
                    let at = ((dy * w + dx) * 4) as usize;
                    assert_eq!(pixels[at..at + 3] == picked, row == 1, "{screen:?} {row}");
                    let part = [x + dx, y + dy].map(|v| v as f32 + 0.5);
                    let part = [part[0] / screen[0] as f32, part[1] / screen[1] as f32];
                    assert_eq!(hit(&view, screen, part), Some(row));
                }
                assert_eq!(hit(&view, screen, [0.001, 0.5]), None);
            }
        }
        let note = View::Note("Segure mais 2 s para ir para o VR".into());
        let canvas = on_screen(&note, [1280, 720]).unwrap();
        save("recado.ppm", &canvas);
        save("menu-vr.ppm", &in_headset(&rows(5)).unwrap());
        assert_eq!(hit(&note, [1280, 720], [0.5, 0.2]), None);
    }
}
