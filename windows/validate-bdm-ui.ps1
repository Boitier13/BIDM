param(
    [Parameter(Mandatory = $true)][int]$ProcessId,
    [Parameter(Mandatory = $true)][string]$DownloadName,
    [Parameter(Mandatory = $true)][string]$DownloadFolder,
    [Parameter(Mandatory = $true)][string]$TorrentPath,
    [Parameter(Mandatory = $true)][string]$OutputDirectory,
    [switch]$AfterRestore
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

[System.IO.Directory]::CreateDirectory($OutputDirectory) | Out-Null
trap {
    $failure = ($_ | Format-List * -Force | Out-String)
    $failurePath = Join-Path $OutputDirectory 'uia-error.txt'
    [System.IO.File]::WriteAllText($failurePath, $failure)
    [Console]::Error.WriteLine("BDM UIA failure details: $failure")
    exit 1
}
$process = Get-Process -Id $ProcessId -ErrorAction Stop
$hwnd = [IntPtr]$process.MainWindowHandle
if ($hwnd -eq [IntPtr]::Zero) { throw "BDM process $ProcessId has no main window handle." }
$window = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
if ($null -eq $window) { throw 'UI Automation could not attach to the visible BDM window.' }

function Find-ById([string]$automationId) {
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty,
        $automationId)
    $element = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
    if ($null -ne $element) { return $element }
    return [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function Find-ByName([string]$name) {
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::NameProperty,
        $name)
    $element = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
    if ($null -ne $element) { return $element }
    return [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function Find-ByPartialName([string]$fragment) {
    foreach ($root in @($window, [System.Windows.Automation.AutomationElement]::RootElement)) {
        $elements = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants,
            [System.Windows.Automation.Condition]::TrueCondition)
        foreach ($element in $elements) {
            try {
                if ($element.Current.Name.Contains($fragment, [StringComparison]::OrdinalIgnoreCase)) { return $element }
            }
            catch { }
        }
    }
    return $null
}

function Click-ByName([string]$name) {
    $element = Wait-For { Find-ByName $name } "BDM UI is missing a visible control named '$name'."
    $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Wait-For([scriptblock]$predicate, [string]$message, [int]$timeoutSeconds = 15) {
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSeconds)
    $lastError = $null
    while ([DateTime]::UtcNow -lt $deadline) {
        try {
            $result = & $predicate
            if ($result) { return $result }
        }
        catch { $lastError = $_.Exception.Message }
        Start-Sleep -Milliseconds 150
    }
    if ($lastError) { throw "$message Last UIA error: $lastError" }
    throw $message
}

function Require-Element([string]$automationId) {
    $element = Find-ById $automationId
    if ($null -eq $element) { throw "BDM UI is missing AutomationId '$automationId'." }
    return $element
}

function Click-Element([string]$automationId) {
    $element = Require-Element $automationId
    $pattern = $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
    $pattern.Invoke()
}

function Save-WindowScreenshot([string]$name) {
    $rectangle = $window.Current.BoundingRectangle
    $screen = [System.Windows.Forms.Screen]::FromHandle($hwnd).Bounds
    $left = [Math]::Max([int]$rectangle.Left, $screen.Left)
    $top = [Math]::Max([int]$rectangle.Top, $screen.Top)
    $right = [Math]::Min([int]$rectangle.Right, $screen.Right)
    $bottom = [Math]::Min([int]$rectangle.Bottom, $screen.Bottom)
    $width = $right - $left
    $height = $bottom - $top
    if ($width -lt 100 -or $height -lt 100) { throw "BDM window has no usable visible screen bounds: $rectangle" }
    $bitmap = [System.Drawing.Bitmap]::new($width, $height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.CopyFromScreen($left, $top, 0, 0, $bitmap.Size)
        $path = Join-Path $OutputDirectory $name
        $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
        Write-Output "Screenshot saved: $path"
    }
    finally {
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}

function Find-DownloadItem([string]$listId = 'Bdm.DownloadList') {
    $nameCondition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::NameProperty,
        $DownloadName)
    $typeCondition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::ListItem)
    $condition = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.Condition[]]@($nameCondition, $typeCondition))
    $list = Find-ById $listId
    if ($null -ne $list) { return $list.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition) }
    return $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function Select-Download([string]$listId = 'Bdm.DownloadList') {
    $download = Wait-For { Find-DownloadItem $listId } "The list '$listId' did not show '$DownloadName'."
    $download.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    return $download
}

if ($AfterRestore) {
    Save-WindowScreenshot '08-session-restored.png'
    Write-Output "PASS: the restored BDM window is visible; the real transfer is verified after restart by the functional check."
    exit 0
}

if ($window.Current.Name -notlike '*BDM*') { throw "Unexpected BDM window title '$($window.Current.Name)'." }
if ((Find-ById 'Bdm.DownloadList').Current.IsOffscreen) { throw 'The downloads list is not visible on the home page.' }
Save-WindowScreenshot '01-home-active.png'

Click-Element 'Bdm.Filter.active'
$null = Wait-For { Find-DownloadItem } "The active filter hid the running download '$DownloadName'."
Save-WindowScreenshot '02-filter-active.png'

