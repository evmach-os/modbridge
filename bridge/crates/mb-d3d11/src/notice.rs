//! Os avisos e quem joga junto ([`mb_vr_d3d12::notice`]) por cima da imagem de um jogo em DirectX 11: copia o pedaço que cada folha ocupa,
//! mistura e devolve. Tudo com um estado só nosso no contexto; o do jogo volta inteiro, como estava.

pub(crate) use mb_vr_d3d12::notice::cannot;
pub use mb_vr_d3d12::notice::{Mate, Place, bodies, hold, mates, place, say, trouble, unsay};
use mb_vr_d3d12::notice::{Mix, Now, Order, PROGRAM_11, Sheet, Shown, blend, sheets, showing};
pub(crate) use mb_vr_d3d12::notice::{seen_at, wanted_heads};
use windows::Win32::Foundation::E_FAIL;
use windows::Win32::Graphics::Direct3D::*;
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::core::{Error, Interface, Result};

use crate::feed::made;
use crate::views;

/// O programa que mistura, e o nosso estado do contexto.
struct Mixer {
    context: ID3D11DeviceContext1,
    ours: ID3DDeviceContextState,
    program: ID3D11ComputeShader,
}

/// Uma folha na placa.
struct Loaded {
    points: ID3D11ShaderResourceView,
    /// O pedaço da imagem que ela ocupa, e como o programa o lê e escreve.
    piece: ID3D11Texture2D,
    write: ID3D11UnorderedAccessView,
    constants: ID3D11Buffer,
    at: [u32; 2],
    head: Option<usize>,
    /// O que está em `constants`.
    mix: Mix,
}

/// O que faz as folhas serem refeitas: o que está escrito e a imagem.
type Key = (Shown, [u32; 2], DXGI_FORMAT);

/// Onde a cabeça de um amigo está na imagem, de 0 a 1. `None` = fora dela, ou sem corpo aqui.
pub(crate) type Head = Option<[f32; 2]>;

/// Os avisos numa imagem de um tamanho. As folhas são desenhadas na nossa thread; até ficarem prontas, nada aparece.
#[derive(Default)]
pub(crate) struct Board {
    order: Order<Key, Vec<Sheet>>,
    loaded: Vec<Loaded>,
    /// A imagem de `loaded`.
    onto: Option<([u32; 2], DXGI_FORMAT)>,
    /// A força e as vidas de quem está em `loaded`.
    now: Now,
    heads: Vec<Head>,
    /// Só a partir do primeiro aviso.
    mixer: Option<Mixer>,
    /// Uma imagem que não sabemos escrever, já contada.
    refused: Option<(DXGI_FORMAT, u32)>,
}

impl Board {
    /// `heads`: onde está a cabeça de cada amigo neste quadro. Põe os avisos em cima de `onto`. Na thread do jogo, com o contexto principal.
    pub fn draw(
        &mut self,
        device: &ID3D11Device,
        context: &ID3D11DeviceContext,
        onto: &ID3D11Texture2D,
        heads: &[Head],
    ) -> Result<()> {
        let mut desc = D3D11_TEXTURE2D_DESC::default();
        // SAFETY: textura viva; escreve em `desc`.
        unsafe { onto.GetDesc(&mut desc) };
        let Some((shown, now)) = showing([desc.Width, desc.Height]) else {
            self.order = Order::default();
            self.loaded.clear();
            return Ok(());
        };
        self.heads.clear();
        self.heads.extend_from_slice(heads);
        self.put(device, context, onto, shown, &now).map(drop)
    }

