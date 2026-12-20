$ErrorActionPreference = "Continue"
$PSNativeCommandUseErrorActionPreference = $false

Write-Output "::error title=WinUI diagnostics::diagnostic step started"
$objDirectory = Join-Path $PSScriptRoot "BIDM.Desktop\obj"
$inputFile = Get-ChildItem $objDirectory -Filter "input.json" -Recurse -File -ErrorAction SilentlyContinue | Select-Object -First 1
$compiler = Get-ChildItem (Join-Path $env:USERPROFILE ".nuget\packages\microsoft.windowsappsdk") -Filter "XamlCompiler.exe" -Recurse -File -ErrorAction SilentlyContinue | Select-Object -First 1
Write-Output "::error title=WinUI diagnostics::input=$([bool]$inputFile); compiler=$([bool]$compiler)"

if ($inputFile) {
    $jsonText = Get-Content $inputFile.FullName -Raw
    Write-Output "::error title=XAML input size::$($jsonText.Length)"
    try {
        $json = $jsonText | ConvertFrom-Json
        foreach ($name in @("XamlApplications", "XamlPages", "References", "RootNamespace")) {
            $value = ConvertTo-Json -InputObject $json.$name -Depth 4 -Compress
            if ($value -and $value.Length -gt 3500) { $value = $value.Substring(0, 3500) }
            Write-Output "::error title=XAML input $name::$value"
        }
    }
    catch {
        Write-Output "::error title=XAML input parse::$($_.Exception.GetType().Name)"
    }
}

if ($inputFile -and $compiler) {
    $outputFile = Join-Path $inputFile.DirectoryName "output-diagnostic.json"
    Write-Output "::error title=WinUI diagnostics::starting direct XamlCompiler"
    $messages = @(& $compiler.FullName $inputFile.FullName $outputFile 2>&1)
    $exitCode = $LASTEXITCODE
    Write-Output "::error title=WinUI diagnostics::direct exit=$exitCode, console lines=$($messages.Count)"
    foreach ($message in $messages | Select-Object -Last 10) {
        $safe = $message.ToString() -replace '%', '%25' -replace "`r", '%0D' -replace "`n", '%0A'
        Write-Output "::error title=XamlCompiler console::$safe"
    }
    if (Test-Path $outputFile) {
        $outputText = Get-Content $outputFile -Raw
        if ($outputText.Length -gt 3500) { $outputText = $outputText.Substring(0, 3500) }
        Write-Output "::error title=XamlCompiler output::$outputText"
    }
}

# Compare the repository project against a fresh, minimal unpackaged WinUI project on the same runner.
$probeDirectory = Join-Path $env:RUNNER_TEMP "BdmWinUiProbe"
New-Item -ItemType Directory -Path $probeDirectory -Force | Out-Null
$probeProject = Join-Path $probeDirectory "Probe.csproj"
@'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net8.0-windows10.0.19041.0</TargetFramework>
    <UseWinUI>true</UseWinUI>
    <WindowsPackageType>None</WindowsPackageType>
    <EnableMsixTooling>false</EnableMsixTooling>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup><PackageReference Include="Microsoft.WindowsAppSDK" Version="1.6.250205002" /></ItemGroup>
</Project>
'@ | Set-Content -LiteralPath $probeProject -Encoding utf8
@'
<Application x:Class="BdmWinUiProbe.App" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><Application.Resources><ResourceDictionary /></Application.Resources></Application>
'@ | Set-Content -LiteralPath (Join-Path $probeDirectory "App.xaml") -Encoding utf8
@'
using Microsoft.UI.Xaml;
namespace BdmWinUiProbe;
public partial class App : Application { public App() { InitializeComponent(); } protected override void OnLaunched(LaunchActivatedEventArgs args) { var window = new Window(); window.Activate(); } }
'@ | Set-Content -LiteralPath (Join-Path $probeDirectory "App.xaml.cs") -Encoding utf8
$probeRestore = @(& dotnet restore $probeProject --runtime win-x64 2>&1)
$probeRestoreCode = $LASTEXITCODE
Write-Output "::error title=WinUI probe::restore exit=$probeRestoreCode"
if ($probeRestoreCode -eq 0) {
    $probeStdout = Join-Path $env:RUNNER_TEMP "winui-probe-build.stdout.txt"
    $probeStderr = Join-Path $env:RUNNER_TEMP "winui-probe-build.stderr.txt"
    $dotnetPath = (Get-Command dotnet).Source
    $probeArguments = 'build "{0}" --configuration Release --runtime win-x64 --no-restore' -f $probeProject
    try {
        $probeProcess = Start-Process -FilePath $dotnetPath -ArgumentList $probeArguments -WorkingDirectory $probeDirectory -Wait -PassThru -NoNewWindow -RedirectStandardOutput $probeStdout -RedirectStandardError $probeStderr
        Write-Output "::error title=WinUI probe::build exit=$($probeProcess.ExitCode)"
        foreach ($path in @($probeStdout, $probeStderr)) {
            if (Test-Path $path) {
                foreach ($line in Get-Content $path | Where-Object { $_ -match '(?i)(error|failed|succeeded|MSB3073)' } | Select-Object -Last 20) {
                    $safe = $line -replace '%', '%25' -replace "`r", '%0D' -replace "`n", '%0A'
                    Write-Output "::error title=WinUI probe output::$safe"
                }
            }
        }
    }
    catch {
        Write-Output "::error title=WinUI probe::build diagnostic threw $($_.Exception.GetType().FullName): $($_.Exception.Message)"
    }
}
