//! Desenha o painel e o HUD dos jogos que não entregam o deles: letras do Windows numa imagem comum, e daí para uma textura. Só quando
//! algo muda.

use std::sync::{Mutex, PoisonError};
use std::time::Duration;

use windows::Win32::Foundation::COLORREF;
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::Graphics::Dxgi::DXGI_ERROR_WAIT_TIMEOUT;
use windows::Win32::Graphics::Gdi::*;
use windows::core::{Error, Interface, Result};

use mb_menu::draw::{self, BACK, INK, LINE, ON_PICKED, PICKED, SOFT};

use crate::canvas::{Canvas, DYING, EMPTY, level, rgb};
use crate::notice::{self, Mate};
use crate::panel::{self, View};
use crate::stereo::{Overlay, Place};
use crate::wrist::{Layout, PAPER, STATUS, STRIP, Slot, Status};
use crate::{Log, gpu};

const SIDE: i32 = 44;
const WAIT_MS: u32 = 500;
/// A letra do painel de desempenho no headset.
const PERF_LETTER: i32 = 36;

fn draw(view: &View) -> Result<Canvas> {
    let (title, text, seconds, stick) = match view {
        View::Menu(view) => return draw::in_headset(view),
        View::Ask {
            title,
            text,
            seconds,
            stick,
        } => (title, text, seconds, stick),
    };
    let size = view.size();
    let canvas = Canvas::new(size)?;
    let (w, h) = (size.0 as i32, size.1 as i32);
    let (head, foot) = (draw::HEAD as i32, h - panel::FOOT as i32);
    canvas.fill([0, 0, w, h], LINE);
    canvas.fill([3, 3, w - 3, h - 3], BACK);
    let inner = |top, bottom| [SIDE, top, w - SIDE, bottom];
    canvas.text(title, inner(0, head), (46, 600), INK, DT_LEFT);
    let number = [SIDE, head + 14, SIDE + 150, foot - 14];
    canvas.fill(number, PICKED);
    canvas.text(
        &seconds.to_string(),
        number,
        (96, 600),
        ON_PICKED,
        DT_CENTER,
    );
    let beside = [SIDE + 190, head, w - SIDE, foot];
    canvas.text_to_fit(text, beside, [38, 28], INK, DT_LEFT);
    canvas.fill([SIDE, foot, w - SIDE, foot + 2], LINE);
    let hint = format!("Menu + apertar o analógico {stick} abre o painel");
    canvas.text(&hint, inner(foot, h), (32, 400), SOFT, DT_LEFT);
    Ok(canvas)
}

/// A textura do painel, em `COMMON`, pronta para o `Painter`. Espera a placa copiar: são poucos milissegundos, e só quando
/// algo muda.
pub fn texture(
    device: &ID3D12Device,
    queue: &ID3D12CommandQueue,
    view: &View,
) -> Result<ID3D12Resource> {
    painted(device, queue, &draw(view)?)
}

/// O painel de desempenho, e o tamanho dele em pontos.
pub fn perf(
    device: &ID3D12Device,
    queue: &ID3D12CommandQueue,
    panel: &mb_menu::perf::Panel,
) -> Result<(ID3D12Resource, (u32, u32))> {
    let canvas = draw::panel(panel, PERF_LETTER)?;
    Ok((painted(device, queue, &canvas)?, canvas.size))
}

fn painted(
    device: &ID3D12Device,
    queue: &ID3D12CommandQueue,
    canvas: &Canvas,
) -> Result<ID3D12Resource> {
    let format = DXGI_FORMAT_B8G8R8X8_UNORM_SRGB;
    let kind = D3D12_COMMAND_LIST_TYPE_DIRECT;
    upload(device, (queue, kind), canvas.size, format, canvas.pixels())
}

