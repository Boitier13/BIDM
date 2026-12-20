[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$project = Join-Path $PSScriptRoot "BIDM.Desktop\BIDM.Desktop.csproj"
$browserHostProject = Join-Path $PSScriptRoot "BIDM.BrowserHost\BIDM.BrowserHost.csproj"
$targetFramework = "net8.0-windows10.0.19041.0"
$runtime = "win-x64"

if (-not (Test-Path -LiteralPath $project)) {
    throw "Projet BDM introuvable : $project"
}

Write-Host "SDK .NET utilisé :"
dotnet --version
if ($LASTEXITCODE -ne 0) { throw "Impossible d’exécuter le SDK .NET." }

Write-Host "Restauration du projet WinUI 3 pour $runtime..."
dotnet restore $project --runtime $runtime
if ($LASTEXITCODE -ne 0) { throw "Échec de la restauration NuGet." }

Write-Host "Compilation WinUI 3 ($Configuration, $runtime)..."
dotnet build $project --configuration $Configuration --runtime $runtime --no-restore
if ($LASTEXITCODE -ne 0) { throw "Échec de compilation de BDM." }

$output = Join-Path $PSScriptRoot "BIDM.Desktop\bin\$Configuration\$targetFramework\$runtime\BDM.exe"
if (-not (Test-Path -LiteralPath $output)) {
    throw "Compilation terminée, mais BDM.exe est absent du dossier attendu : $output"
}

Write-Host "Compilation WinUI réussie : $output"

Write-Host "Restauration et compilation de l’hôte Native Messaging..."
dotnet restore $browserHostProject --runtime $runtime
if ($LASTEXITCODE -ne 0) { throw "Échec de la restauration de l’hôte navigateur." }
dotnet build $browserHostProject --configuration $Configuration --runtime $runtime --no-restore
if ($LASTEXITCODE -ne 0) { throw "Échec de compilation de l’hôte navigateur." }

$hostOutput = Join-Path $PSScriptRoot "BIDM.BrowserHost\bin\$Configuration\net8.0-windows10.0.19041.0\win-x64\BDM.BrowserHost.exe"
if (-not (Test-Path -LiteralPath $hostOutput)) {
    throw "Compilation terminée, mais BDM.BrowserHost.exe est absent : $hostOutput"
}

Write-Host "Validation de compilation réussie : BDM et hôte navigateur."
Write-Host "Aucun transfert n’a été lancé. aria2c.exe n’est pas fourni par ce dépôt à cette étape."
