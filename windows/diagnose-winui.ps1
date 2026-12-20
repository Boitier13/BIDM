$ErrorActionPreference = "Continue"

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