/// Uma cor só.
pub fn plain(
    device: &ID3D12Device,
    queue: &ID3D12CommandQueue,
    color: [u8; 4],
) -> Result<ID3D12Resource> {
    let kind = D3D12_COMMAND_LIST_TYPE_DIRECT;
    let format = DXGI_FORMAT_B8G8R8X8_UNORM_SRGB;
    upload(device, (queue, kind), (4, 4), format, &color.repeat(16))
}

/// Uma textura nova com `pixels`, de 4 bytes por ponto e sem sobra nas linhas. Fica em `COMMON`.
fn upload(
    device: &ID3D12Device,
    (queue, kind): (&ID3D12CommandQueue, D3D12_COMMAND_LIST_TYPE),
    (width, height): (u32, u32),
    format: DXGI_FORMAT,
    pixels: &[u8],
) -> Result<ID3D12Resource> {
    let texture = gpu::target(device, (width, height), format)?;
    let row = (width * 4).next_multiple_of(D3D12_TEXTURE_DATA_PITCH_ALIGNMENT);
    let desc = D3D12_RESOURCE_DESC {
        Dimension: D3D12_RESOURCE_DIMENSION_BUFFER,
        Width: u64::from(row * height),
        Height: 1,
        DepthOrArraySize: 1,
        MipLevels: 1,
        SampleDesc: gpu::ONE_SAMPLE,
        Layout: D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
        ..Default::default()
    };
    let state = D3D12_RESOURCE_STATE_GENERIC_READ;
    let upload = gpu::resource(device, D3D12_HEAP_TYPE_UPLOAD, &desc, state)?;
    let (allocator, list) = gpu::command_list_for(device, kind)?;
    // SAFETY: os objetos são nossos e vivem até a placa terminar: esperamos por ela, ou eles nunca são soltos.
    unsafe {
        let mut to = std::ptr::null_mut();
        upload.Map(0, Some(&D3D12_RANGE::default()), Some(&mut to))?;
        let line = (width * 4) as usize;
        for (y, from) in pixels.chunks_exact(line).enumerate() {
            let to = to.cast::<u8>().add(y * row as usize);
            std::ptr::copy_nonoverlapping(from.as_ptr(), to, line);
        }
        upload.Unmap(0, None);
        list.Reset(&allocator, None)?;
        let mut from = gpu::first_subresource(&upload);
        from.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
        from.Anonymous = D3D12_TEXTURE_COPY_LOCATION_0 {
            PlacedFootprint: D3D12_PLACED_SUBRESOURCE_FOOTPRINT {
                Offset: 0,
                Footprint: D3D12_SUBRESOURCE_FOOTPRINT {
                    Format: format,
                    Width: width,
                    Height: height,
                    Depth: 1,
                    RowPitch: row,
                },
            },
        };
        // De `COMMON` a placa passa sozinha a destino de cópia; a volta é nossa.
        list.CopyTextureRegion(&gpu::first_subresource(&texture), 0, 0, 0, &from, None);
        let (copied, rest) = (D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_COMMON);
        gpu::transition(&list, &texture, copied, rest);
        list.Close()?;
        let fence: ID3D12Fence = device.CreateFence(0, D3D12_FENCE_FLAG_NONE)?;
        queue.ExecuteCommandLists(&[Some(list.cast()?)]);
        queue.Signal(&fence, 1)?;
        if !gpu::wait(&fence, 1, WAIT_MS) {
            for object in [&upload, &texture] {
                gpu::leak(object);
            }
            gpu::leak(&allocator);
            gpu::leak(&list);
            gpu::leak(&fence);
            return Err(Error::new(
                DXGI_ERROR_WAIT_TIMEOUT,
                "a placa não terminou a folha",
            ));
        }
    }
    Ok(texture)
}

// ---- o HUD desenhado por nós ----

/// Onde a arma está no corpo: claro, para se ler sobre a cena.
const PLACE: COLORREF = rgb(0xa8, 0xd0, 0xff);
const STEEL: COLORREF = rgb(0xb8, 0xd4, 0xe8);

/// Amigos que cabem embaixo da vida.
const FRIENDS: usize = 3;

