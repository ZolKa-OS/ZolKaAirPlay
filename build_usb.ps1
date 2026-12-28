<#
.SYNOPSIS
    Construit le dossier portable "ZolKaAirPlay" prêt à copier sur une clé USB.

.DESCRIPTION
    1. Télécharge un MSYS2 PRIVÉ dans .\build\msys64 (n'utilise ni ne modifie un éventuel C:\msys64).
    2. Installe la chaîne UCRT64 + GStreamer + libplist + OpenSSL via pacman.
    3. Télécharge UxPlay (commit figé), le patche (sortie console non tamponnée) et le compile
       en binaire portable (-DNO_MARCH_NATIVE=ON : fonctionne sur tout CPU x64), avec le répondeur
       mDNS intégré (UxPlay >= 1.74) : PAS besoin d'Apple Bonjour sur le PC cible.
    4. Copie uxplay.exe + toutes les DLL nécessaires (résolution récursive via ntldd) + plugins GStreamer.
    5. Publie le lanceur C# .NET 8 en exécutable unique autonome.
    6. Vérifie que le moteur démarre SANS MSYS2 dans le PATH (test d'autonomie).

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\build_usb.ps1

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\build_usb.ps1 -SkipEngine   # ne recompile que le lanceur
#>
[CmdletBinding()]
param(
    [string]$OutDir    = '',   # défaut : .\dist\ZolKaAirPlay
    [string]$WorkDir   = '',   # défaut : .\build
    # Commit UxPlay 1.74 (master du 2026-11-06) : premier code avec mDNS intégré (lib/mdnsd).
    [string]$UxPlayRef = '05b0275cb1b726592700e47a6e0307544b3d3a52',
    [switch]$SkipEngine,
    [switch]$SkipLauncher,
    [switch]$Clean
)

Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'
$ProgressPreference    = 'SilentlyContinue'   # Invoke-WebRequest x10 plus rapide sous PS 5.1
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

# PowerShell 5.1 : $PSScriptRoot n'est pas encore défini dans les valeurs par défaut de param()
$ScriptDir = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }
if (-not $OutDir)  { $OutDir  = Join-Path $ScriptDir 'dist\ZolKaAirPlay' }
if (-not $WorkDir) { $WorkDir = Join-Path $ScriptDir 'build' }
$OutDir  = [IO.Path]::GetFullPath($OutDir)
$WorkDir = [IO.Path]::GetFullPath($WorkDir)

$LauncherProj = Join-Path $ScriptDir 'src\ZolKaAirPlay\ZolKaAirPlay.csproj'
$MsysRoot     = Join-Path $WorkDir 'msys64'
$Bash         = Join-Path $MsysRoot 'usr\bin\bash.exe'
$Ucrt         = Join-Path $MsysRoot 'ucrt64'
$Utf8NoBom    = New-Object System.Text.UTF8Encoding $false

$MsysPackages = @(
    'mingw-w64-ucrt-x86_64-gcc',
    'mingw-w64-ucrt-x86_64-cmake',
    'mingw-w64-ucrt-x86_64-ninja',
    'mingw-w64-ucrt-x86_64-pkgconf',
    'mingw-w64-ucrt-x86_64-openssl',
    'mingw-w64-ucrt-x86_64-libplist',
    'mingw-w64-ucrt-x86_64-gstreamer',
    'mingw-w64-ucrt-x86_64-gst-plugins-base',
    'mingw-w64-ucrt-x86_64-gst-plugins-good',
    'mingw-w64-ucrt-x86_64-gst-plugins-bad',
    'mingw-w64-ucrt-x86_64-gst-libav',
    'mingw-w64-ucrt-x86_64-ntldd'
)

# Éléments GStreamer réellement utilisés par UxPlay (renderers/*.c) + sorties Windows
$RequiredElements = @('appsrc','queue','decodebin','h264parse','h265parse','videoconvert','avdec_aac','avdec_alac',
                      'audioconvert','audioresample','volume','d3d11videosink','wasapisink','directsoundsink')
$OptionalElements = @('d3d12videosink','autovideosink','d3d11h264dec','d3d11h265dec')

function Write-Step([string]$m) { Write-Host "`n==> $m" -ForegroundColor Cyan }
function Write-Ok([string]$m)   { Write-Host "    [OK] $m" -ForegroundColor Green }
function Write-Warn2([string]$m){ Write-Host "    [!]  $m" -ForegroundColor Yellow }

function Save-Download([string]$Url, [string]$Dest) {
    if (Test-Path $Dest) { Write-Ok "Déjà téléchargé : $(Split-Path $Dest -Leaf)"; return }
    Write-Host "    Téléchargement $Url"
    $tmp = "$Dest.part"
    Invoke-WebRequest -Uri $Url -OutFile $tmp -UseBasicParsing
    Move-Item $tmp $Dest -Force
}

# Exécute un script bash dans l'environnement UCRT64 du MSYS2 privé.
# (Le script est écrit dans un fichier : PowerShell 5.1 casse les guillemets des arguments natifs.)
function Invoke-Msys([string]$Script, [switch]$IgnoreExitCode) {
    $ErrorActionPreference = 'Continue'
    $file = Join-Path $WorkDir ("step_{0}.sh" -f ([guid]::NewGuid().ToString('N').Substring(0,8)))
    [IO.File]::WriteAllText($file, ($Script -replace "`r`n", "`n"), $Utf8NoBom)
    $env:MSYSTEM = 'UCRT64'; $env:CHERE_INVOKING = '1'; $env:MSYS2_PATH_TYPE = 'minimal'
    & $Bash -l ($file -replace '\\','/')
    $code = $LASTEXITCODE
    Remove-Item $file -Force -ErrorAction SilentlyContinue
    if ($code -ne 0 -and -not $IgnoreExitCode) { throw "Échec de l'étape MSYS2 (code $code)." }
}

function Get-DotNet {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) {
        $sdks = & $cmd.Source --list-sdks
        if ($sdks | Where-Object { $_ -match '^(\d+)\.' -and [int]$Matches[1] -ge 8 }) { return $cmd.Source }
    }
    # SDK .NET 8 local (aucune installation système)
    $local = Join-Path $WorkDir 'dotnet\dotnet.exe'
    if (-not (Test-Path $local)) {
        Write-Host "    SDK .NET 8 introuvable : installation locale dans $WorkDir\dotnet"
        $inst = Join-Path $WorkDir 'dotnet-install.ps1'
        Save-Download 'https://dot.net/v1/dotnet-install.ps1' $inst
        & powershell -NoProfile -ExecutionPolicy Bypass -File $inst -Channel 8.0 -InstallDir (Join-Path $WorkDir 'dotnet') -NoPath
        if ($LASTEXITCODE -ne 0) { throw "Installation du SDK .NET 8 échouée." }
    }
    return $local
}

