<#
.SYNOPSIS
    Gera dist/ModBridge.exe: um único executável com o Studio e o bridge, sem nenhum mod de jogo.

.DESCRIPTION
    Etapas (cada uma com o tempo gasto):
      1. bridge em release: cargo build --release -p modbridge-bridge-app -p mb-script (modbridge-bridge.exe + modbridge.exe + mb_script.dll)
      2. o catálogo dos conectores (só dados: que jogos existem, as versões e o manifesto de cada uma), do repositório modbridge-conectores.
         É o que mostra os jogos sem internet, e o que deixa quem vem de uma versão com mods dentro continuar com o que já instalou.
      3. pasta de montagem: host/obj/publish/bundle/{bridge/*.exe, drivers/*, catalogo.json}. Os mods chegam por conector, baixados pelo
         próprio ModBridge; tools/conferir-pacote.ps1 recusa a montagem se achar um.
      4. dotnet publish do ModBridge.Studio (single-file, self-contained, win-x64) com
         -p:ModBridgeBundleDir=<montagem>; host/examples e host/nativos entram pelo .csproj (conteúdo
         <saída>/examples e <saída>/nativos, dentro do .exe com IncludeAllContentForSelfExtract)
      5. copia para <Output>/ModBridge.exe e grava <Output>/ModBridge.exe.sha256
      6. pacote completo: <Output>/ModBridge-<versão>-completo.zip com o ModBridge e o motor-llm na mesma pasta. O motor
         vem de -MotorDir (padrão: ../motor-llm/portable; gere antes com .\rodar.ps1 -Acao portable). Só o .exe e os
         avisos de licença são copiados, nunca a pasta de dados. Sem o motor, só avisa.

    Build rápido: sem compressão do single-file por padrão (-Compress liga), sem ReadyToRun e sem
    trimming; -SkipBridge reaproveita o que já foi compilado. Funciona a partir de
    qualquer pasta (caminhos relativos à raiz do repositório).

.EXAMPLE
    ./tools/publish.ps1
.EXAMPLE
    ./tools/publish.ps1 -Compress
.EXAMPLE
    ./tools/publish.ps1 -SkipBridge -Output D:\saida
#>
[CmdletBinding()]
param(
    # Liga a compressão do single-file (.exe menor, build e primeira execução mais lentos).
    [switch]$Compress,
    # Não recompila o bridge; usa bridge/target/release/*.exe já existentes.
    [switch]$SkipBridge,
    # O catalogo.json dos conectores (vazio = baixa o publicado).
    [string]$Catalogo = '',
    # Sem o catálogo, para. Uma versão publicada precisa dele; sem isto, só avisa.
    [switch]$ExigirCatalogo,
    # Configuração do dotnet publish.
    [string]$Configuration = 'Release',
    # Pasta de saída (relativa à raiz do repositório, se não for absoluta).
    [string]$Output = 'dist',
    # Pasta com o MotorLLM.exe do pacote completo (vazio: ../motor-llm/portable).
    [string]$MotorDir = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3.0

# ---------------------------------------------------------------------------
# Caminhos
# ---------------------------------------------------------------------------
$RepoRoot = Split-Path -Parent $PSScriptRoot
$BridgeDir = Join-Path $RepoRoot 'bridge'
# aqui, e não no param: no PowerShell 5.1 o $PSScriptRoot vem vazio lá
if (-not $MotorDir) { $MotorDir = Join-Path (Split-Path -Parent $RepoRoot) 'motor-llm\portable' }
$BridgeRelease = Join-Path $BridgeDir 'target\release'
$BridgeExes = @('modbridge-bridge.exe', 'modbridge.exe', 'mb_script.dll') # a DLL roda os projetos em Lua e TypeScript
$StudioProject = Join-Path $RepoRoot 'host\src\ModBridge.Studio\ModBridge.Studio.csproj'
$WorkDir = Join-Path $RepoRoot 'host\obj\publish'
$BundleDir = Join-Path $WorkDir 'bundle'
$PublishDir = Join-Path $WorkDir 'out'
if (-not [System.IO.Path]::IsPathRooted($Output)) {
    $Output = Join-Path $RepoRoot $Output
}
$Output = [System.IO.Path]::GetFullPath($Output)
$FinalExe = Join-Path $Output 'ModBridge.exe'
$PortableCmd = Join-Path $PSScriptRoot 'ModBridge-portatil.cmd'
$GamepadSetupRs = Join-Path $BridgeDir 'crates\mb-media\src\gamepad_setup.rs'
$CacheDir = Join-Path $PSScriptRoot '.cache'
$CatalogUrl = 'https://raw.githubusercontent.com/evmach-os/modbridge-conectores/catalogo/catalogo.json'

$script:Timings = New-Object System.Collections.Generic.List[object]
$TotalWatch = [System.Diagnostics.Stopwatch]::StartNew()

# ---------------------------------------------------------------------------
# Utilidades
# ---------------------------------------------------------------------------
function Invoke-Step {
    param([string]$Name, [scriptblock]$Body)
    Write-Host ''
    Write-Host "==> $Name" -ForegroundColor Cyan
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    & $Body
    $sw.Stop()
    $script:Timings.Add([pscustomobject]@{ Etapa = $Name; Segundos = [math]::Round($sw.Elapsed.TotalSeconds, 1) })
    Write-Host ('    concluída em {0:0.0} s' -f $sw.Elapsed.TotalSeconds) -ForegroundColor DarkGray
}

function Assert-Command {
    param([string]$Name, [string]$Hint)
    if (-not (Get-Command $Name -ErrorAction SilentlyContinue)) {
        throw "Comando '$Name' não encontrado no PATH. $Hint"
    }
}

function Invoke-Native {
    # Roda um executável e confere o código de saída. Sem 'Stop' durante a execução: cargo, Gradle e dotnet
    # escrevem progresso no stderr, e o PowerShell 5.1 com saída redirecionada trataria isso como erro.
    param([string]$What, [scriptblock]$Command)
    $previous = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        & $Command
    }
    finally {
        $ErrorActionPreference = $previous
    }
    if ($LASTEXITCODE -ne 0) {
        throw "$What falhou (código de saída $LASTEXITCODE)."
    }
}

function Get-VigemInstaller {
    # URL, nome e SHA-256 do instalador oficial do ViGEmBus: fonte única no bridge (gamepad_setup.rs).
    $src = Get-Content -LiteralPath $GamepadSetupRs -Raw
    $url = [regex]::Match($src, 'INSTALLER_URL: &str =\s*"([^"]+)"').Groups[1].Value
    $file = [regex]::Match($src, 'INSTALLER_FILE: &str = "([^"]+)"').Groups[1].Value
    $sha = [regex]::Match($src, 'INSTALLER_SHA256: &str =\s*"([0-9a-f]{64})"').Groups[1].Value
    if (-not $url -or -not $file -or -not $sha) {
        throw "Não achei URL, arquivo ou SHA-256 do instalador do ViGEmBus em $GamepadSetupRs."
    }

    New-Item -ItemType Directory -Force -Path $CacheDir | Out-Null
    $path = Join-Path $CacheDir $file
    $ok = (Test-Path -LiteralPath $path) -and ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() -eq $sha)
    if (-not $ok) {
        Write-Host "    baixando o instalador do ViGEmBus: $url"
        $part = "$path.part"
        Invoke-WebRequest -Uri $url -OutFile $part -UseBasicParsing
        $got = (Get-FileHash -LiteralPath $part -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($got -ne $sha) {
            Remove-Item -LiteralPath $part -Force
            throw "SHA-256 do instalador do ViGEmBus não confere (esperado $sha, obtido $got)."
        }
        Move-Item -LiteralPath $part -Destination $path -Force
    }
    return $path
}

function Format-Size {
    param([long]$Bytes)
    return ('{0:0.0} MB' -f ($Bytes / 1MB))
}

. (Join-Path $PSScriptRoot 'versao.ps1')
$Version = if ($env:MODBRIDGE_VERSAO) { $env:MODBRIDGE_VERSAO } else { '0.0.0-dev' }

Write-Host "ModBridge $Version — publicação ($Configuration, compressão: $(if ($Compress) { 'ligada' } else { 'desligada' }))" -ForegroundColor White
Write-Host "    repositório: $RepoRoot"
Write-Host "    saída:       $Output"

# ---------------------------------------------------------------------------
# 1. Bridge
# ---------------------------------------------------------------------------
Invoke-Step 'Bridge (cargo build --release)' {
    if ($SkipBridge) {
        Write-Host '    -SkipBridge: reaproveitando bridge/target/release.'
    }
    else {
        Assert-Command 'cargo' 'Instale o Rust (https://rustup.rs) ou use -SkipBridge com o bridge já compilado.'
        Push-Location -LiteralPath $BridgeDir
        try {
            Invoke-Native 'cargo build --release -p modbridge-bridge-app -p mb-script' { & cargo build --release -p modbridge-bridge-app -p mb-script }
        }
        finally {
            Pop-Location
        }
    }

    foreach ($exe in $BridgeExes) {
        $path = Join-Path $BridgeRelease $exe
        if (-not (Test-Path -LiteralPath $path)) {
            throw "$path não encontrado. Rode sem -SkipBridge (ou: cd bridge; cargo build --release -p modbridge-bridge-app -p mb-script)."
        }
        Write-Host ("    {0} ({1})" -f $path, (Format-Size (Get-Item -LiteralPath $path).Length))
    }
}

# ---------------------------------------------------------------------------
# 2. Catálogo dos conectores
# ---------------------------------------------------------------------------
Invoke-Step 'Catálogo dos conectores' {
    $script:CatalogFile = Join-Path $WorkDir 'catalogo.json'
    New-Item -ItemType Directory -Force -Path $WorkDir | Out-Null
    if (Test-Path -LiteralPath $script:CatalogFile) { Remove-Item -LiteralPath $script:CatalogFile -Force }
    try {
        if ($Catalogo) { Copy-Item -LiteralPath $Catalogo -Destination $script:CatalogFile }
        else {
            Write-Host "    baixando $CatalogUrl"
            Invoke-WebRequest -Uri $CatalogUrl -OutFile $script:CatalogFile -UseBasicParsing
        }
    }
    catch {
        if ($ExigirCatalogo -or $Catalogo) { throw "Sem o catálogo dos conectores: $_" }
        Write-Warning "Sem o catálogo dos conectores: $_ Este pacote só mostra os jogos depois de baixar a lista, na primeira abertura com internet."
        $script:CatalogFile = $null
    }
}

# ---------------------------------------------------------------------------
# 3. Montagem
# ---------------------------------------------------------------------------
Invoke-Step 'Montagem (bridge + catálogo)' {
    if (Test-Path -LiteralPath $BundleDir) {
        Remove-Item -LiteralPath $BundleDir -Recurse -Force
    }
    $bundleBridge = Join-Path $BundleDir 'bridge'
    New-Item -ItemType Directory -Force -Path $bundleBridge | Out-Null

    foreach ($exe in $BridgeExes) {
        Copy-Item -LiteralPath (Join-Path $BridgeRelease $exe) -Destination (Join-Path $bundleBridge $exe) -Force
    }
    if ($script:CatalogFile) { Copy-Item -LiteralPath $script:CatalogFile -Destination (Join-Path $BundleDir 'catalogo.json') }

    # Instalador oficial do driver do controle virtual (ViGEmBus, licença BSD-3): vai no pacote para instalar sem
    # internet. O bridge procura em drivers/ (ao lado de bridge/) e confere SHA-256 e assinatura antes de usar.
    $bundleDrivers = Join-Path $BundleDir 'drivers'
    New-Item -ItemType Directory -Force -Path $bundleDrivers | Out-Null
    $vigem = Get-VigemInstaller
    Copy-Item -LiteralPath $vigem -Destination (Join-Path $bundleDrivers (Split-Path -Leaf $vigem)) -Force

    # Avisos de licença do que vai compilado no bridge (detector de fala Silero VAD).
    $sileroLicense = Join-Path $RepoRoot 'bridge\crates\mb-media\assets\silero-vad\LICENSE'
    if (Test-Path -LiteralPath $sileroLicense) {
        Copy-Item -LiteralPath $sileroLicense -Destination (Join-Path $BundleDir 'bridge\LICENCA-silero-vad.txt') -Force
    }

    & (Join-Path $PSScriptRoot 'conferir-pacote.ps1') $BundleDir -SemCatalogo:(-not $script:CatalogFile)

    Get-ChildItem -LiteralPath $BundleDir -Recurse -File | ForEach-Object {
        Write-Host ("    {0}" -f $_.FullName.Substring($BundleDir.Length + 1))
    }
}

# ---------------------------------------------------------------------------
# 4. dotnet publish
# ---------------------------------------------------------------------------
Invoke-Step 'Studio (dotnet publish single-file)' {
    Assert-Command 'dotnet' 'Instale o SDK do .NET 10 (https://dotnet.microsoft.com/download).'
    if (-not (Test-Path -LiteralPath $StudioProject)) {
        throw "$StudioProject não encontrado."
    }
    if (Test-Path -LiteralPath $PublishDir) {
        Remove-Item -LiteralPath $PublishDir -Recurse -Force
    }

    # Nativos (host/nativos/<id>, com modbridge.project.json): vão dentro do .exe pelo .csproj, como os exemplos.
    $nativesDir = Join-Path $RepoRoot 'host\nativos'
    $natives = @(Get-ChildItem -LiteralPath $nativesDir -Directory -ErrorAction SilentlyContinue |
        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'modbridge.project.json') })
    if ($natives.Count -eq 0) {
        Write-Warning "Nenhum nativo em ${nativesDir}: o pacote sai sem a galeria 'Nativos'."
    } else {
        Write-Host ("    nativos: {0}" -f (($natives | ForEach-Object Name) -join ', '))
    }

    $compressValue = if ($Compress) { 'true' } else { 'false' }
    $publishArgs = @(
        'publish', $StudioProject,
        '-c', $Configuration,
        '-r', 'win-x64',
        '--self-contained', 'true',
        '-p:PublishSingleFile=true',
        '-p:IncludeAllContentForSelfExtract=true',
        "-p:EnableCompressionInSingleFile=$compressValue",
        '-p:PublishReadyToRun=false',
        '-p:PublishTrimmed=false',
        '-p:DebugType=embedded',
        "-p:ModBridgeBundleDir=$BundleDir",
        '-o', $PublishDir,
        '--nologo'
    )
    Write-Host "    dotnet $($publishArgs -join ' ')"
    Invoke-Native 'dotnet publish' { & dotnet @publishArgs }
}

# ---------------------------------------------------------------------------
# 5. Saída
# ---------------------------------------------------------------------------
Invoke-Step 'Saída (ModBridge.exe + .sha256 + lançador portátil)' {
    $built = Join-Path $PublishDir 'ModBridge.Studio.exe'
    if (-not (Test-Path -LiteralPath $built)) {
        $candidates = @(Get-ChildItem -LiteralPath $PublishDir -Filter '*.exe' -File)
        if ($candidates.Count -ne 1) {
            throw "Não achei o executável publicado em $PublishDir (esperado ModBridge.Studio.exe)."
        }
        $built = $candidates[0].FullName
    }

    $extras = @(Get-ChildItem -LiteralPath $PublishDir -File | Where-Object { $_.FullName -ne $built })
    if ($extras.Count -gt 0) {
        Write-Warning ("Arquivos fora do single-file (não vão no ModBridge.exe): " + (($extras | ForEach-Object Name) -join ', '))
    }

    New-Item -ItemType Directory -Force -Path $Output | Out-Null
    Copy-Item -LiteralPath $built -Destination $FinalExe -Force

    $hash = (Get-FileHash -LiteralPath $FinalExe -Algorithm SHA256).Hash.ToLowerInvariant()
    # Formato do sha256sum: "<hash>  <arquivo>" (ASCII, sem BOM).
    Set-Content -LiteralPath "$FinalExe.sha256" -Value "$hash  ModBridge.exe" -Encoding Ascii
    Write-Host "    SHA-256: $hash"

    # Lançador do modo portátil: dados e extração do pacote ao lado do .exe (pen drive, outra máquina).
    Copy-Item -LiteralPath $PortableCmd -Destination (Join-Path $Output 'ModBridge-portatil.cmd') -Force
    # A lista do que é do pacote: é por ela que o ModBridge se atualiza sem mexer no que é da pessoa.
    & (Join-Path $PSScriptRoot 'pacote.ps1') $Output $Version -Arquivos 'ModBridge.exe', 'ModBridge-portatil.cmd'
}

# ---------------------------------------------------------------------------
# 6. Pacote completo (ModBridge + motor-llm)
# ---------------------------------------------------------------------------
$MotorExe = Join-Path $MotorDir 'MotorLLM.exe'
if (-not (Test-Path -LiteralPath $MotorExe) -and (Test-Path -LiteralPath (Join-Path $MotorDir 'EvMachMotorLLM.exe'))) {
    $MotorExe = Join-Path $MotorDir 'EvMachMotorLLM.exe' # o nome antigo; no pacote, sai com o atual
}
if (-not (Test-Path -LiteralPath $MotorExe)) {
    Write-Warning "Sem o pacote completo: não achei $MotorExe."
}
else {
    Invoke-Step 'Pacote completo (.zip com o motor-llm)' {
        Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
        $zip = Join-Path $Output "ModBridge-$Version-completo.zip"
        $files = [ordered]@{
            'ModBridge.exe' = $FinalExe
            'MotorLLM.exe' = $MotorExe
            'AVISOS-DE-TERCEIROS-motor-llm.txt' = Join-Path $MotorDir 'AVISOS-DE-TERCEIROS.txt'
            'LICENCA-motor-llm.md' = Join-Path $MotorDir 'LICENCA.md'
            'LICENCAS-DEPENDENCIAS-motor-llm.txt' = Join-Path $MotorDir 'LICENCAS-DEPENDENCIAS.txt'
            'LICENSE' = Join-Path $RepoRoot 'LICENSE'
            'LICENCA.md' = Join-Path $RepoRoot 'LICENCA.md'
            'AVISOS-DE-TERCEIROS.md' = Join-Path $RepoRoot 'AVISOS-DE-TERCEIROS.md'
            'LICENCAS-DEPENDENCIAS.txt' = Join-Path $RepoRoot 'LICENCAS-DEPENDENCIAS.txt'
            'LEIA-ME.txt' = Join-Path $PSScriptRoot 'LEIA-ME-completo.txt'
        }
        $block = Join-Path $MotorDir 'BLOQUEIO-DE-CONTEUDO.txt'
        if (Test-Path -LiteralPath $block) { $files['BLOQUEIO-DE-CONTEUDO-motor-llm.txt'] = $block }
        # O GEM-X, opcional: outro programa, com as licenças dele dentro do próprio .zip. O motor só o instala depois do aceite.
        $gemx = Join-Path $MotorDir 'movimento.zip'
        if (Test-Path -LiteralPath $gemx) { $files['movimento.zip'] = $gemx } else { Write-Warning "Sem o GEM-X no pacote: não achei $gemx." }
        # Na lista vai só o que também existe no pacote comum: o motor-llm tem as próprias versões, e a atualização do ModBridge não o toca.
        $listDir = Join-Path $WorkDir 'lista'
        if (Test-Path -LiteralPath $listDir) { Remove-Item -LiteralPath $listDir -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $listDir | Out-Null
        foreach ($name in 'ModBridge.exe', 'LICENSE', 'LICENCA.md', 'AVISOS-DE-TERCEIROS.md', 'LICENCAS-DEPENDENCIAS.txt') { Copy-Item -LiteralPath $files[$name] -Destination (Join-Path $listDir $name) }
        & (Join-Path $PSScriptRoot 'pacote.ps1') $listDir $Version
        $files['PACOTE.txt'] = Join-Path $listDir 'PACOTE.txt'
        if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
        $archive = [System.IO.Compression.ZipFile]::Open($zip, 'Create')
        try {
            foreach ($name in $files.Keys) {
                [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $files[$name], "ModBridge/$name", 'Optimal')
            }
            # Sem a pasta "dados": cada programa pergunta, na primeira abertura, onde guardar os dados.
        }
        finally { $archive.Dispose() }

        # Confere: o que está no .zip é byte a byte o que foi montado.
        $archive = [System.IO.Compression.ZipFile]::OpenRead($zip)
        try {
            foreach ($name in $files.Keys) {
                $stream = $archive.GetEntry("ModBridge/$name").Open()
                try { $inside = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash } finally { $stream.Dispose() }
                if ($inside -ne (Get-FileHash -LiteralPath $files[$name] -Algorithm SHA256).Hash) { throw "$name saiu diferente no .zip." }
            }
        }
        finally { $archive.Dispose() }
        $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
        Set-Content -LiteralPath "$zip.sha256" -Value "$hash  $(Split-Path -Leaf $zip)" -Encoding Ascii
        Write-Host "    $zip ($(Format-Size (Get-Item -LiteralPath $zip).Length))"
    }
}

$TotalWatch.Stop()
$size = (Get-Item -LiteralPath $FinalExe).Length
Write-Host ''
$script:Timings | Format-Table -AutoSize | Out-String | Write-Host
Write-Host ("Pronto: {0} ({1}) em {2:0.0} s." -f $FinalExe, (Format-Size $size), $TotalWatch.Elapsed.TotalSeconds) -ForegroundColor Green