/// Os amigos da sala, lado a lado: o nome e a vida.
fn draw_friends(canvas: &Canvas, friends: &[Mate], [l, t, r, _]: [i32; 4]) {
    let wide = (r - l) / FRIENDS as i32;
    for (i, friend) in friends.iter().take(FRIENDS).enumerate() {
        let (from, to) = (l + i as i32 * wide + 8, l + (i as i32 + 1) * wide - 8);
        let ink = if friend.life > 0.0 { INK } else { DYING };
        let name = [from, t + 56, to, t + 84];
        canvas.text(&friend.name, name, (28, 600), ink, DT_LEFT);
        let bar = [from, t + 84, to, t + 106];
        canvas.bar(bar, friend.life, level(friend.life));
    }
}

/// A letra de uma arma, da maior à menor.
const LETTERS: [i32; 2] = [60, 16];
/// Quanto da altura da casa é do nome, quando há algo embaixo dele: um nome comprido ocupa duas linhas.
const NAME: f32 = 0.66;

/// A casa de uma arma por dentro da moldura.
fn inside(cell: [i32; 4]) -> [i32; 4] {
    [cell[0] + 9, cell[1] + 5, cell[2] - 9, cell[3] - 5]
}

fn name_ends([_, t, _, b]: [i32; 4], below: bool) -> i32 {
    let part = if below { NAME } else { 1.0 };
    t + ((b - t) as f32 * part) as i32
}

/// Uma arma: o nome e, embaixo, quantas há ou onde ela está no corpo. Cheia por baixo = no corpo.
fn draw_slot(canvas: &Canvas, slot: Option<&Slot>, cell: [i32; 4]) {
    let Some(slot) = slot else {
        return canvas.frame(cell, 2, EMPTY);
    };
    let (edge, thick) = if slot.on { (PICKED, 6) } else { (STEEL, 2) };
    canvas.frame(cell, thick, edge);
    let [l, t, r, b] = inside(cell);
    let below = match (slot.mark, slot.count) {
        ("", None) => None,
        ("", Some(count)) => Some((count.to_string(), SOFT)),
        (mark, None) => Some((mark.to_owned(), PLACE)),
        (mark, Some(count)) => Some((format!("{count}  {mark}"), PLACE)),
    };
    let low = name_ends([l, t, r, b], below.is_some());
    canvas.text_to_fit(&slot.name, [l, t, r, low], LETTERS, INK, DT_CENTER);
    if let Some((text, ink)) = below {
        canvas.text_to_fit(&text, [l, low, r, b], LETTERS, ink, DT_CENTER);
    }
}

/// Uma fileira de armas, para um jogo que já entrega o resto do HUD.
fn draw_cells(cells: &[Option<Slot>]) -> Result<Canvas> {
    let canvas = Canvas::new(STRIP)?;
    let wide = STRIP.0 as i32 / cells.len().max(1) as i32;
    for (i, slot) in cells.iter().enumerate() {
        let x = i as i32 * wide;
        draw_slot(
            &canvas,
            slot.as_ref(),
            [x + 5, 5, x + wide - 5, STRIP.1 as i32 - 5],
        );
    }
    Ok(canvas)
}

/// O nome da arma na mão, e o da faca.
const HELD: [i32; 2] = [54, 26];
const KNIFE: [i32; 2] = [38, 22];

