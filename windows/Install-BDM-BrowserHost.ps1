[CmdletBinding()]
param(
    [ValidatePattern('^[a-p]{32}$')]
    [string]$ChromeExtensionId,
    [ValidatePattern('^[a-p]{32}$')]
    [string]$EdgeExtensionId,
    [string]$InstallDirectory = (Join-Path $env:LOCALAPPDATA "Programs\BDM")
)

$ErrorActionPreference = "Stop"
$sourceRoot = $PSScriptRoot
$separators = [char[]]@([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
$targetRoot = [IO.Path]::GetFullPath($InstallDirectory).TrimEnd($separators)
$hostName = "com.boitier.bdm"
$sourceRoot = [IO.Path]::GetFullPath($sourceRoot).TrimEnd($separators)
$hostTarget = Join-Path $targetRoot "native-host"
$hostExe = Join-Path $hostTarget "BDM.BrowserHost.exe"
if ([string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) { throw "Profil Windows indisponible." }
$manifestRoot = Join-Path $env:LOCALAPPDATA "Boitier Download Manager\NativeMessaging"

if (-not (Test-Path -LiteralPath (Join-Path $sourceRoot "BDM.exe"))) {
    throw "BDM.exe introuvable à côté de ce script. Lancez-le depuis le dossier app publié par package-bdm.ps1."
}

New-Item -ItemType Directory -Path $targetRoot -Force | Out-Null
if (-not [string]::Equals($sourceRoot, $targetRoot, [StringComparison]::OrdinalIgnoreCase)) {
    Copy-Item -Path (Join-Path $sourceRoot "*") -Destination $targetRoot -Recurse -Force
}
if (-not (Test-Path -LiteralPath $hostExe)) { throw "Hôte navigateur absent après copie : $hostExe" }
New-Item -ItemType Directory -Path $manifestRoot -Force | Out-Null

function Write-NativeManifest([string]$FileName, [string[]]$AllowedOrigins, [string[]]$AllowedExtensions) {
    $manifest = [ordered]@{
        name = $hostName
        description = "Relais Native Messaging de BDM"
        path = $hostExe
        type = "stdio"
    }
    if ($AllowedOrigins.Count -gt 0) { $manifest.allowed_origins = $AllowedOrigins }
    if ($AllowedExtensions.Count -gt 0) { $manifest.allowed_extensions = $AllowedExtensions }
    $path = Join-Path $manifestRoot $FileName
    $json = $manifest | ConvertTo-Json -Depth 5
    [IO.File]::WriteAllText($path, $json, [Text.UTF8Encoding]::new($false))
    return $path
}

$registrations = @()
if ($ChromeExtensionId) {
    $chromeManifest = Write-NativeManifest "chrome.json" @("chrome-extension://$ChromeExtensionId/") @()
    $registrations += @{ Key = "HKCU:\Software\Google\Chrome\NativeMessagingHosts\$hostName"; Path = $chromeManifest }
}
if ($EdgeExtensionId) {
    $edgeManifest = Write-NativeManifest "edge.json" @("chrome-extension://$EdgeExtensionId/") @()
    $registrations += @{ Key = "HKCU:\Software\Microsoft\Edge\NativeMessagingHosts\$hostName"; Path = $edgeManifest }
}
$firefoxManifest = Write-NativeManifest "firefox.json" @() @("bdm@boitier13")
$registrations += @{ Key = "HKCU:\Software\Mozilla\NativeMessagingHosts\$hostName"; Path = $firefoxManifest }

foreach ($registration in $registrations) {
    New-Item -Path $registration.Key -Force | Out-Null
    Set-Item -Path $registration.Key -Value $registration.Path
}

Write-Host "Application et hôte Native Messaging installés pour l’utilisateur courant."
if (-not $ChromeExtensionId -or -not $EdgeExtensionId) {
    Write-Host "Chrome/Edge non enregistrés : relancez ce script avec les identifiants relevés après chargement des extensions depuis leur chemin définitif."
}
Write-Host "Extensions unpacked : $targetRoot\extensions\chrome, $targetRoot\extensions\edge et $targetRoot\extensions\firefox"
Write-Host "Quittez puis relancez les navigateurs après avoir chargé l’extension."
Write-Host "Les demandes sont relayées à BDM puis à aria2 si le moteur est disponible. Vérifiez l’installation avec le contrôle de transfert du workflow Windows."
