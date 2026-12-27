//! O loader de verdade num PC sem runtime OpenXR. Fica num processo só dele porque muda uma
//! variável de ambiente (só deste processo).
#![cfg(windows)]

use mb_vr::VrError;
use mb_vr::openxr::OpenXrRuntime;

#[test]
fn runtime_ausente_da_erro_legivel() {
    // SAFETY: é o único teste do processo e nada mais lê o ambiente agora.
    unsafe { std::env::set_var("XR_RUNTIME_JSON", "Z:\\nao-existe\\runtime.json") };
    for _ in 0..3 {
        let e = OpenXrRuntime::connect("Teste").err().unwrap();
        assert!(matches!(e, VrError::RuntimeMissing(_)), "{e:?}");
        assert!(e.to_string().contains("nenhum runtime OpenXR ativo"), "{e}");
    }
}