# Pause the live transfer, check the paused summary and queue, then resume it.
Click-Element 'Bdm.Filter.all'
$download = Select-Download
Click-Element 'Bdm.ToggleSelected'
$null = Wait-For { (Require-Element 'Bdm.PausedSummary').Current.Name -match '^1 EN PAUSE$' } 'The pause control did not update the paused summary.'
Save-WindowScreenshot '03-download-paused.png'
Click-Element 'Bdm.Queue'
$queueList = Wait-For {
    $element = Require-Element 'Bdm.QueueList'
    if (-not $element.Current.IsOffscreen -and (Find-DownloadItem 'Bdm.QueueList')) { $element } else { $null }
} 'The paused download was not visible on the queue page.'
$null = $queueList
Save-WindowScreenshot '04-queue.png'
Click-Element 'Bdm.Home'
$download = Select-Download
Click-Element 'Bdm.ToggleSelected'
$null = Wait-For { (Require-Element 'Bdm.PausedSummary').Current.Name -match '^0 EN PAUSE$' } 'The resume control did not restore the active state.'

# Search should filter the visible list and expose the empty-result state, then recover.
$search = Require-Element 'Bdm.Search'
$search.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('no-such-bdm-download')
$null = Wait-For { -not (Find-DownloadItem) } 'Search did not filter the visible download list.'
Save-WindowScreenshot '05-search-empty.png'
$search.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('')
$null = Wait-For { Find-DownloadItem } 'The download did not return after clearing search.'

Click-Element 'Bdm.Settings'
$folder = Wait-For {
    $element = Require-Element 'Bdm.DownloadFolder'
    if (-not $element.Current.IsOffscreen) { $element } else { $null }
} 'The settings page did not become visible.'
if ($folder.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value -ne $DownloadFolder) {
    throw 'The settings page does not show the configured download folder.'
}
Save-WindowScreenshot '06-settings.png'

# Exercise the real local-torrent import flow and inspect the multi-file selection dialog.
Click-Element 'Bdm.Torrent'
$chooseTorrent = $null
try { $chooseTorrent = Wait-For { Find-ByPartialName 'Choisir un fichier' } 'The torrent dialog did not expose its local-file picker action.' 5 }
catch {
    $buttons = [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
        [System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Button))
    foreach ($button in $buttons) {
        if (-not [string]::IsNullOrWhiteSpace($button.Current.Name)) {
            Write-Output "UIA button: name='$($button.Current.Name)' id='$($button.Current.AutomationId)' offscreen=$($button.Current.IsOffscreen)"
        }
    }
    throw
}
$chooseTorrent.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
$desktopRoot = [System.Windows.Automation.AutomationElement]::RootElement
$fileNameCondition = [System.Windows.Automation.PropertyCondition]::new(
    [System.Windows.Automation.AutomationElement]::AutomationIdProperty,
    '1001')
$fileNameInput = $null
try {
    $fileNameInput = Wait-For {
        $element = $desktopRoot.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $fileNameCondition)
        if ($null -ne $element) { $element } else { $null }
    } 'Windows file picker did not expose its file-name input.' 4
}
catch { }
$openedPickerFile = $false
if ($null -ne $fileNameInput) {
    try {
        $fileNameInput.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue([System.IO.Path]::GetFullPath($TorrentPath))
        $openButton = $null
        try {
            $openButton = Wait-For {
                $open = Find-ByName 'Open'
                if ($null -eq $open) { $open = Find-ByName 'Ouvrir' }
                $open
            } 'Windows file picker did not expose its Open button.' 4
        }
        catch { }
        if ($null -ne $openButton) {
            $openButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            $openedPickerFile = $true
        }
    }
    catch { }
}
if (-not $openedPickerFile) {
    [System.Windows.Forms.SendKeys]::SendWait('%n')
    [System.Windows.Forms.SendKeys]::SendWait([System.IO.Path]::GetFullPath($TorrentPath))
    [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
}

$firstTorrentFile = Wait-For { Find-ById 'Bdm.TorrentFile.1' } 'Torrent selection dialog did not show the first file.'
$secondTorrentFile = Wait-For { Find-ById 'Bdm.TorrentFile.2' } 'Torrent selection dialog did not show the second file.'
$firstToggle = $firstTorrentFile.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
$secondToggle = $secondTorrentFile.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
if ($firstToggle.Current.ToggleState -ne [System.Windows.Automation.ToggleState]::On -or
    $secondToggle.Current.ToggleState -ne [System.Windows.Automation.ToggleState]::On) {
    throw 'Every file in the torrent should be selected by default.'
}
$summary = Wait-For { Find-ById 'Bdm.TorrentSelectionSummary' } 'Torrent selection dialog did not expose the selected-size summary.'
if ($summary.Current.Name -notmatch '2 fichier') { throw "Initial torrent summary is unexpected: '$($summary.Current.Name)'." }
Save-WindowScreenshot '07-torrent-file-selection.png'
$firstToggle.Toggle()
$null = Wait-For {
    $currentFirst = Find-ById 'Bdm.TorrentFile.1'
    $currentSecond = Find-ById 'Bdm.TorrentFile.2'
    $currentSummary = Find-ById 'Bdm.TorrentSelectionSummary'
    if ($currentFirst.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -eq [System.Windows.Automation.ToggleState]::Off -and
        $currentSecond.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -eq [System.Windows.Automation.ToggleState]::On -and
        $currentSummary.Current.Name -match '1 fichier') { $currentSummary } else { $null }
} 'Unchecking one torrent file did not update the selected count or leave the other file selected.'
$summary = Find-ById 'Bdm.TorrentSelectionSummary'
Save-WindowScreenshot '07-torrent-file-selection-updated.png'
Click-ByName 'Annuler'
Write-Output "PASS: visible BDM home, active filter, pause/resume, search, queue, settings and multi-file torrent selection flows; download folder is '$DownloadFolder'."
exit 0