# ─────────────────────────────────────────────────────────────────────────────
New-Item -ItemType Directory -Force -Path $WorkDir | Out-Null
if ($Clean -and (Test-Path $OutDir)) { Write-Step "Nettoyage de $OutDir"; Remove-Item $OutDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$RtBin     = Join-Path $OutDir 'runtime\bin'
$RtPlugins = Join-Path $OutDir 'runtime\lib\gstreamer-1.0'
$RtLibexec = Join-Path $OutDir 'runtime\libexec\gstreamer-1.0'
$RtLic     = Join-Path $OutDir 'runtime\licenses'

if (-not $SkipEngine) {
    # ── 1. MSYS2 privé ────────────────────────────────────────────────────────
    Write-Step "MSYS2 privé ($MsysRoot)"
    if (-not (Test-Path $Bash)) {
        $sfx = Join-Path $WorkDir 'msys2-base-x86_64-latest.sfx.exe'
        Save-Download 'https://github.com/msys2/msys2-installer/releases/download/nightly-x86_64/msys2-base-x86_64-latest.sfx.exe' $sfx
        & $sfx -y "-o$WorkDir" | Out-Null
        if (-not (Test-Path $Bash)) { throw "Extraction de MSYS2 échouée." }
        Write-Host "    Premier lancement (initialisation des clés pacman)..."
        Invoke-Msys 'exit 0'
    }
    Write-Ok "MSYS2 prêt"

    # ── 2. Paquets ────────────────────────────────────────────────────────────
    Write-Step "Mise à jour MSYS2 et installation des paquets (peut prendre 10-20 min la 1re fois)"
    # 1er passage : met à jour le cœur (pacman/msys2-runtime) et peut s'interrompre -> 2e passage.
    Invoke-Msys 'pacman -Syuu --noconfirm --disable-download-timeout' -IgnoreExitCode
    Invoke-Msys 'pacman -Syuu --noconfirm --disable-download-timeout'
    Invoke-Msys ("pacman -S --needed --noconfirm --disable-download-timeout " + ($MsysPackages -join ' '))
    Write-Ok "Paquets installés"

    # ── 3. Sources UxPlay ─────────────────────────────────────────────────────
    Write-Step "Sources UxPlay ($UxPlayRef)"
    $zip    = Join-Path $WorkDir "uxplay-$UxPlayRef.zip"
    $srcTop = Join-Path $WorkDir "uxplay-src-$UxPlayRef"
    Save-Download "https://codeload.github.com/FDH2/UxPlay/zip/$UxPlayRef" $zip
    if (-not (Test-Path $srcTop)) { Expand-Archive -Path $zip -DestinationPath $srcTop -Force }
    $src = (Get-ChildItem $srcTop -Directory | Select-Object -First 1).FullName

    # Patch : stdout/stderr non tamponnés -> le journal du lanceur s'affiche en temps réel
    $mainCpp = Join-Path $src 'uxplay.cpp'
    $code = [IO.File]::ReadAllText($mainCpp)
    $marker = 'std::vector<char> server_hw_addr;'
    if ($code -notmatch 'ZOLKA_UNBUFFERED|AIRPLAYUSB_UNBUFFERED') {
        $idx = $code.IndexOf($marker)
        if ($idx -lt 0) { throw "Patch impossible : '$marker' introuvable dans uxplay.cpp (version UxPlay différente ?)." }
        $patch = $marker + "`n    setvbuf(stdout, NULL, _IONBF, 0); setvbuf(stderr, NULL, _IONBF, 0); /* ZOLKA_UNBUFFERED */"
        $code = $code.Substring(0, $idx) + $patch + $code.Substring($idx + $marker.Length)
        [IO.File]::WriteAllText($mainCpp, $code, $Utf8NoBom)
        Write-Ok "Patch sortie non tamponnée appliqué"
    }
    if ([IO.File]::ReadAllText((Join-Path $src 'CMakeLists.txt')) -notmatch 'lib/mdnsd') {
        throw "Cette version d'UxPlay n'a pas le mDNS intégré (lib/mdnsd). Utilisez un commit >= 1.74."
    }

    # ── 4. Compilation ────────────────────────────────────────────────────────
    Write-Step "Compilation d'UxPlay (portable, mDNS intégré)"
    $buildSh = @'
set -euo pipefail
cd "$(cygpath -u '__SRC__')"
rm -rf build
cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release -DNO_MARCH_NATIVE=ON -DNO_X11_DEPS=ON
cmake --build build
strip build/uxplay.exe
'@
    Invoke-Msys $buildSh.Replace('__SRC__', $src)
    $uxExe = Join-Path $src 'build\uxplay.exe'
    if (-not (Test-Path $uxExe)) { throw "uxplay.exe non produit." }
    Write-Ok "uxplay.exe compilé"

    # ── 5. Déploiement du moteur ──────────────────────────────────────────────
    Write-Step "Assemblage du moteur portable"
    if (Test-Path (Join-Path $OutDir 'runtime')) { Remove-Item (Join-Path $OutDir 'runtime') -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $RtBin, $RtPlugins, $RtLibexec, $RtLic | Out-Null

    Copy-Item $uxExe $RtBin
    Copy-Item (Join-Path $Ucrt 'bin\gst-inspect-1.0.exe') $RtBin      # outil de diagnostic
    Copy-Item (Join-Path $Ucrt 'libexec\gstreamer-1.0\gst-plugin-scanner.exe') $RtLibexec
    Copy-Item (Join-Path $Ucrt 'lib\gstreamer-1.0\*.dll') $RtPlugins

    # Fermeture transitive des DLL (uxplay + outils + plugins), limitée à ucrt64\bin
    $ucrtBin = (Join-Path $Ucrt 'bin').TrimEnd('\') + '\'
    $ntldd   = Join-Path $Ucrt 'bin\ntldd.exe'
    $oldPath = $env:PATH
    $env:PATH = (Join-Path $Ucrt 'bin') + ';' + $env:PATH
    $targets = @( (Join-Path $RtBin 'uxplay.exe'), (Join-Path $RtBin 'gst-inspect-1.0.exe'),
                  (Join-Path $RtLibexec 'gst-plugin-scanner.exe') ) +
               @(Get-ChildItem $RtPlugins -Filter *.dll | ForEach-Object { $_.FullName })
    $deps = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $ErrorActionPreference = 'Continue'   # ntldd signale sur stderr les DLL système non résolues : sans gravité
    for ($i = 0; $i -lt $targets.Count; $i += 25) {
        $batch = $targets[$i..([Math]::Min($i + 24, $targets.Count - 1))]
        $out = & $ntldd -R @batch 2>$null
        foreach ($line in $out) {
            if ($line -match '=>\s+(.+?\.dll)\s+\(0x') {
                $p = $Matches[1].Trim()
                if ($p.StartsWith($ucrtBin, [StringComparison]::OrdinalIgnoreCase)) { [void]$deps.Add($p) }
            }
        }
    }
    $ErrorActionPreference = 'Stop'
    $env:PATH = $oldPath
    if ($deps.Count -eq 0) { throw "ntldd n'a résolu aucune DLL : vérifiez le paquet mingw-w64-ucrt-x86_64-ntldd." }
    foreach ($d in $deps) { Copy-Item $d $RtBin -Force }
    Write-Ok ("{0} DLL copiées dans runtime\bin, {1} plugins GStreamer" -f $deps.Count, (Get-ChildItem $RtPlugins -Filter *.dll).Count)

    # Licences (UxPlay = GPLv3 : le code source correspondant est sur GitHub au commit indiqué)
    Copy-Item (Join-Path $src 'LICENSE') (Join-Path $RtLic 'UxPlay-LICENSE.txt') -ErrorAction SilentlyContinue
    Set-Content -Path (Join-Path $RtLic 'SOURCES.txt') -Encoding UTF8 -Value @"
UxPlay  : https://github.com/FDH2/UxPlay/tree/$UxPlayRef  (GPL-3.0)
GStreamer, FFmpeg (gst-libav), GLib, OpenSSL, libplist : paquets MSYS2 UCRT64 https://packages.msys2.org
Construit le $(Get-Date -Format 'yyyy-MM-dd HH:mm') par build_usb.ps1
"@

    # ── 6. Test d'autonomie (PATH sans MSYS2, registre GStreamer temporaire) ─
    Write-Step "Test d'autonomie du moteur (sans MSYS2 dans le PATH)"
    $saved = @{}
    foreach ($k in 'PATH','GST_PLUGIN_SYSTEM_PATH_1_0','GST_PLUGIN_PATH_1_0','GST_REGISTRY_1_0','GST_PLUGIN_SCANNER_1_0') {
        $saved[$k] = [Environment]::GetEnvironmentVariable($k, 'Process')
    }
    $testReg = Join-Path $WorkDir 'test-registry.bin'
    Remove-Item $testReg -Force -ErrorAction SilentlyContinue
    try {
        $env:PATH = "$RtBin;$env:SystemRoot\System32;$env:SystemRoot"
        $env:GST_PLUGIN_SYSTEM_PATH_1_0 = $RtPlugins
        $env:GST_PLUGIN_PATH_1_0 = ''
        $env:GST_REGISTRY_1_0 = $testReg
        $env:GST_PLUGIN_SCANNER_1_0 = Join-Path $RtLibexec 'gst-plugin-scanner.exe'

        $ErrorActionPreference = 'Continue'
        & (Join-Path $RtBin 'uxplay.exe') -h | Out-Null
        if ($LASTEXITCODE -eq -1073741515) { throw "uxplay.exe : DLL manquante (0xC0000135)." }
        Write-Ok "uxplay.exe se charge (code $LASTEXITCODE)"

        $missing = @()
        foreach ($e in $RequiredElements) {
            & (Join-Path $RtBin 'gst-inspect-1.0.exe') --exists $e
            if ($LASTEXITCODE -eq 0) { Write-Ok "élément $e" } else { $missing += $e }
        }
        foreach ($e in $OptionalElements) {
            & (Join-Path $RtBin 'gst-inspect-1.0.exe') --exists $e
            if ($LASTEXITCODE -eq 0) { Write-Ok "élément $e (optionnel)" } else { Write-Warn2 "élément optionnel absent : $e" }
        }
        $ErrorActionPreference = 'Stop'
        if ($missing.Count -gt 0) { throw "Éléments GStreamer manquants : $($missing -join ', ')" }
    }
    finally {
        foreach ($k in $saved.Keys) { [Environment]::SetEnvironmentVariable($k, $saved[$k], 'Process') }
        Remove-Item $testReg -Force -ErrorAction SilentlyContinue
    }
}

if (-not $SkipLauncher) {
    # ── 7. Lanceur .NET 8 autonome ────────────────────────────────────────────
    Write-Step "Publication du lanceur (.NET 8, autonome, mono-fichier)"
    $dotnet = Get-DotNet
    $pub = Join-Path $WorkDir 'publish'
    if (Test-Path $pub) { Remove-Item $pub -Recurse -Force }
    $ErrorActionPreference = 'Continue'
    & $dotnet publish $LauncherProj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o $pub -nologo
    $code = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    if ($code -ne 0) { throw "dotnet publish a échoué ($code)." }
    Copy-Item (Join-Path $ScriptDir 'LICENSE') (Join-Path $OutDir 'LICENSE.txt') -Force
    Copy-Item (Join-Path $pub '*') $OutDir -Recurse -Force
    Write-Ok "ZolKaAirPlay.exe copié"
}

# ── 8. Fichiers d'accompagnement ─────────────────────────────────────────────
Set-Content -Path (Join-Path $OutDir 'LISEZMOI.txt') -Encoding UTF8 -Value @"
ZolKaAirPlay - récepteur AirPlay portable (Recopie de l'écran iPhone/iPad -> PC Windows 10/11 x64)

1. Double-cliquez ZolKaAirPlay.exe (accepter l'invite UAC : le pare-feu doit être configuré).
2. Cliquez « Démarrer » (le code PIN est affiché en haut de la fenêtre).
3. iPhone : Centre de contrôle > Recopie de l'écran > choisissez le nom affiché, puis saisissez le code PIN (la première fois).

Tout est stocké dans ce dossier : settings.json (réglages), logs\ (journaux), data\ (cache GStreamer).
Rien n'est écrit dans le registre ni dans AppData. Aucune installation de Bonjour/iTunes n'est requise.
Alt+Entrée bascule le plein écran avec la sortie vidéo Direct3D 12.
"@

$size = (Get-ChildItem $OutDir -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
Write-Host ("`nTerminé : {0}  ({1:N0} Mo)" -f $OutDir, $size) -ForegroundColor Green
Write-Host "Copiez ce dossier tel quel à la racine de la clé USB."
