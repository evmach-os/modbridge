# Loader OpenXR da Khronos

Cópia sem alterações de <https://github.com/KhronosGroup/OpenXR-SDK>, tag `release-1.1.65`
(`24a1f2b92d212501a2b1b8d30ffd53abf55fcfa8`), só com o que o Windows precisa. O `build.rs` do `mb-vr` compila e liga
estaticamente.

- OpenXR: `Apache-2.0 OR MIT` ([Apache-2.0](LICENSES/Apache-2.0.txt), [MIT](LICENSES/MIT.txt)); poucos arquivos são só
  `Apache-2.0` (ver o cabeçalho de cada um).
- JsonCpp (`src/jsoncpp`): domínio público ou MIT ([texto](src/jsoncpp/LICENSE)).

Para atualizar: trocar os arquivos pelos da nova tag e mudar a versão aqui.