    /// Se desenhou.
    fn put(
        &mut self,
        device: &ID3D11Device,
        context: &ID3D11DeviceContext,
        onto: &ID3D11Texture2D,
        shown: Shown,
        now: &Now,
    ) -> Result<bool> {
        let mut desc = D3D11_TEXTURE2D_DESC::default();
        // SAFETY: textura viva; escreve em `desc`.
        unsafe { onto.GetDesc(&mut desc) };
        let (screen, samples) = ([desc.Width, desc.Height], desc.SampleDesc.Count);
        let Some((order, format)) = blend(desc.Format).filter(|_| samples == 1) else {
            let what = (desc.Format, samples);
            if self.refused.replace(what) != Some(what) {
                cannot(format!(
                    "não sei escrever numa imagem de formato {} com {samples} amostras",
                    desc.Format.0
                ));
            }
            return Ok(false);
        };
        let key = (shown, screen, desc.Format);
        let make = || {
            let (shown, screen, _) = key.clone();
            move || sheets(&shown, screen)
        };
        if let Some(made) = self.order.turn(&key, make) {
            self.loaded.clear();
            let made = made.map_err(|e| Error::new(E_FAIL, e))?;
            if self.mixer.is_none() {
                self.mixer = Some(Mixer::new(device, context)?);
            }
            self.loaded = (made.iter())
                .map(|s| Loaded::new(device, s, format, s.mix(order, 0.0)))
                .collect::<Result<_>>()?;
            self.onto = Some((screen, desc.Format));
        }
        // Enquanto a folha nova é feita, a velha fica, com as vidas de quem está nela.
        if self.order.has(&key) {
            self.now = *now;
        }
        let ready = !self.loaded.is_empty() && self.onto == Some((screen, desc.Format));
        let Some(mixer) = self.mixer.as_ref().filter(|_| ready) else {
            return Ok(false);
        };
        let screen = (screen, self.heads.as_slice());
        mixer.draw(onto, &mut self.loaded, &self.now, screen);
        Ok(true)
    }
}

impl Mixer {
    fn new(device: &ID3D11Device, context: &ID3D11DeviceContext) -> Result<Self> {
        let (mut ours, mut program) = (None, None);
        // SAFETY: device vivo; o programa é o do crate.
        unsafe {
            let one = device.GetCreationFlags() & D3D11_CREATE_DEVICE_SINGLETHREADED.0;
            let flags = match one {
                0 => 0,
                _ => D3D11_1_CREATE_DEVICE_CONTEXT_STATE_SINGLETHREADED.0 as u32,
            };
            device.cast::<ID3D11Device1>()?.CreateDeviceContextState(
                flags,
                &[D3D_FEATURE_LEVEL_11_0],
                D3D11_SDK_VERSION,
                &ID3D11Device::IID,
                None,
                Some(&mut ours),
            )?;
            device.CreateComputeShader(PROGRAM_11, None, Some(&mut program))?;
        }
        Ok(Self {
            context: context.cast()?,
            ours: made(ours)?,
            program: made(program)?,
        })
    }

    fn draw(
        &self,
        onto: &ID3D11Texture2D,
        all: &mut [Loaded],
        now: &Now,
        (screen, heads): ([u32; 2], &[Head]),
    ) {
        let c = &self.context;
        // SAFETY: tudo deste device, na thread que usa o contexto principal; cada pedaço cabe na imagem e tem a mesma família de formato.
        views::ours(|| unsafe {
            let mut theirs = None;
            c.SwapDeviceContextState(&self.ours, Some(&mut theirs));
            c.CSSetShader(&self.program, None);
            for l in all {
                let (mut at, mut now) = (Some(l.at), *now);
                if let Some(i) = l.head {
                    let head = heads.get(i).copied().flatten();
                    at = head.and_then(|h| Sheet::over(l.mix.size, h, screen));
                    now = now.only(i);
                }
                let Some([x, y]) = at else { continue };
                let [width, height] = l.mix.size;
                let part = D3D11_BOX {
                    left: x,
                    top: y,
                    front: 0,
                    right: x + width,
                    bottom: y + height,
                    back: 1,
                };
                c.CopySubresourceRegion(&l.piece, 0, 0, 0, 0, onto, 0, Some(&part));
                let mix = l.mix.with(&now);
                if mix != l.mix {
                    c.UpdateSubresource(&l.constants, 0, None, (&raw const mix).cast(), 0, 0);
                    l.mix = mix;
                }
                c.CSSetConstantBuffers(0, Some(&[Some(l.constants.clone())]));
                c.CSSetShaderResources(0, Some(&[Some(l.points.clone())]));
                c.CSSetUnorderedAccessViews(0, 1, Some(&Some(l.write.clone())), None);
                let [across, down] = mix.groups();
                c.Dispatch(across, down, 1);
                c.CSSetUnorderedAccessViews(0, 1, Some(&None), None);
                c.CopySubresourceRegion(onto, 0, x, y, 0, &l.piece, 0, None);
            }
            // O nosso estado não segura nada entre um quadro e outro.
            c.ClearState();
            if let Some(t) = &theirs {
                c.SwapDeviceContextState(t, None);
            }
        });
    }
}

