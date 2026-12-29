# Resident Evil 4 (2005): notas de quem desenvolve

Guia para jogar: [docs/jogos/re4-2005](../../docs/jogos/re4-2005/README.md). Código: `bridge/adapters/re4-2005/dll`.

| Pergunta | Resposta |
| --- | --- |
| Executável | `Bin32\bio4.exe`, **32 bits**, Steam 254700 |
| Versão | 1.1.0. O arquivo diz sempre 1.0.0: quem decide é a data da compilação (`5A6192E5`) e o tamanho na memória (`0137D000`) |
| Imagem | DirectX 9. O DLSS e os quadros gerados rodam em `modbridge-imagem.exe`, de 64 bits, ao lado |
| Entrada | `dinput8.dll`, a nossa proxy |
| Saves | nuvem da Steam, versão 011 (`mb-loader::steam_saves`) |
| Opções | `config.ini` em Documentos; com o mod, uma cópia |
| Online | não tem |

Compilar: `cargo build --release --target i686-pc-windows-msvc -p mb-re4-2005-dll` e `cargo build --release -p mb-image-host`. O pacote junta
os três arquivos em `dist/Bin32`, que não vai para o repositório (`tools/publish.ps1`).
