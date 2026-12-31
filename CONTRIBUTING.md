# Como contribuir com o ModBridge

Correções, exemplos e relatos de problema são bem-vindos. Os mods dos jogos moram no
[modbridge-conectores](https://github.com/evmach-os/modbridge-conectores), que se baixa ao lado deste. Para algo grande, abra antes uma
[issue](https://github.com/evmach-os/modbridge/issues/new/choose) para combinarmos o caminho.

## Preparar

Os requisitos e os comandos de cada parte estão em [docs/COMO-RODAR.md](docs/COMO-RODAR.md). Dá para trabalhar sem nenhum jogo: o
bridge tem um jogo simulado (`--mock`).

```powershell
cd bridge; cargo build --release; cargo test      # bridge (Rust)
dotnet build host/ModBridge.sln                    # Studio, host e SDK (.NET 10)
dotnet test --solution host/ModBridge.sln          # precisa do bridge compilado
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

Vai trazer um jogo novo? Siga [docs/CRIAR-CONECTOR.md](docs/CRIAR-CONECTOR.md) e as regras de [AGENTS.md](AGENTS.md).

## Pull request

Um assunto por pull request, com o motivo e o que foi testado. Aceite o [acordo de contribuição](CLA.md) e siga o
[código de conduta](CODE_OF_CONDUCT.md). Falhas de segurança vão por [SECURITY.md](SECURITY.md).