impl Loaded {
    fn new(device: &ID3D11Device, sheet: &Sheet, format: DXGI_FORMAT, mix: Mix) -> Result<Self> {
        let buffer = |desc: D3D11_BUFFER_DESC, from: *const std::ffi::c_void| {
            let from = D3D11_SUBRESOURCE_DATA {
                pSysMem: from,
                ..Default::default()
            };
            let mut buffer = None;
            // SAFETY: device vivo; `from` tem o tamanho descrito e vive até o fim da chamada.
            unsafe { device.CreateBuffer(&desc, Some(&from), Some(&mut buffer)) }?;
            made(buffer)
        };
        let bytes = size_of_val(sheet.points.as_slice()) as u32;
        let points = buffer(
            D3D11_BUFFER_DESC {
                ByteWidth: bytes,
                Usage: D3D11_USAGE_IMMUTABLE,
                BindFlags: D3D11_BIND_SHADER_RESOURCE.0 as u32,
                MiscFlags: D3D11_RESOURCE_MISC_BUFFER_ALLOW_RAW_VIEWS.0 as u32,
                ..Default::default()
            },
            sheet.points.as_ptr().cast(),
        )?;
        let constants = buffer(
            D3D11_BUFFER_DESC {
                ByteWidth: size_of::<Mix>() as u32,
                Usage: D3D11_USAGE_DEFAULT,
                BindFlags: D3D11_BIND_CONSTANT_BUFFER.0 as u32,
                ..Default::default()
            },
            (&raw const mix).cast(),
        )?;
        let read = D3D11_SHADER_RESOURCE_VIEW_DESC {
            Format: DXGI_FORMAT_R32_TYPELESS,
            ViewDimension: D3D11_SRV_DIMENSION_BUFFEREX,
            Anonymous: D3D11_SHADER_RESOURCE_VIEW_DESC_0 {
                BufferEx: D3D11_BUFFEREX_SRV {
                    FirstElement: 0,
                    NumElements: bytes / 4,
                    Flags: D3D11_BUFFEREX_SRV_FLAG_RAW.0 as u32,
                },
            },
        };
        let piece = D3D11_TEXTURE2D_DESC {
            Width: sheet.size[0],
            Height: sheet.size[1],
            MipLevels: 1,
            ArraySize: 1,
            Format: format,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            BindFlags: D3D11_BIND_UNORDERED_ACCESS.0 as u32,
            ..Default::default()
        };
        let write = D3D11_UNORDERED_ACCESS_VIEW_DESC {
            Format: DXGI_FORMAT_R32_UINT,
            ViewDimension: D3D11_UAV_DIMENSION_TEXTURE2D,
            ..Default::default()
        };
        let (mut seen, mut texture, mut view) = (None, None, None);
        // SAFETY: device vivo; estruturas completas.
        unsafe {
            device.CreateShaderResourceView(&points, Some(&read), Some(&mut seen))?;
            device.CreateTexture2D(&piece, None, Some(&mut texture))?;
            let texture: &ID3D11Texture2D =
                texture.as_ref().ok_or_else(windows::core::Error::empty)?;
            device.CreateUnorderedAccessView(texture, Some(&write), Some(&mut view))?;
        }
        Ok(Self {
            points: made(seen)?,
            piece: made(texture)?,
            write: made(view)?,
            constants,
            at: sheet.at,
            head: sheet.head,
            mix,
        })
    }
}

#[cfg(test)]
mod tests {
    use mb_vr_d3d12::notice::{expected, picture};

    use super::*;

    fn until(mut drawn: impl FnMut() -> bool) {
        while !drawn() {
            std::thread::sleep(std::time::Duration::from_millis(1));
        }
    }

    fn device(kind: D3D_DRIVER_TYPE) -> (ID3D11Device, ID3D11DeviceContext) {
        let (mut device, mut context) = (None, None);
        // SAFETY: estruturas nossas, vivas durante a chamada.
        unsafe {
            D3D11CreateDevice(
                None,
                kind,
                Default::default(),
                D3D11_CREATE_DEVICE_FLAG(0),
                None,
                D3D11_SDK_VERSION,
                Some(&mut device),
                None,
                Some(&mut context),
            )
        }
        .unwrap();
        (device.unwrap(), context.unwrap())
    }

