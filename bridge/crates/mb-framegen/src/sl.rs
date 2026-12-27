//! Estruturas do Streamline 2 usadas para separar os olhos no DLSS.
//!
//! Descritas a partir de `sl_consts.h`, `sl_core_types.h`, `sl_dlss.h` e `sl_dlss_d.h`, (c) 2022-2023 NVIDIA CORPORATION, MIT.

use std::ffi::c_void;
use std::mem::offset_of;

pub type Matrix = [[f32; 4]; 4];

pub const DLSS: u32 = 0;
pub const RAY_RECONSTRUCTION: u32 = 1001;
pub const INPUT_COLOR: u32 = 3;
pub const OUTPUT_COLOR: u32 = 4;
pub const VALID_UNTIL_PRESENT: u32 = 1;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Base {
    pub next: *const c_void,
    pub kind: [u32; 4],
    pub version: usize,
}

/// `sl::Constants`, versões 1 e 2 (o mesmo tamanho).
#[repr(C)]
#[derive(Clone, Copy)]
pub struct Constants {
    pub base: Base,
    /// Vetores em linha, sem o tremor.
    pub view_to_clip: Matrix,
    pub clip_to_view: Matrix,
    pub clip_to_lens: Matrix,
    pub clip_to_previous: Matrix,
    pub previous_to_clip: Matrix,
    /// Em pontos da imagem de entrada.
    pub jitter: [f32; 2],
    pub motion_scale: [f32; 2],
    pub pinhole: [f32; 2],
    pub position: [f32; 3],
    pub up: [f32; 3],
    pub right: [f32; 3],
    pub forward: [f32; 3],
    pub near: f32,
    pub far: f32,
    pub fov: f32,
    pub aspect: f32,
    pub invalid_motion: f32,
    pub flags: [u8; 7],
    pub separation: f32,
}

/// Em `Constants::flags`: a imagem anterior não tem relação com esta.
pub const RESET: usize = 3;
pub const CONSTANTS: [u32; 4] = [0xDCD3_5AD7, 0x4BAD_4E4A, 0xC4E0_0CA9, 0xFE3A_B29E];

/// `sl::DLSSOptions`.
#[repr(C)]
#[derive(Clone, Copy)]
pub struct DlssOptions {
    pub base: Base,
    pub mode: u32,
    pub output: [u32; 2],
    pub rest: [u32; 11],
}

/// `sl::DLSSDOptions`: as do Ray Reconstruction.
#[repr(C)]
#[derive(Clone, Copy)]
pub struct RayOptions {
    pub base: Base,
    pub mode: u32,
    pub output: [u32; 2],
    pub middle: [u32; 5],
    pub world_to_view: Matrix,
    pub view_to_world: Matrix,
    pub rest: [u32; 8],
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Resource {
    pub base: Base,
    pub kind: u32,
    pub native: *mut c_void,
    pub memory: *mut c_void,
    pub view: *mut c_void,
    pub state: u32,
    pub rest: [u32; 11],
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Tag {
    pub base: Base,
    pub resource: *const Resource,
    pub buffer: u32,
    pub lifecycle: u32,
    /// Topo, esquerda, largura, altura.
    pub extent: [u32; 4],
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Viewport {
    pub base: Base,
    pub value: u32,
}

const _: () = {
    assert!(size_of::<Constants>() == 456);
    assert!(offset_of!(Constants, jitter) == 352);
    assert!(offset_of!(Constants, position) == 376);
    assert!(offset_of!(Constants, right) == 400);
    assert!(offset_of!(Constants, flags) == 444);
    assert!(offset_of!(Constants, separation) == 452);
    assert!(size_of::<DlssOptions>() == 88);
    assert!(size_of::<RayOptions>() == 224);
    assert!(offset_of!(RayOptions, world_to_view) == 64);
    assert!(size_of::<Resource>() == 112);
    assert!(offset_of!(Resource, native) == 40);
    assert!(offset_of!(Resource, state) == 64);
    assert!(size_of::<Tag>() == 64);
    assert!(size_of::<Viewport>() == 40);
};
