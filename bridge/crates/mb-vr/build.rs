//! Compila o loader OpenXR da Khronos (vendor/openxr-loader) e liga estaticamente.
//! Assim o jogo não precisa de `openxr_loader.dll`: não há nada para copiar à mão.

fn main() {
    println!("cargo:rerun-if-changed=build.rs");
    println!("cargo:rerun-if-changed=vendor/openxr-loader");
    if std::env::var("CARGO_CFG_TARGET_OS").as_deref() != Ok("windows") {
        return;
    }
    let raiz = "vendor/openxr-loader";
    let mut cc = cc::Build::new();
    cc.cpp(true)
        .std("c++17")
        .warnings(false)
        .flag_if_supported("/EHsc")
        .flag_if_supported("/utf-8")
        .define("XR_OS_WINDOWS", None)
        .define("XR_USE_PLATFORM_WIN32", None)
        .define("WIN32_LEAN_AND_MEAN", None)
        .define("NOMINMAX", None)
        .include(format!("{raiz}/include"))
        .include(format!("{raiz}/src"))
        .include(format!("{raiz}/src/common"))
        .include(format!("{raiz}/src/loader"))
        .include(format!("{raiz}/src/jsoncpp/include"));
    for arquivo in [
        "loader/api_layer_interface.cpp",
        "loader/loader_core.cpp",
        "loader/loader_init_data.cpp",
        "loader/loader_instance.cpp",
        "loader/loader_logger.cpp",
        "loader/loader_logger_recorders.cpp",
        "loader/loader_properties.cpp",
        "loader/manifest_file.cpp",
        "loader/runtime_interface.cpp",
        "loader/xr_generated_loader.cpp",
        "common/filesystem_utils.cpp",
        "common/object_info.cpp",
        "jsoncpp/src/lib_json/json_reader.cpp",
        "jsoncpp/src/lib_json/json_value.cpp",
        "jsoncpp/src/lib_json/json_writer.cpp",
        "xr_generated_dispatch_table_core.c",
    ] {
        cc.file(format!("{raiz}/src/{arquivo}"));
    }
    cc.compile("mb_openxr_loader");
    println!("cargo:rustc-link-lib=advapi32");
}