    fn image(
        device: &ID3D11Device,
        [width, height]: [u32; 2],
        format: DXGI_FORMAT,
        points: &[u32],
    ) -> ID3D11Texture2D {
        assert_eq!(points.len() as u32, width * height);
        let desc = D3D11_TEXTURE2D_DESC {
            Width: width,
            Height: height,
            MipLevels: 1,
            ArraySize: 1,
            Format: format,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            BindFlags: D3D11_BIND_RENDER_TARGET.0 as u32,
            ..Default::default()
        };
        let from = D3D11_SUBRESOURCE_DATA {
            pSysMem: points.as_ptr().cast(),
            SysMemPitch: width * 4,
            SysMemSlicePitch: 0,
        };
        let mut texture = None;
        // SAFETY: os pontos têm o tamanho descrito.
        unsafe { device.CreateTexture2D(&desc, Some(&from), Some(&mut texture)) }.unwrap();
        texture.unwrap()
    }

    fn read(image: &ID3D11Texture2D) -> Vec<u32> {
        let mut desc = D3D11_TEXTURE2D_DESC::default();
        // SAFETY: textura viva.
        unsafe { image.GetDesc(&mut desc) };
        let raw = crate::picture::raw(image).unwrap();
        (raw.bytes
            .chunks(raw.pitch as usize)
            .take(desc.Height as usize))
        .flat_map(|l| l[..desc.Width as usize * 4].as_chunks::<4>().0)
        .map(|p| u32::from_le_bytes(*p))
        .collect()
    }

    fn shown(text: &str, lives: &[f32], force: f32) -> (Shown, Now) {
        let names = ["Ana", "Bia", "Caio Henrique", "Duda"];
        let one = |(name, life): (&&str, &f32)| {
            let mate = Mate {
                name: name.to_string(),
                life: *life,
            };
            // Negativa: como no jogo, só quem está bem fica apagado.
            let well = if *life < 1.0 { 1.0 } else { 0.45 };
            (mate, if force < 0.0 { well } else { force })
        };
        let all: Vec<_> = names.iter().zip(lives).map(one).collect();
        picture(text, &all)
    }

    #[test]
    fn every_format_gets_the_right_color_and_the_rest_stays() {
        let (device, context) = device(D3D_DRIVER_TYPE_WARP);
        let size = [1280, 720];
        let (red, blue, ten) = ([0, 8, 16], [16, 8, 0], [0, 10, 20]);
        let of = |strength| shown("Bia abriu uma porta.", &[1.0, 0.3, 0.0], strength);
        let sheets = sheets(&of(1.0).0, size).unwrap();
        let kinds = [
            (DXGI_FORMAT_R8G8B8A8_UNORM, red, 255u32),
            (DXGI_FORMAT_R8G8B8A8_UNORM_SRGB, red, 255),
            (DXGI_FORMAT_R8G8B8A8_TYPELESS, red, 255),
            (DXGI_FORMAT_B8G8R8A8_UNORM, blue, 255),
            (DXGI_FORMAT_B8G8R8A8_UNORM_SRGB, blue, 255),
            (DXGI_FORMAT_B8G8R8A8_TYPELESS, blue, 255),
            (DXGI_FORMAT_R10G10B10A2_UNORM, ten, 1023),
            (DXGI_FORMAT_R10G10B10A2_TYPELESS, ten, 1023),
        ];
        // O segundo fundo é quase branco: nele o nome apagado ganha contorno.
        let colors = [[0.2f32, 0.45, 0.8], [0.85, 0.9, 0.95]];
        for (color, (format, place, most)) in colors.iter().flat_map(|c| kinds.map(|k| (*c, k))) {
            let color = color.map(|v| (v * most as f32).round() as u32);
            // Com pouco no canal de transparência, que tem de continuar.
            let start = 1 << 30 | color.iter().zip(place).map(|(c, s)| c << s).sum::<u32>();
            let plain = vec![start; (size[0] * size[1]) as usize];
            let mut board = Board::default();
            for strength in [0.0, 0.45, 1.0] {
                let (shown, now) = of(strength);
                let onto = image(&device, size, format, &plain);
                until(|| {
                    board
                        .put(&device, &context, &onto, shown.clone(), &now)
                        .unwrap()
                });
                let after = read(&onto);
                let mut covered = vec![false; plain.len()];
                for s in &sheets {
                    for i in 0..s.points.len() {
                        let [x, y] = [i as u32 % s.size[0], i as u32 / s.size[0]];
                        let at = ((y + s.at[1]) * size[0] + x + s.at[0]) as usize;
                        let was = color.map(|v| v as f32 / most as f32);
                        let Some(want) = expected(s, i, &now, 0.0, was) else {
                            continue;
                        };
                        covered[at] = true;
                        assert_eq!(after[at] >> 30, 1);
                        for (shift, want) in place.into_iter().zip(want) {
                            let got = (after[at] >> shift & most) as f32;
                            let want = want * most as f32;
                            assert!(
                                (got - want).abs() <= 1.0,
                                "{format:?} {strength}: {got} {want}"
                            );
                        }
                    }
                }
                let kept = after.iter().zip(&covered).filter(|(_, c)| !**c);
                assert!(kept.clone().all(|(p, _)| *p == start), "{format:?}");
                assert!(kept.count() < plain.len());
            }
        }
        // O que não sabemos escrever fica como estava, sem erro a cada quadro.
        let whole = vec![0u32; 128 * 128];
        let strange = image(&device, [128, 128], DXGI_FORMAT_R32_UINT, &whole);
        let (shown, now) = of(1.0);
        let mut board = Board::default();
        board.put(&device, &context, &strange, shown, &now).unwrap();
        assert!(read(&strange) == whole);
    }

