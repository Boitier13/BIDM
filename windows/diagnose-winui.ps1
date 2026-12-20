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
    $inputJson = Get-Content -LiteralPath $inputFile.FullName -Raw
    Publish-Diagnostic "XAML compiler input JSON size: $($inputJson.Length) characters; prefix: $($inputJson.Substring(0, [Math]::Min($inputJson.Length, 2500)))"
}

if ($inputFile -and $compiler) {
    Publish-Diagnostic "Starting direct XamlCompiler invocation."
    $diagnosticOutput = Join-Path $inputFile.DirectoryName "output-diagnostic.json"
    $stdoutPath = Join-Path $env:RUNNER_TEMP "xaml-compiler.stdout.txt"
    $stderrPath = Join-Path $env:RUNNER_TEMP "xaml-compiler.stderr.txt"
    try {
        $argumentLine = '"{0}" "{1}"' -f $inputFile.FullName, $diagnosticOutput
        $process = Start-Process -FilePath $compiler.FullName -ArgumentList $argumentLine -WorkingDirectory $inputFile.DirectoryName -Wait -PassThru -NoNewWindow -RedirectStandardOutput $stdoutPath -RedirectStandardError $stderrPath
        Publish-Diagnostic "Direct XamlCompiler exit code: $($process.ExitCode)"
        foreach ($path in @($stdoutPath, $stderrPath)) {
            if (Test-Path -LiteralPath $path) {
                foreach ($line in Get-Content -LiteralPath $path | Select-Object -Last 20) {
                    Publish-Diagnostic "$([IO.Path]::GetFileName($path)): $line"
                }
            }
        }
        if (Test-Path -LiteralPath $diagnosticOutput) {
            $result = Get-Content -LiteralPath $diagnosticOutput -Raw
            Publish-Diagnostic "Direct XamlCompiler output JSON: $($result.Substring(0, [Math]::Min($result.Length, 5000)))"
        }
    else {
        Publish-Diagnostic "Direct XamlCompiler invocation did not create an output JSON."
    }
}

$recentEvents = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = (Get-Date).AddMinutes(-5) } -ErrorAction SilentlyContinue |
    Where-Object { $_.ProviderName -match '(?i)\.NET Runtime|Application Error' -and $_.Message -match '(?i)XamlCompiler|Microsoft.UI.Xaml' } |
    Select-Object -First 5
foreach ($event in $recentEvents) {
    $message = ($event.Message -replace "`r?`n", ' ')
    Publish-Diagnostic "Windows event $($event.Id): $($message.Substring(0, [Math]::Min($message.Length, 2500)))"
}
    catch {
        Publish-Diagnostic "Direct XamlCompiler invocation threw $($_.Exception.GetType().FullName): $($_.Exception.Message)"
    }
}
