# Versões

**A tag é a versão.** Nenhum arquivo do repositório guarda o número: não há nada para editar antes de lançar. O processo é o mesmo
do [motor-llm](https://github.com/evmach-os/motor-llm/blob/main/docs/VERSOES.md).

## Lançar

Com a `main` pronta:

```powershell
git tag v0.8.0
git push origin v0.8.0
```

A CI ([versao.yml](../.github/workflows/versao.yml)) roda os testes, compila com essa versão e publica a release com:

- `ModBridge-0.8.0-windows-x64.zip`: o programa, o modo portátil, o LEIA-ME e as licenças;
- `SHA256SUMS.txt`: para conferir o download;
- as notas, montadas com os PRs desde a versão anterior.

Se um teste ou a compilação falhar, nada é publicado.

- **Formato:** `v1.2.3`. Com sufixo (`v1.2.3-beta.1`), sai marcada como pré-lançamento.
- **Também dá pelo site:** em Releases › Draft a new release, crie a tag ali. O pacote é anexado quando a CI terminar.
- **Só administrador** cria, muda ou apaga tags `v*`, e a tag precisa estar num commit da `main`.
- **Ensaiar sem publicar:** Actions › Versão › Run workflow. O pacote fica nos arquivos da execução.

## Onde a versão aparece

A CI passa o número na variável `MODBRIDGE_VERSAO`, e dali ele vai para o Studio e as propriedades do `.exe`, o bridge, o mod do
Minecraft, o plugin do Skyrim e o add-on do Blender. No seu computador, `tools/publish.ps1` e `games/skyrim/scripts/build.ps1` usam a
última tag (`0.8.0-3-gabc1234` = 3 commits depois da `v0.8.0`); sem ela, a versão é `0.0.0-dev`.

O número do protocolo (`PROTOCOL_MINOR`) é outro e continua no código: só muda quando o contrato cresce.

## O que não vai no pacote

- **Skyrim:** a licença do SKSE não autoriza expressamente redistribuir. `publish.ps1 -ComSkyrim` inclui, só para uso próprio.
- **motor-llm:** tem as próprias versões. O `publish.ps1` monta à parte o pacote completo, com os dois, quando o acha no seu computador.
