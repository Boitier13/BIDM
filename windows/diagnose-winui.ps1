$ErrorActionPreference = "Continue"
$projectDirectory = Join-Path $PSScriptRoot "BIDM.Desktop"
$objDirectory = Join-Path $projectDirectory "obj"

function Publish-Diagnostic([string]$Message) {
    $safe = $Message -replace '%', '%25' -replace "`r", '%0D' -replace "`n", '%0A'
    Write-Output "::error title=WinUI XAML diagnostic::$safe"
}

$generated = @(Get-ChildItem -LiteralPath $objDirectory -Recurse -File -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -match '(?i)(xaml|input\.json|output\.json|\.log$)' } |
    Sort-Object LastWriteTime -Descending)
Publish-Diagnostic "Generated files: $($generated.FullName -join '; ')"

$inputFile = Get-ChildItem -LiteralPath $objDirectory -Filter "input.json" -Recurse -File -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
$compiler = Get-ChildItem -LiteralPath (Join-Path $env:USERPROFILE ".nuget\packages\microsoft.windowsappsdk") -Filter "XamlCompiler.exe" -Recurse -File -ErrorAction SilentlyContinue |
    Select-Object -First 1
Publish-Diagnostic "XAML compiler inputs: input=$([bool]$inputFile), compiler=$([bool]$compiler)"

if ($inputFile) {
    try {
        $input = Get-Content -LiteralPath $inputFile.FullName -Raw | ConvertFrom-Json
        foreach ($property in $input.PSObject.Properties | Where-Object { $_.Name -match '(?i)xaml|error|diagnostic|input' }) {
            $value = ConvertTo-Json -InputObject $property.Value -Depth 5 -Compress
            Publish-Diagnostic "$($property.Name): $($value.Substring(0, [Math]::Min($value.Length, 2000)))"
        }
    }
    catch {
        Publish-Diagnostic "Could not parse XAML compiler input JSON: $($_.Exception.GetType().Name)"
    }
}

if ($inputFile -and $compiler) {
    Publish-Diagnostic "Beginning a direct XamlCompiler rerun."
    $diagnosticOutput = Join-Path $inputFile.DirectoryName "output-diagnostic.json"
    try {
        $compilerMessages = @(& $compiler.FullName $inputFile.FullName $diagnosticOutput 2>&1)
        $compilerExitCode = $LASTEXITCODE
        Publish-Diagnostic "Direct XamlCompiler exit code: $compilerExitCode; console lines: $($compilerMessages.Count)"
        foreach ($line in $compilerMessages | Select-Object -Last 20) {
            Publish-Diagnostic $line.ToString()
        }
    }
    catch {
        Publish-Diagnostic "Direct XamlCompiler invocation threw $($_.Exception.GetType().FullName): $($_.Exception.Message)"
    }
    if (Test-Path -LiteralPath $diagnosticOutput) {
        $result = Get-Content -LiteralPath $diagnosticOutput -Raw
        Publish-Diagnostic "Direct XamlCompiler output JSON: $($result.Substring(0, [Math]::Min($result.Length, 5000)))"
    }
    else {
        Publish-Diagnostic "The direct XamlCompiler invocation did not create an output JSON."
    }
}
