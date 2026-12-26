# Como contribuir com o ModBridge

Correções, exemplos, adaptadores de jogos e relatos de problema são bem-vindos. Para algo grande, abra antes uma
[issue](https://github.com/evmach-os/modbridge/issues/new/choose) para combinarmos o caminho.

## Preparar

Os requisitos e os comandos de cada parte estão em [docs/COMO-RODAR.md](docs/COMO-RODAR.md). Dá para trabalhar sem nenhum jogo: o
bridge tem um jogo simulado (`--mock`).

```powershell
cd bridge; cargo build --release; cargo test      # bridge (Rust)
dotnet build host/ModBridge.sln                    # Studio, host e SDK (.NET 10)
dotnet test --solution host/ModBridge.sln          # precisa do bridge compilado
cd games/minecraft; ./gradlew build                # mod do Minecraft (Java 25)
```

A estratégia de testes está em [docs/TESTING.md](docs/TESTING.md).

## Regras do código

- **O mod dentro do jogo é fino:** ele lê o estado e aplica comandos. Decisões ficam no host.
- **Só mods próprios:** não acrescente mod ou biblioteca de modding de terceiros como dependência.
- **Nenhum arquivo dos jogos no repositório**, nem código descompilado. O que vem do jogo é lido da instalação de quem usa.
- Nada específico de um jogo no `mb-core`, no `mb-server`, nos protos comuns ou no `ModBridge.Sdk`.
- Todo TODO segue `TODO(fase-N, jogo): descrição`. O CI recusa os outros.
- `proto/motorllm/v1/motorllm.proto` é cópia do [motor-llm](https://github.com/evmach-os/motor-llm): mude lá primeiro.
- Textos, comentários e documentação em português do Brasil.

## Versões e pacotes

A versão vem da tag, e só o administrador cria tags `v*`. Não mude a versão à mão nos arquivos.

1. Em **Releases → Draft a new release**, crie a tag `v0.8.0` a partir da `main` e publique.
2. O GitHub grava 0.8.0 em todos os programas, gera o `ModBridge.exe` e o anexa à release.
3. Aceite o PR **"Versão 0.8.0"**, que deixa a `main` na mesma versão.

`v0.8.0-beta.1` sai como prévia e não mexe na `main`. Para um pacote de teste sem release, use **Actions → Release → Run workflow**.
`./tools/versao.ps1` mostra a versão atual e confere se está igual em todos os arquivos.

## Pull request

Um assunto por pull request, com o motivo e o que foi testado. Aceite o [acordo de contribuição](CLA.md) e siga o
[código de conduta](CODE_OF_CONDUCT.md). Falhas de segurança vão por [SECURITY.md](SECURITY.md).
