# Define MODBRIDGE_VERSAO para compilar neste computador (docs/VERSOES.md). Na release, a CI já a define; aqui, "0.8.0" na
# tag ou "0.8.0-3-gabc1234" (3 commits depois dela). Sem tag, fica vazia e os programas dizem "0.0.0-dev".
# Use com ponto: . ./tools/versao.ps1
if (-not $env:MODBRIDGE_VERSAO -or $env:MODBRIDGE_VERSAO -eq $env:MODBRIDGE_VERSAO_LOCAL) {
    # a definida por este script numa compilação anterior, na mesma janela, não vale para a próxima
    $mbTag = cmd /c "git -C `"$PSScriptRoot`" describe --tags --match v[0-9]* 2>nul"
    $env:MODBRIDGE_VERSAO = if ($mbTag) { "$mbTag".Substring(1) } else { $null }
    $env:MODBRIDGE_VERSAO_LOCAL = $env:MODBRIDGE_VERSAO
}
