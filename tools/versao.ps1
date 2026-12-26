<#
.SYNOPSIS
    A versão do ModBridge, num comando só: grava em todos os arquivos, ou confere se estão todos iguais.

.DESCRIPTION
    Quem manda é a tag: ao criar a tag v0.8.0, o .github/workflows/release.yml roda este script com ela, gera o pacote e
    prepara a mesma mudança para a main. Use à mão só para testar uma versão no seu computador.

.EXAMPLE
    ./tools/versao.ps1              # confere e mostra a versão atual
.EXAMPLE
    ./tools/versao.ps1 0.8.0        # grava (aceita também v0.8.0 e 0.8.0-beta.1)
#>
[CmdletBinding()]
param([string]$Versao = '')

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

# Arquivo, expressão (o grupo "v" é a versão) e formato: completa (0.8.0-beta.1), numeros (0.8.0), quatro (0.8.0.0), virgulas (0,8,0,0).
$n = '\d+\.\d+\.\d+'
$full = "$n(?:-[0-9A-Za-z.-]+)?"
$places = @(
    @('bridge/Cargo.toml', "(?m)^version = ""(?<v>$full)""", 'completa'),
    @('games/minecraft/gradle.properties', "(?m)^mod_version=(?<v>$full)", 'completa'),
    @('games/minecraft/src/main/java/com/evmach/modbridge/core/ModBridgeCore.java', "SHIM_VERSION = ""(?<v>$full)""", 'completa'),
    @('host/Directory.Build.props', "<Version>(?<v>$full)</Version>", 'completa'),
    @('host/Directory.Build.props', "<AssemblyVersion>(?<v>$n\.0)</AssemblyVersion>", 'quatro'),
    @('host/Directory.Build.props', "<FileVersion>(?<v>$n\.0)</FileVersion>", 'quatro'),
    @('tools/mb-blender/mb_blender/blender_manifest.toml', "(?m)^version = ""(?<v>$full)""", 'completa'),
    @('games/skyrim/plugin/CMakeLists.txt', "project\(ModBridgeSkse VERSION (?<v>$n) ", 'numeros'),
    @('games/skyrim/plugin/src/ModBridge.rc', '(?m)^ FILEVERSION (?<v>\d+,\d+,\d+,0)', 'virgulas'),
    @('games/skyrim/plugin/src/ModBridge.rc', '(?m)^ PRODUCTVERSION (?<v>\d+,\d+,\d+,0)', 'virgulas'),
    @('games/skyrim/plugin/src/ModBridge.rc', """FileVersion"", ""(?<v>$n)""", 'numeros'),
    @('games/skyrim/plugin/src/ModBridge.rc', """ProductVersion"", ""(?<v>$n)""", 'numeros')
)

function Read-Raw([string]$file) { [IO.File]::ReadAllText((Join-Path $root $file)) }

function Write-Raw([string]$file, [string]$text) {
    $path = Join-Path $root $file
    $head = [IO.File]::ReadAllBytes($path)
    $bom = $head.Length -ge 3 -and $head[0] -eq 0xEF -and $head[1] -eq 0xBB -and $head[2] -eq 0xBF
    [IO.File]::WriteAllText($path, $text, (New-Object Text.UTF8Encoding($bom)))
}

function Format-Version([string]$version, [string]$kind) {
    $numbers = ($version -split '-')[0]
    switch ($kind) {
        'completa' { $version }
        'numeros' { $numbers }
        'quatro' { "$numbers.0" }
        'virgulas' { ($numbers -replace '\.', ',') + ',0' }
    }
}

function Get-Match($place) {
    $found = [regex]::Matches((Read-Raw $place[0]), $place[1])
    if ($found.Count -ne 1) { throw "$($place[0]): esperava a versão uma vez, achei $($found.Count) (atualize tools/versao.ps1)." }
    $found[0].Groups['v']
}

# Os pacotes do próprio bridge no Cargo.lock (sem "source"): sem isto, cargo --locked recusa a versão nova.
$lockFile = 'bridge/Cargo.lock'
$lockPattern = '(?m)^(name = "(?:mb-[^"]+|modbridge-bridge-app)"\r?\nversion = ")([^"]+)(")(?!\r?\nsource)'

if ($Versao) {
    $new = $Versao.Trim() -replace '^v', ''
    if ($new -notmatch "^$full$") { throw "Versão inválida: '$Versao'. Use 0.8.0 ou 0.8.0-beta.1 (com ou sem o v)." }
    foreach ($place in $places) {
        $group = Get-Match $place
        $text = Read-Raw $place[0]
        Write-Raw $place[0] ($text.Substring(0, $group.Index) + (Format-Version $new $place[2]) + $text.Substring($group.Index + $group.Length))
    }
    Write-Raw $lockFile ([regex]::Replace((Read-Raw $lockFile), $lockPattern, { param($m) $m.Groups[1].Value + $new + $m.Groups[3].Value }))
}

$current = (Get-Match $places[0]).Value
$wrong = @()
foreach ($place in $places) {
    $value = (Get-Match $place).Value
    $expected = Format-Version $current $place[2]
    if ($value -ne $expected) { $wrong += "$($place[0]): $value (esperado $expected)" }
}
$locked = [regex]::Matches((Read-Raw $lockFile), $lockPattern)
if ($locked.Count -eq 0) { $wrong += "${lockFile}: não achei os pacotes do bridge" }
foreach ($m in $locked) {
    if ($m.Groups[2].Value -ne $current) { $wrong += "${lockFile}: $($m.Groups[2].Value) (esperado $current)"; break }
}
if ($wrong.Count) { throw "A versão não está igual em todos os arquivos. Rode ./tools/versao.ps1 <versão>.`n$($wrong -join "`n")" }
Write-Output $current