/// O preto é o que não aparece.
fn draw_status(status: &Status, friends: &[Mate]) -> Result<Canvas> {
    let canvas = Canvas::new(PAPER)?;
    let (width, height) = (PAPER.0 as f32, PAPER.1 as f32);
    let area = |i: usize| {
        let [x, y, w, h] = STATUS[i].from;
        [x * width, y * height, (x + w) * width, (y + h) * height].map(|v| v.round() as i32)
    };
    let [l, t, r, mut b] = area(0);
    if !friends.is_empty() {
        draw_friends(&canvas, friends, [l, t, r, b]);
        b = t + 56;
    }
    let middle = (t + b) / 2;
    // Com colete, a vida cede um terço da altura.
    let split = if status.armor.is_some() {
        b - 34
    } else {
        b - 6
    };
    canvas.bar(
        [l + 8, t + 8, r - 8, split],
        status.life,
        level(status.life),
    );
    if let Some(armor) = status.armor {
        canvas.bar([l + 8, middle.max(split + 6), r - 8, b - 6], armor, STEEL);
    }

    let [l, t, r, b] = area(1);
    let numbers = if status.ammo.is_some() {
        r - 300
    } else {
        r - 8
    };
    let name = [l + 10, t, numbers, b];
    canvas.text_to_fit(&status.weapon, name, HELD, INK, DT_LEFT);
    if let Some([loaded, spare]) = status.ammo {
        let ink = if loaded == 0 { DYING } else { INK };
        let to = [r - 300, t, r - 128, b];
        canvas.text(&loaded.to_string(), to, (118, 600), ink, DT_RIGHT);
        let to = [r - 118, t + 40, r - 8, b];
        canvas.text(&format!("/ {spare}"), to, (50, 400), SOFT, DT_LEFT);
    }

    if let Some((name, edge)) = &status.knife {
        let [l, t, r, b] = area(2);
        canvas.text_to_fit(name, [l + 10, t, l + 330, b], KNIFE, SOFT, DT_LEFT);
        let line = [l + 344, t + 26, r - 8, b - 26];
        canvas.bar(line, *edge, if *edge > 0.25 { STEEL } else { DYING });
    }

    let [l, t, r, b] = area(3);
    let (wide, tall) = ((r - l) / 4, (b - t) / 2);
    for (i, slot) in status.slots.iter().enumerate() {
        let (x, y) = (l + (i as i32 % 4) * wide, t + (i as i32 / 4) * tall);
        draw_slot(
            &canvas,
            slot.as_ref(),
            [x + 5, y + 5, x + wide - 5, y + tall - 5],
        );
    }

    let [l, t, r, b] = area(4);
    let half = (l + r) / 2;
    for (text, [from, to]) in status.buttons.iter().zip([[l, half], [half, r]]) {
        let cell = [from + 5, t + 5, to - 5, b - 5];
        canvas.frame(cell, 2, STEEL);
        canvas.text(text, cell, (38, 600), INK, DT_CENTER);
    }
    Ok(canvas)
}

/// Do azul, verde e vermelho do Windows para vermelho, verde, azul e alfa. O desenho é claro sobre preto: o alfa é o mais claro deles,
/// e a cor já fica multiplicada por ele.
fn clear_back(pixels: &[u8]) -> Vec<u8> {
    let points = pixels.as_chunks::<4>().0.iter();
    points
        .flat_map(|&[b, g, r, _]| [r, g, b, r.max(g).max(b)])
        .collect()
}

/// De quanto em quanto tempo ver se há algo novo a desenhar.
const LOOK: Duration = Duration::from_millis(30);

#[derive(Debug, Clone, PartialEq)]
enum Page {
    Whole(Box<Status>),
    Cells(Vec<Option<Slot>>),
}

/// A folha de um [`Status`]: o jogo diz os números, ela desenha na thread dela e entrega a camada pronta. Só refaz quando algo muda.
#[derive(Debug)]
pub struct Slate {
    wanted: Mutex<Option<Page>>,
    made: Mutex<Option<ID3D12Resource>>,
}

impl Default for Slate {
    fn default() -> Self {
        Self::new()
    }
}

impl Slate {
    pub const fn new() -> Self {
        Self {
            wanted: Mutex::new(None),
            made: Mutex::new(None),
        }
    }

    /// Rápido: serve na thread do jogo.
    pub fn write(&self, status: Status) {
        self.want(Page::Whole(Box::new(status)));
    }

    /// Idem, só com uma fileira de armas, para [`Layout::strip`].
    pub fn write_cells(&self, cells: Vec<Option<Slot>>) {
        self.want(Page::Cells(cells));
    }