    #[test]
    fn the_life_follows_the_head_and_leaves_with_it() {
        let (device, context) = device(D3D_DRIVER_TYPE_WARP);
        let (size, format) = ([1280, 720], DXGI_FORMAT_R8G8B8A8_UNORM);
        let plain = vec![0xFF40_4040; (size[0] * size[1]) as usize];
        let all = [(
            Mate {
                name: "Ana".into(),
                life: 0.5,
            },
            1.0,
        )];
        let (shown, now) = mb_vr_d3d12::notice::picture_in(Place::Head, "", &all);
        let mut board = Board::default();
        // Onde a imagem mudou: o meio, de lado, e a linha mais baixa.
        let mut changed = |head: Head| {
            board.heads = vec![head];
            let onto = image(&device, size, format, &plain);
            until(|| {
                board
                    .put(&device, &context, &onto, shown.clone(), &now)
                    .unwrap()
            });
            let after = read(&onto);
            let all: Vec<_> = (0..after.len() as u32)
                .filter(|i| after[*i as usize] != plain[0])
                .map(|i| [i % size[0], i / size[0]])
                .collect();
            let of = |i: usize| all.iter().map(move |p| p[i]);
            of(0)
                .min()
                .map(|left| [(left + of(0).max().unwrap()) / 2, of(1).max().unwrap()])
        };
        let near = |at: [u32; 2], want: [u32; 2]| (0..2).all(|i| at[i].abs_diff(want[i]) <= 12);
        assert!(near(changed(Some([0.5, 0.5])).unwrap(), [640, 354]));
        assert!(near(changed(Some([0.25, 0.75])).unwrap(), [320, 534]));
        assert_eq!(changed(None), None);
    }

    /// Tudo o que o jogo pode ter ligado nas partes que tocamos, e um pouco das outras.
    #[derive(PartialEq)]
    struct Bound {
        programs: (
            Option<ID3D11ComputeShader>,
            Option<ID3D11VertexShader>,
            Option<ID3D11PixelShader>,
        ),
        constants: [[Option<ID3D11Buffer>; 3]; 2],
        ranges: [[u32; 3]; 2],
        sources: [[Option<ID3D11ShaderResourceView>; 3]; 2],
        samplers: [Option<ID3D11SamplerState>; 2],
        writes: [Option<ID3D11UnorderedAccessView>; 2],
        targets: (
            [Option<ID3D11RenderTargetView>; 2],
            Option<ID3D11DepthStencilView>,
        ),
        blend: (Option<ID3D11BlendState>, [f32; 4], u32),
        views: (u32, [D3D11_VIEWPORT; 2]),
        predicate: (Option<ID3D11Predicate>, bool),
        topology: D3D_PRIMITIVE_TOPOLOGY,
    }

