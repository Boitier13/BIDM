$ErrorActionPreference = "Continue"
$PSNativeCommandUseErrorActionPreference = $false

Write-Output "::error title=WinUI diagnostics::diagnostic step started"

# Run the independent probe first: invoking the repository's XamlCompiler directly can
# terminate diagnostic work on some PowerShell/Windows SDK combinations.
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
  <ItemGroup><PackageReference Include="Microsoft.WindowsAppSDK" Version="1.8.260508005" /></ItemGroup>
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

function Invoke-ProbeDotNet([string]$Name, [string[]]$Arguments) {
    $stdout = Join-Path $env:RUNNER_TEMP "winui-probe-$Name.stdout.txt"
    $stderr = Join-Path $env:RUNNER_TEMP "winui-probe-$Name.stderr.txt"
    $quotedArguments = foreach ($argument in $Arguments) { '"' + $argument.Replace('"', '\"') + '"' }
    try {
        $process = Start-Process -FilePath (Get-Command dotnet).Source -ArgumentList ($quotedArguments -join ' ') -WorkingDirectory $probeDirectory -Wait -PassThru -NoNewWindow -RedirectStandardOutput $stdout -RedirectStandardError $stderr
        Write-Host "::error title=WinUI probe::$Name exit=$($process.ExitCode)"
        foreach ($path in @($stdout, $stderr)) {
            if (Test-Path $path) {
                foreach ($line in (Get-Content $path | Select-Object -Last 18)) {
                    $safe = $line -replace '%', '%25' -replace "`r", '%0D' -replace "`n", '%0A'
                    Write-Host "::error title=WinUI probe $Name output::$safe"
                }
            }
        }
        return $process.ExitCode
    }
    catch {
        $safe = $_.Exception.Message -replace '%', '%25' -replace "`r", '%0D' -replace "`n", '%0A'
        Write-Host "::error title=WinUI probe::$Name launch failed: $safe"
        return 1
    }
}

$probeRestoreCode = Invoke-ProbeDotNet "restore" @("restore", $probeProject, "--runtime", "win-x64")
if ($probeRestoreCode -eq 0) {
    [void](Invoke-ProbeDotNet "build" @("build", $probeProject, "--configuration", "Release", "--runtime", "win-x64", "--no-restore"))
}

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
