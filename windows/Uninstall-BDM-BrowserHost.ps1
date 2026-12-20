$ErrorActionPreference = "Stop"
$hostName = "com.boitier.bdm"
$manifestRoot = Join-Path $env:LOCALAPPDATA "Boitier Download Manager\NativeMessaging"
$registrations = @(
    "HKCU:\Software\Google\Chrome\NativeMessagingHosts\$hostName",
    "HKCU:\Software\Microsoft\Edge\NativeMessagingHosts\$hostName",
    "HKCU:\Software\Mozilla\NativeMessagingHosts\$hostName"
)
foreach ($key in $registrations) {
    if (Test-Path -LiteralPath $key) { Remove-Item -LiteralPath $key -Force }
}
foreach ($manifest in @("chrome.json", "edge.json", "firefox.json")) {
    $path = Join-Path $manifestRoot $manifest
    if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
}
if ((Test-Path -LiteralPath $manifestRoot) -and -not (Get-ChildItem -LiteralPath $manifestRoot -Force)) {
    Remove-Item -LiteralPath $manifestRoot -Force
}
Write-Host "Les enregistrements Native Messaging de BDM ont été supprimés. Les fichiers de l’application restent en place."