    fn want(&self, page: Page) {
        let mut wanted = self.wanted.lock().unwrap_or_else(PoisonError::into_inner);
        if wanted.as_ref() != Some(&page) {
            *wanted = Some(page);
        }
    }

    /// Para o pintor. Não espera.
    pub(crate) fn sheet(&self) -> Option<ID3D12Resource> {
        self.made.try_lock().ok()?.clone()
    }

    /// Nada mais a mostrar, e nada mais guardado na placa.
    pub fn wipe(&self) {
        *self.wanted.lock().unwrap_or_else(PoisonError::into_inner) = None;
        *self.made.lock().unwrap_or_else(PoisonError::into_inner) = None;
    }

    /// Começa a desenhar. Uma vez, e até o jogo fechar.
    pub fn start(&'static self, log: Log) -> std::io::Result<()> {
        let work = move || {
            // A última desenhada, e a placa dela: só o endereço, para não a segurar.
            let mut drawn: Option<(Page, Vec<Mate>, usize)> = None;
            loop {
                std::thread::sleep(LOOK);
                let wanted = self.wanted.lock();
                let wanted = wanted.unwrap_or_else(PoisonError::into_inner).clone();
                let Some(wanted) = wanted else {
                    drawn = None;
                    continue;
                };
                // Durante o `Present` não dá para saber: fica para a próxima.
                let Some(device) = crate::hooks::device() else {
                    continue;
                };
                let now = Some((wanted, notice::friends(), device.as_raw() as usize));
                if drawn == now {
                    continue;
                }
                let made = now.as_ref().map(|(page, friends, _)| {
                    let canvas = match page {
                        Page::Whole(status) => draw_status(status, friends)?,
                        Page::Cells(cells) => draw_cells(cells)?,
                    };
                    let pixels = clear_back(canvas.pixels());
                    let queue = gpu::compute_queue(&device)?;
                    let queue = (&queue, D3D12_COMMAND_LIST_TYPE_COMPUTE);
                    let format = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
                    upload(&device, queue, canvas.size, format, &pixels)
                });
                match made.transpose() {
                    Ok(texture) => {
                        let wanted = self.wanted.lock().unwrap_or_else(PoisonError::into_inner);
                        // A anterior continua viva em quem ainda a copia.
                        *self.made.lock().unwrap_or_else(PoisonError::into_inner) =
                            texture.filter(|_| wanted.is_some());
                    }
                    Err(e) => return log.line(format!("HUD parado: {e}")),
                }
                drawn = now;
            }
        };
        let thread = std::thread::Builder::new().name("modbridge-hud".into());
        thread.spawn(work).map(drop)
    }

    /// A camada, para `Options::image_overlay`: num painel diante da pessoa, com os pedaços de `layout` indo para a mão.
    pub fn overlay(&self, layout: &'static Layout) -> Option<Overlay> {
        let made = self.made.try_lock().ok()?;
        Some(Overlay {
            texture: made.clone()?,
            place: Place::Panel {
                distance: 1.6,
                width: 2.2,
            },
            wrist: Some(layout),
        })
    }
}

