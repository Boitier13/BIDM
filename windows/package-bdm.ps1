[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [Parameter(Mandatory = $true)]
    [string]$Aria2RuntimeDirectory,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot "package")
)

$ErrorActionPreference = "Stop"
$desktopProject = Join-Path $PSScriptRoot "BIDM.Desktop\BIDM.Desktop.csproj"
$hostProject = Join-Path $PSScriptRoot "BIDM.BrowserHost\BIDM.BrowserHost.csproj"
$aria2Executable = Join-Path $Aria2RuntimeDirectory "aria2c.exe"
if (-not (Test-Path -LiteralPath $aria2Executable)) {
    throw "Le runtime aria2 validé est obligatoire : aria2c.exe introuvable dans $Aria2RuntimeDirectory"
}
$aria2Version = (& $aria2Executable --version 2>&1 | Out-String)
if ($LASTEXITCODE -ne 0) { throw "Impossible d’exécuter aria2c.exe --version." }
foreach ($feature in @("BitTorrent", "Metalink", "SFTP", "HTTPS")) {
    if ($aria2Version -notmatch [regex]::Escape($feature)) {
        throw "Le build aria2 fourni n’annonce pas la capacité requise : $feature"
    }
}
$desktopOutput = Join-Path $OutputDirectory "app"
$hostOutput = Join-Path $desktopOutput "native-host"

New-Item -ItemType Directory -Path $desktopOutput -Force | Out-Null
New-Item -ItemType Directory -Path $hostOutput -Force | Out-Null

Write-Host "Publication de BDM et de l’hôte Native Messaging (win-x64)..."
dotnet publish $desktopProject --configuration $Configuration --runtime win-x64 --self-contained true --output $desktopOutput
if ($LASTEXITCODE -ne 0) { throw "Échec de publication de BDM." }
dotnet publish $hostProject --configuration $Configuration --runtime win-x64 --self-contained true --output $hostOutput
if ($LASTEXITCODE -ne 0) { throw "Échec de publication de l’hôte navigateur." }

$aria2Output = Join-Path $desktopOutput "aria2"
New-Item -ItemType Directory -Path $aria2Output -Force | Out-Null
Copy-Item -Path (Join-Path $Aria2RuntimeDirectory "*") -Destination $aria2Output -Recurse -Force
if (-not (Test-Path -LiteralPath (Join-Path $aria2Output "aria2c.exe"))) {
    throw "Copie incomplète du runtime aria2 dans $aria2Output"
}

$browserRoot = Join-Path $PSScriptRoot "..\browser-extension"
Push-Location $browserRoot
try {
    npm run build
    if ($LASTEXITCODE -ne 0) { throw "Échec de construction des extensions navigateur." }
}
finally { Pop-Location }

$extensionOutput = Join-Path $desktopOutput "extensions"
New-Item -ItemType Directory -Path $extensionOutput -Force | Out-Null
foreach ($browser in @("chrome", "edge", "firefox")) {
    Copy-Item -LiteralPath (Join-Path $browserRoot "packages\$browser") -Destination (Join-Path $extensionOutput $browser) -Recurse -Force
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot "Install-BDM-BrowserHost.ps1") -Destination $desktopOutput -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot "Uninstall-BDM-BrowserHost.ps1") -Destination $desktopOutput -Force

$desktopExe = Join-Path $desktopOutput "BDM.exe"
$nativeHostExe = Join-Path $hostOutput "BDM.BrowserHost.exe"
if (-not (Test-Path -LiteralPath $desktopExe) -or -not (Test-Path -LiteralPath $nativeHostExe)) {
    throw "Publication incomplète : BDM.exe ou BDM.BrowserHost.exe est absent."
}
Write-Host "Paquet publié : $OutputDirectory"
Write-Host "Exécutez Install-BDM-BrowserHost.ps1 après installation, puis chargez une extension depuis le sous-dossier extensions correspondant."
Write-Host "Le runtime aria2 fourni est copié, mais le paquet n’est pas un installateur signé et aucun test transfert n’est lancé."
