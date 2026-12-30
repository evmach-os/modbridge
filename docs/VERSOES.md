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

**Os mods dos jogos têm versão própria**, no [modbridge-conectores](https://github.com/evmach-os/modbridge-conectores/blob/main/docs/VERSOES.md). O pacote do ModBridge não leva nenhum, só uma
cópia do catálogo deles, e a CI para sem ele. Por isso, quando uma versão muda o que os mods precisam (`needs`), a ordem é: `main` do ModBridge, conectores presos a esse commit e
publicados, e só então a tag `v*`.

- **Formato:** `v1.2.3`. Com sufixo (`v1.2.3-beta.1`), sai marcada como pré-lançamento.
- **Também dá pelo site:** em Releases › Draft a new release, crie a tag ali. O pacote é anexado quando a CI terminar.
- **Só administrador** cria, muda ou apaga tags `v*`, e a tag precisa estar num commit da `main`.
- **Ensaiar sem publicar:** Actions › Versão › Run workflow. O pacote fica nos arquivos da execução.

## Como o ModBridge se atualiza

Cada ModBridge lê a lista pública de releases, avisa e troca o próprio `.exe` ([STUDIO.md](STUDIO.md#atualizar-o-modbridge)). Para uma release servir:

- o zip se chama `ModBridge-<versão>-windows-x64.zip` e vem com o `SHA256SUMS.txt`. A CI anexa os dois na mesma hora; sem eles, ninguém é avisado;
- dentro do zip há um `PACOTE.txt` ([pacote.ps1](../tools/pacote.ps1)): a versão e a soma de cada arquivo. A troca só mexe no que está nele. **Sem ele, a
  versão não entra pela atualização**;
- os arquivos ficam soltos na pasta do pacote, sem subpastas;
- `ModBridge.exe conferir-versao <arquivo>` escreve a versão no arquivo e sai. A CI faz essa pergunta antes de publicar, e o ModBridge antes de trocar.

**A 0.8.0 não sabe se atualizar.** Quem está nela baixa a próxima versão à mão, uma vez, e extrai por cima.

**Ordem das versões:** `0.8.0` < `0.8.1-beta.1` < `0.8.1-beta.2` < `0.8.1`. O ModBridge só oferece o que é mais novo que ele: quem recebeu a `0.8.1-beta.1` por
fora não é levado de volta à `0.8.0`, e é avisado da próxima beta e da `0.8.1`. Para isso a beta precisa ser compilada com o número dela
(`$env:MODBRIDGE_VERSAO = '0.8.1-beta.1'`); sem ele sai `0.8.0-N-g...` ou `0.0.0-dev`, que não avisa ninguém de betas. Voltar só acontece se a pessoa pedir.

As notas da release aparecem no aviso como texto, sem HTML nem links. Vale editá-las no site para dizer o que mudou para quem joga.

### Assinar as versões (desligado)

O `SHA256SUMS.txt` vem do mesmo lugar que o zip: pega um download estragado, mas não alguém que tomou a conta do GitHub. Para isso existe a assinatura, já
pronta no código e desligada enquanto `PackageSignature.PublicKey` estiver vazia. Para ligar, uma vez:

1. No seu computador, crie a chave e guarde uma cópia fora dele: `openssl ecparam -name prime256v1 -genkey -noout -out modbridge.key`. Ela **não** vai para
   o repositório nem para os segredos do GitHub: quem tomasse a conta também a usaria.
2. `openssl ec -in modbridge.key -pubout` mostra a parte pública. Cole em `PackageSignature.PublicKey` e lance uma versão.

Depois, a cada versão, com o `SHA256SUMS.txt` que a CI publicou:

```bash
openssl dgst -sha256 -sign modbridge.key SHA256SUMS.txt | openssl base64 -A > SHA256SUMS.txt.sig
gh release upload v0.9.1 SHA256SUMS.txt.sig
```

Quem já tem a chave só é avisado da versão quando a assinatura chega, então esse é também o momento em que ela sai para as pessoas. Perder a chave obriga todo
mundo a atualizar à mão uma vez.

## Onde a versão aparece

A CI passa o número na variável `MODBRIDGE_VERSAO`, e dali ele vai para o Studio e as propriedades do `.exe`, o bridge e o
add-on do Blender. No seu computador, `tools/publish.ps1` usa a
última tag (`0.8.0-3-gabc1234` = 3 commits depois da `v0.8.0`); sem ela, a versão é `0.0.0-dev`.

O número do protocolo (`PROTOCOL_MINOR`) é outro e continua no código: só muda quando o contrato cresce.

## O que não vai no pacote

- **Mods dos jogos:** o ModBridge os baixa. O do Skyrim não é baixado: a licença do SKSE não autoriza expressamente redistribuir; quem o compila ao lado o usa.
- **motor-llm:** tem as próprias versões. O `publish.ps1` monta à parte o pacote completo, com os dois, quando o acha no seu computador.
