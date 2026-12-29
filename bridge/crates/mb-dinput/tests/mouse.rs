//! Com o DirectInput de verdade, sem mexer no mouse de ninguém: as chamadas do jogo seguem respondendo como antes.

#![cfg(windows)]

use windows::Win32::Devices::HumanInterfaceDevice::{
    DIMOUSESTATE, DirectInput8Create, GUID_SysKeyboard, GUID_SysMouse, IDirectInput8W,
    IDirectInputDevice8W,
};
use windows::Win32::System::LibraryLoader::GetModuleHandleW;
use windows::core::{GUID, Interface};

#[test]
fn the_game_keeps_reading_its_devices() {
    // SAFETY: uso comum do DirectInput, com ponteiros locais.
    unsafe {
        let module = GetModuleHandleW(None).unwrap();
        let open = || {
            let mut input = std::ptr::null_mut();
            DirectInput8Create(
                module.into(),
                0x0800,
                &IDirectInput8W::IID,
                &mut input,
                None,
            )
            .unwrap();
            IDirectInput8W::from_raw(input)
        };
        let device = |input: &IDirectInput8W, which: &GUID| {
            let mut out: Option<IDirectInputDevice8W> = None;
            input.CreateDevice(which, &mut out, None).unwrap();
            out.unwrap()
        };
        let mut state = DIMOUSESTATE::default();
        let mut read = |d: &IDirectInputDevice8W| {
            d.GetDeviceState(size_of::<DIMOUSESTATE>() as u32, (&raw mut state).cast())
                .map_err(|e| e.code())
        };
        let before = read(&device(&open(), &GUID_SysMouse));

        mb_dinput::start().unwrap();
        mb_dinput::start().unwrap();
        let input = open();
        let (mouse, keyboard) = (
            device(&input, &GUID_SysMouse),
            device(&input, &GUID_SysKeyboard),
        );
        // Sem ter sido adquirido, ele recusa: o mesmo erro com e sem nós, e nada é contado.
        assert_eq!(read(&mouse), before);
        assert!(before.is_err() && read(&keyboard).is_err());
        assert_eq!((mb_dinput::reads(), mb_dinput::take()), (0, [0, 0]));
    }
}