    fn bound(c: &ID3D11DeviceContext1) -> Bound {
        let mut b = Bound {
            programs: Default::default(),
            constants: Default::default(),
            ranges: Default::default(),
            sources: Default::default(),
            samplers: Default::default(),
            writes: Default::default(),
            targets: Default::default(),
            blend: Default::default(),
            views: (2, Default::default()),
            predicate: Default::default(),
            topology: Default::default(),
        };
        // SAFETY: cada saída tem o tamanho pedido.
        unsafe {
            c.CSGetShader(&mut b.programs.0, None, None);
            c.VSGetShader(&mut b.programs.1, None, None);
            c.PSGetShader(&mut b.programs.2, None, None);
            let [first, count] = &mut b.ranges;
            let (first, count) = (first.as_mut_ptr(), count.as_mut_ptr());
            c.CSGetConstantBuffers1(
                0,
                3,
                Some(b.constants[0].as_mut_ptr()),
                Some(first),
                Some(count),
            );
            c.PSGetConstantBuffers(0, Some(&mut b.constants[1]));
            c.CSGetShaderResources(0, Some(&mut b.sources[0]));
            c.PSGetShaderResources(0, Some(&mut b.sources[1]));
            c.CSGetSamplers(0, Some(&mut b.samplers));
            c.CSGetUnorderedAccessViews(0, Some(&mut b.writes));
            c.OMGetRenderTargets(Some(&mut b.targets.0), Some(&mut b.targets.1));
            c.OMGetBlendState(
                Some(&mut b.blend.0),
                Some(&mut b.blend.1),
                Some(&mut b.blend.2),
            );
            c.RSGetViewports(&mut b.views.0, Some(b.views.1.as_mut_ptr()));
            let mut value = Default::default();
            c.GetPredication(Some(&mut b.predicate.0), Some(&mut value));
            b.predicate.1 = value.as_bool();
            b.topology = c.IAGetPrimitiveTopology();
        }
        b
    }