/// A folha pronta destas armas, para as provas do pintor.
#[cfg(test)]
pub(crate) fn sheet_of(
    device: &ID3D12Device,
    queue: &ID3D12CommandQueue,
    cells: &[Option<Slot>],
) -> ID3D12Resource {
    let canvas = draw_cells(cells).unwrap();
    let queue = (queue, D3D12_COMMAND_LIST_TYPE_DIRECT);
    let format = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
    let pixels = clear_back(canvas.pixels());
    upload(device, queue, canvas.size, format, &pixels).unwrap()
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_menu::Row;

    fn save(name: &str, (w, h): (u32, u32), rgba: &[u8]) {
        if let Some(dir) = std::env::var_os("MB_VR_PNG") {
            let path = std::path::Path::new(&dir).join(name);
            mb_vr::png::write_rgb(&path, w, h, rgba).unwrap();
        }
    }

    #[test]
    fn cada_arma_do_corpo_tem_a_sua_casa_na_folha() {
        let slot = |name: &str, mark, on| {
            Some(Slot {
                name: name.into(),
                count: None,
                on,
                mark,
            })
        };
        let cells = [
            slot("Pistola", "quadril D", true),
            slot("Arma longa", "fora do corpo", false),
            None,
        ];
        let canvas = draw_cells(&cells).unwrap();
        let rgba = clear_back(canvas.pixels());
        save("armas-do-corpo.png", canvas.size, &rgba);
        let (w, h) = (STRIP.0 as usize, STRIP.1 as usize);
        let drawn = |third: usize| {
            let from = third * w / 3 + 20;
            (20..h - 20).any(|y| (from..from + w / 3 - 40).any(|x| rgba[(y * w + x) * 4 + 3] > 0))
        };
        assert_eq!([0, 1, 2].map(drawn), [true, true, false]);
    }

    /// Os nomes mais compridos das armas cabem inteiros em cada lugar deles, e a letra dá para ler.
    #[test]
    fn nenhum_nome_de_arma_sai_cortado() {
        let names = [
            "SG-09 R",
            "Blacktail",
            "Handcannon",
            "Broken Butterfly",
            "Chicago Sweeper",
            "Minecart Handgun",
            "Rifle de assalto CQBR",
            "Infinite Rocket Launcher",
            "Lança-foguetes (especial)",
            "Lança-foguetes infinito",
            "Granada incapacitante",
            "Faca de combate do Krauser",
            "Faca de cozinha",
        ];
        let canvas = draw_status(&Status::default(), &[]).unwrap();
        let area = |i: usize| {
            let [_, _, w, h] = STATUS[i].from;
            [w * PAPER.0 as f32, h * PAPER.1 as f32].map(|v| v.round() as i32)
        };
        let [wide, tall] = area(3);
        let cell = inside([5, 5, wide / 4 - 5, tall / 2 - 5]);
        let low = name_ends(cell, true);
        let [held, knife] = [area(1), area(2)];
        for name in names {
            let places = [
                ([cell[2] - cell[0], low - cell[1]], LETTERS),
                ([held[0] - 310, held[1]], HELD),
                ([320, knife[1]], KNIFE),
            ];
            for (size, letters) in places {
                let (letter, lines, whole) = canvas.fit(name, size, letters);
                assert!(whole, "{name} em {size:?}: {letter} {lines:?}");
            }
        }
    }

    /// Com `MB_VR_PNG`, grava a folha para olhar.
    #[test]
    fn o_hud_desenha_cada_pedaco_no_lugar_dele() {
        let slot = |name: &str, count, on| {
            Some(crate::wrist::Slot {
                name: name.into(),
                count,
                on,
                mark: if on { "quadril D" } else { "" },
            })
        };
        let mut status = Status {
            life: 0.4,
            armor: None,
            weapon: "SG-09 R".into(),
            ammo: Some([10, 45]),
            knife: Some(("Faca de combate".into(), 0.7)),
            slots: Default::default(),
            buttons: ["Maleta", "Mapa"],
        };
        status.slots[0] = slot("SG-09 R", Some(10), true);
        status.slots[5] = slot("Granada de mão", Some(2), false);
        status.slots[2] = slot("Lança-foguetes (especial)", None, true);
        status.slots[6] = slot("Chicago Sweeper", None, true);
        let canvas = draw_status(&status, &[]).unwrap();
        let (w, h) = canvas.size;
        let rgba = clear_back(canvas.pixels());
        save("hud.png", canvas.size, &rgba);
        let point = |[x, y]: [f32; 2]| {
            let at = ((y * h as f32) as u32 * w + (x * w as f32) as u32) as usize * 4;
            [rgba[at], rgba[at + 1], rgba[at + 2], rgba[at + 3]]
        };
        let inside = |i: usize, x: f32, y: f32| {
            let [l, t, w, h] = STATUS[i].from;
            point([l + w * x, t + h * y])
        };
        // A vida vai até 0,4 da barra, amarela; fora dos pedaços nada aparece.
        assert_eq!(inside(0, 0.3, 0.5), [0xff, 0xc8, 0x4a, 0xff]);
        assert_eq!(inside(0, 0.6, 0.5), [0; 4]);
        assert_eq!(point([0.5, 0.3]), [0; 4]);
        // Cada pedaço tem algo, e a beira dele fica livre: o pintor não pega o do lado.
        for i in 0..STATUS.len() {
            let all = (0..400).map(|n| inside(i, (n % 40) as f32 / 40.0, (n / 40) as f32 / 10.0));
            assert!(all.into_iter().any(|p| p[3] > 0), "pedaço {i}");
            assert!(
                (0..100).all(|n| inside(i, n as f32 / 100.0, 0.003)[3] == 0),
                "beira {i}"
            );
        }

        // Os amigos dividem o pedaço da vida, sem sair dele: nome e barra de cada um.
        let friend = |name: &str, life| Mate {
            name: name.into(),
            life,
        };
        let friends = [friend("Ana", 0.6), friend("Bia", 0.0)];
        let with = draw_status(&status, &friends).unwrap();
        let with = clear_back(with.pixels());
        save("hud-amigos.png", (w, h), &with);
        let [l, t, wide, tall] = STATUS[0].from;
        let point = |x: f32, y: f32| {
            let (x, y) = (l + wide * x, t + tall * y);
            with[((y * h as f32) as u32 * w + (x * w as f32) as u32) as usize * 4 + 3] > 0
        };
        assert!(point(0.3, 0.3), "a vida de quem joga continua ali");
        assert!(point(0.1, 0.9) && !point(0.28, 0.9), "a de Ana vai a 0,6");
        assert!(!point(0.8, 0.8), "não há um terceiro");
        assert_eq!(
            with[(w * h) as usize * 4 * 9 / 10..],
            rgba[(w * h) as usize * 4 * 9 / 10..]
        );
    }

    /// Com `MB_VR_PNG`, grava a folha para olhar.
    #[test]
    fn desenha_as_linhas_e_a_escolhida() {
        let row = |label: &str, value: &str| Row {
            label: label.into(),
            value: value.into(),
        };
        let view = View::Menu(mb_menu::View::Rows {
            title: "ModBridge".into(),
            rows: vec![
                row("Centralizar", "usa para onde você olha"),
                row("Imagem", "Qualidade"),
                row("Tela grande", "fica no headset, sem 3D"),
                row("Conforto", "giro, bordas, posição"),
                row("Sair do VR", "o jogo segue no monitor"),
            ],
            selected: 1,
            hint: String::new(),
            more: [false; 2],
        });
        let canvas = draw(&view).unwrap();
        let (w, h) = canvas.size;
        assert_eq!((w, h), view.size());
        let pixels = canvas.pixels();
        let color = |x: u32, y: u32| {
            let at = ((y * w + x) * 4) as usize;
            rgb(pixels[at + 2], pixels[at + 1], pixels[at])
        };
        let middle = |row: u32| draw::HEAD + row * draw::ROW + draw::ROW / 2;
        assert_eq!(color(30, middle(0)), BACK);
        assert_eq!(color(30, middle(1)), PICKED);
        // Há letras no nome e no valor de cada linha.
        for row in 0..5 {
            let ground = if row == 1 { PICKED } else { BACK };
            let ink = |from: u32, to: u32| (from..to).any(|x| color(x, middle(row)) != ground);
            assert!(ink(44, 400) && ink(500, w - 44), "linha {row}");
        }
        let points = pixels.as_chunks::<4>().0.iter();
        let rgba: Vec<u8> = points.flat_map(|p| [p[2], p[1], p[0], 255]).collect();
        save("painel.png", (w, h), &rgba);
    }
}
