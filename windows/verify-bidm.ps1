[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

function Invoke-DotNet([string[]]$Arguments) {
    Write-Host "dotnet $($Arguments -join ' ')"
    $output = @(& dotnet @Arguments 2>&1)
    $exitCode = $LASTEXITCODE
    foreach ($line in $output) { Write-Output $line }
    if ($exitCode -ne 0) {
        if ($output -match 'MSB3073') {
            # XAML compilation can fail inside a child process; preserve its context and compiler result file.
            $diagnostics = @($output | Select-Object -Last 40)
            $projectPath = $Arguments | Where-Object { $_.EndsWith('.csproj', [StringComparison]::OrdinalIgnoreCase) } | Select-Object -First 1
            if ($projectPath) {
                $objDirectory = Join-Path (Split-Path -Parent $projectPath) 'obj'
                $compilerOutput = Get-ChildItem -LiteralPath $objDirectory -Filter 'output.json' -Recurse -File -ErrorAction SilentlyContinue |
                    Sort-Object LastWriteTime -Descending | Select-Object -First 1
                $compilerFiles = @(Get-ChildItem -LiteralPath $objDirectory -Recurse -File -ErrorAction SilentlyContinue |
                    Where-Object { $_.Name -match '(?i)(xaml|input\.json|output\.json|error|\.log$)' } |
                    Sort-Object LastWriteTime -Descending | Select-Object -First 20)
                $diagnostics += "XAML-related build files: $($compilerFiles.FullName -join '; ')"
                $jsonFiles = @($compilerFiles | Where-Object { $_.Name -in @('input.json', 'output.json') } | Select-Object -First 2)
                foreach ($jsonFile in $jsonFiles) {
                    $content = Get-Content -LiteralPath $jsonFile.FullName -Raw
                    $diagnostics += "Contents of $($jsonFile.FullName):"
                    $diagnostics += $content.Substring(0, [Math]::Min($content.Length, 3000)) -split "`r?`n" | Select-Object -First 10
                }
                $inputFile = Get-ChildItem -LiteralPath $objDirectory -Filter 'input.json' -Recurse -File -ErrorAction SilentlyContinue |
                    Select-Object -First 1
                $compilerExe = Get-ChildItem -LiteralPath (Join-Path $env:USERPROFILE '.nuget\packages\microsoft.windowsappsdk') -Filter 'XamlCompiler.exe' -Recurse -File -ErrorAction SilentlyContinue |
                    Select-Object -First 1
                $diagnostics += "XAML direct-diagnostic prerequisites: input=$([bool]$inputFile), compiler=$([bool]$compilerExe)"
                if ($inputFile -and $compilerExe) {
                    $rerunOutput = Join-Path $inputFile.DirectoryName 'output-diagnostic.json'
                    $compilerPath = $compilerExe.FullName
                    $compilerMessages = @(& $compilerPath $inputFile.FullName $rerunOutput 2>&1)
                    $compilerExitCode = $LASTEXITCODE
                    $diagnostics += "Direct XamlCompiler exit code: $compilerExitCode"
                    $diagnostics += $compilerMessages | Select-Object -Last 20
                    if (Test-Path -LiteralPath $rerunOutput) {
                        $result = Get-Content -LiteralPath $rerunOutput -Raw
                        $diagnostics += "Direct XamlCompiler result:"
                        $diagnostics += $result.Substring(0, [Math]::Min($result.Length, 3000))
                    }
                }
            }
        }
        else {
            $diagnostics = @($output | Where-Object { $_.ToString() -match '(?i)(error|failed|NU\d{4})' })
            if ($diagnostics.Count -eq 0) { $diagnostics = @($output | Select-Object -Last 25) }
        }
        foreach ($line in $diagnostics) {
            $message = $line.ToString() -replace '%', '%25' -replace "`r", '%0D' -replace "`n", '%0A'
            Write-Output "::error title=dotnet failed::$message"
        }
        throw "dotnet $($Arguments[0]) failed with exit code $exitCode."
    }
}

$project = Join-Path $PSScriptRoot "BIDM.Desktop\BIDM.Desktop.csproj"
$browserHostProject = Join-Path $PSScriptRoot "BIDM.BrowserHost\BIDM.BrowserHost.csproj"
$targetFramework = "net8.0-windows10.0.19041.0"
$runtime = "win-x64"

if (-not (Test-Path -LiteralPath $project)) {
    throw "Projet BDM introuvable : $project"
}

Write-Host "SDK .NET utilisé :"
Invoke-DotNet @("--version")

Write-Host "Restauration du projet WinUI 3 pour $runtime..."
Invoke-DotNet @("restore", $project, "--runtime", $runtime)

Write-Host "Compilation WinUI 3 ($Configuration, $runtime)..."
Invoke-DotNet @("build", $project, "--configuration", $Configuration, "--runtime", $runtime, "--no-restore")

$output = Join-Path $PSScriptRoot "BIDM.Desktop\bin\$Configuration\$targetFramework\$runtime\BDM.exe"
if (-not (Test-Path -LiteralPath $output)) {
    throw "Compilation terminée, mais BDM.exe est absent du dossier attendu : $output"
}

Write-Host "Compilation WinUI réussie : $output"

Write-Host "Restauration et compilation de l’hôte Native Messaging..."
Invoke-DotNet @("restore", $browserHostProject, "--runtime", $runtime)
Invoke-DotNet @("build", $browserHostProject, "--configuration", $Configuration, "--runtime", $runtime, "--no-restore")

$hostOutput = Join-Path $PSScriptRoot "BIDM.BrowserHost\bin\$Configuration\net8.0-windows10.0.19041.0\win-x64\BDM.BrowserHost.exe"
if (-not (Test-Path -LiteralPath $hostOutput)) {
    throw "Compilation terminée, mais BDM.BrowserHost.exe est absent : $hostOutput"
}

Write-Host "Validation de compilation réussie : BDM et hôte navigateur."
Write-Host "Aucun transfert n’a été lancé. aria2c.exe n’est pas fourni par ce dépôt à cette étape."