    fn the_game_finds_everything_as_it_left(kind: D3D_DRIVER_TYPE) {
        let (device, context) = device(kind);
        let c: ID3D11DeviceContext1 = context.cast().unwrap();
        let size = [1280, 720];
        let plain = vec![0xFF80_8080; (size[0] * size[1]) as usize];
        let format = DXGI_FORMAT_R8G8B8A8_UNORM;
        let onto = image(&device, size, format, &plain);
        // SAFETY: tudo vivo até o fim, nesta thread.
        unsafe {
            let mut program = None;
            device
                .CreateComputeShader(PROGRAM_11, None, Some(&mut program))
                .unwrap();
            let buffer = |bind: D3D11_BIND_FLAG| {
                let desc = D3D11_BUFFER_DESC {
                    ByteWidth: 1024,
                    BindFlags: bind.0 as u32,
                    ..Default::default()
                };
                let mut b = None;
                device.CreateBuffer(&desc, None, Some(&mut b)).unwrap();
                b
            };
            let constants = [(); 3].map(|()| buffer(D3D11_BIND_CONSTANT_BUFFER));
            let paper = |_| crate::grow::Paper::new(&device, [64, 64], format).unwrap();
            let papers = [0; 5].map(paper);
            let mut target = None;
            device
                .CreateRenderTargetView(&onto, None, Some(&mut target))
                .unwrap();
            let mut sampler = None;
            let desc = D3D11_SAMPLER_DESC {
                Filter: D3D11_FILTER_MIN_MAG_MIP_POINT,
                AddressU: D3D11_TEXTURE_ADDRESS_WRAP,
                AddressV: D3D11_TEXTURE_ADDRESS_WRAP,
                AddressW: D3D11_TEXTURE_ADDRESS_WRAP,
                ComparisonFunc: D3D11_COMPARISON_NEVER,
                ..Default::default()
            };
            device
                .CreateSamplerState(&desc, Some(&mut sampler))
                .unwrap();
            let mut blend = None;
            let mut desc = D3D11_BLEND_DESC::default();
            desc.RenderTarget[0] = D3D11_RENDER_TARGET_BLEND_DESC {
                BlendEnable: true.into(),
                SrcBlend: D3D11_BLEND_ONE,
                DestBlend: D3D11_BLEND_ONE,
                BlendOp: D3D11_BLEND_OP_ADD,
                SrcBlendAlpha: D3D11_BLEND_ONE,
                DestBlendAlpha: D3D11_BLEND_ONE,
                BlendOpAlpha: D3D11_BLEND_OP_ADD,
                RenderTargetWriteMask: 7,
            };
            device.CreateBlendState(&desc, Some(&mut blend)).unwrap();
            // Uma condição já respondida com "não desenhe": as cópias sem um estado nosso não sairiam.
            let mut predicate = None;
            let desc = D3D11_QUERY_DESC {
                Query: D3D11_QUERY_OCCLUSION_PREDICATE,
                MiscFlags: 0,
            };
            device.CreatePredicate(&desc, Some(&mut predicate)).unwrap();
            let predicate = predicate.unwrap();
            c.Begin(&predicate);
            c.End(&predicate);

            c.CSSetShader(program.as_ref(), None);
            let (first, count) = ([0, 16, 32], [16; 3]);
            c.CSSetConstantBuffers1(
                0,
                3,
                Some(constants.as_ptr()),
                Some(first.as_ptr()),
                Some(count.as_ptr()),
            );
            c.PSSetConstantBuffers(0, Some(&constants));
            let sources = [0, 1, 2].map(|i: usize| Some(papers[i].read.clone()));
            c.CSSetShaderResources(0, Some(&sources));
            c.PSSetShaderResources(0, Some(&sources));
            c.CSSetSamplers(0, Some(&[sampler.clone(), sampler.clone()]));
            let writes = [3, 4].map(|i: usize| papers[i].write.clone());
            c.CSSetUnorderedAccessViews(0, 2, Some(writes.as_ptr()), None);
            // A imagem que vai para a tela continua como alvo, como nos jogos.
            c.OMSetRenderTargets(Some(&[target.clone(), None]), None);
            c.OMSetBlendState(blend.as_ref(), Some(&[0.1, 0.2, 0.3, 0.4]), 0xF0F0);
            let area = D3D11_VIEWPORT {
                Width: 33.0,
                Height: 44.0,
                MaxDepth: 1.0,
                ..Default::default()
            };
            c.RSSetViewports(Some(&[area, area]));
            c.IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_LINESTRIP);
            c.SetPredication(&predicate, false);

            let before = bound(&c);
            assert!(before.programs.0.is_some() && before.writes[1].is_some());
            assert!(before.predicate.0.is_some() && before.targets.0[0].is_some());
            let mut board = Board::default();
            for strength in [1.0, 0.7, 0.45] {
                let (shown, now) = shown("Um aviso", &[1.0, 0.0], strength);
                until(|| {
                    board
                        .put(&device, &context, &onto, shown.clone(), &now)
                        .unwrap()
                });
                assert!(bound(&c) == before, "o estado do jogo mudou");
            }
            c.SetPredication(None, false);
            assert!(read(&onto) != plain, "nada foi desenhado");
        }
    }

    #[test]
    fn the_state_of_the_game_does_not_change() {
        the_game_finds_everything_as_it_left(D3D_DRIVER_TYPE_WARP);
    }

    /// `cargo test -p mb-d3d11 -- --ignored`.
    #[test]
    #[ignore = "precisa da placa de vídeo"]
    fn the_state_of_the_game_does_not_change_on_the_card() {
        the_game_finds_everything_as_it_left(D3D_DRIVER_TYPE_HARDWARE);
    }

    /// `MB_AVISOS` = pasta com `raw/NOME-LxA.bin` (BGRA); as fotos saem em `out`. Com `cargo test -- --ignored --nocapture`.
    #[test]
    #[ignore = "gera fotos e mede"]
    fn photos_and_cost() {
        let folder = std::path::PathBuf::from(std::env::var("MB_AVISOS").unwrap());
        let (device, context) = device(D3D_DRIVER_TYPE_HARDWARE);
        let cases = [
            ("1-cheio-forte", "", vec![1.0], 1.0f32),
            ("1-cheio-apagado", "", vec![1.0], 0.45),
            (
                "1-ferido",
                "Bia abriu uma porta (Cemitério das Cinzas). Está aberta no seu mundo também.",
                vec![0.3],
                1.0,
            ),
            ("4-misto", "", vec![1.0, 0.3, 0.0, 1.0], -1.0),
            ("4-cheio-apagado", "", vec![1.0; 4], 0.45),
        ];
        let query = |kind| {
            let desc = D3D11_QUERY_DESC {
                Query: kind,
                MiscFlags: 0,
            };
            let mut q = None;
            // SAFETY: device vivo.
            unsafe { device.CreateQuery(&desc, Some(&mut q)) }.unwrap();
            q.unwrap()
        };
        for size in [[1280, 720], [2560, 1440]] {
            for photo in ["ds3-branca", "ds3-clara", "ds3-escura"] {
                let name = format!("{photo}-{}x{}", size[0], size[1]);
                let raw = std::fs::read(folder.join(format!("raw/{name}.bin"))).unwrap();
                let points: Vec<u32> = (raw.as_chunks::<4>().0.iter())
                    .map(|p| u32::from_le_bytes(*p))
                    .collect();
                for (case, text, lives, strength) in &cases {
                    let onto = image(&device, size, DXGI_FORMAT_B8G8R8A8_UNORM, &points);
                    let mut board = Board::default();
                    let (what, now) = shown(text, lives, *strength);
                    let mut put = || {
                        board
                            .put(&device, &context, &onto, what.clone(), &now)
                            .unwrap()
                    };
                    let start = std::time::Instant::now();
                    let mut drawn = put();
                    let first = start.elapsed();
                    let mut worst = first;
                    while !drawn {
                        std::thread::sleep(std::time::Duration::from_millis(1));
                        let start = std::time::Instant::now();
                        drawn = put();
                        worst = worst.max(start.elapsed());
                    }
                    let ready = start.elapsed();
                    let bytes: Vec<u8> = read(&onto).iter().flat_map(|p| p.to_le_bytes()).collect();
                    let to = format!("out/{photo}-{case}-{}x{}.bin", size[0], size[1]);
                    std::fs::write(folder.join(to), bytes).unwrap();
                    let mut cpu = std::time::Duration::ZERO;
                    let mut on_card = Vec::new();
                    for _ in 0..200 {
                        let whole = query(D3D11_QUERY_TIMESTAMP_DISJOINT);
                        let marks = [(); 2].map(|()| query(D3D11_QUERY_TIMESTAMP));
                        // SAFETY: consultas deste device; cada resposta tem o tamanho dela.
                        unsafe {
                            context.Begin(&whole);
                            context.End(&marks[0]);
                            let start = std::time::Instant::now();
                            put();
                            cpu += start.elapsed();
                            context.End(&marks[1]);
                            context.End(&whole);
                            let mut rate = D3D11_QUERY_DATA_TIMESTAMP_DISJOINT::default();
                            let mut times = [0u64; 2];
                            let wait = |q: &ID3D11Query, to: *mut std::ffi::c_void, size: usize| {
                                let v = Interface::vtable(&context);
                                let ready = || {
                                    (v.GetData)(context.as_raw(), q.as_raw(), to, size as u32, 0).0
                                        == 0
                                };
                                while !ready() {
                                    std::thread::yield_now();
                                }
                            };
                            wait(&whole, (&raw mut rate).cast(), size_of_val(&rate));
                            for (q, t) in marks.iter().zip(&mut times) {
                                wait(q, std::ptr::from_mut(t).cast(), 8);
                            }
                            if !rate.Disjoint.as_bool() {
                                on_card.push(
                                    (times[1] - times[0]) as f64 * 1000.0 / rate.Frequency as f64,
                                );
                            }
                        }
                    }
                    on_card.sort_by(f64::total_cmp);
                    println!(
                        "DX11 {name} {case}: placa {:.4} ms, processador {:.4} ms, pedir {:.3} ms, pior até aparecer {:.3} ms, aparece em {:.1} ms",
                        on_card[on_card.len() / 2],
                        cpu.as_secs_f64() * 1000.0 / 200.0,
                        first.as_secs_f64() * 1000.0,
                        worst.as_secs_f64() * 1000.0,
                        ready.as_secs_f64() * 1000.0
                    );
                }
            }
        }
    }
}
