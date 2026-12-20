param(
    [Parameter(Mandatory = $true)][int]$ProcessId,
    [Parameter(Mandatory = $true)][string]$DownloadName,
    [Parameter(Mandatory = $true)][string]$DownloadFolder,
    [Parameter(Mandatory = $true)][string]$OutputDirectory,
    [switch]$AfterRestore
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

[System.IO.Directory]::CreateDirectory($OutputDirectory) | Out-Null
$process = Get-Process -Id $ProcessId -ErrorAction Stop
$hwnd = [IntPtr]$process.MainWindowHandle
if ($hwnd -eq [IntPtr]::Zero) { throw "BDM process $ProcessId has no main window handle." }
$window = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
if ($null -eq $window) { throw 'UI Automation could not attach to the visible BDM window.' }

function Find-ById([string]$automationId) {
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty,
        $automationId)
    return $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function Find-ByName([string]$name) {
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::NameProperty,
        $name)
    return $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function Wait-For([scriptblock]$predicate, [string]$message, [int]$timeoutSeconds = 15) {
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSeconds)
    while ([DateTime]::UtcNow -lt $deadline) {
        $result = & $predicate
        if ($result) { return $result }
        Start-Sleep -Milliseconds 150
    }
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
    $list = Require-Element $listId
    $nameCondition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::NameProperty,
        $DownloadName)
    $typeCondition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::ListItem)
    $condition = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.Condition[]]@($nameCondition, $typeCondition))
    return $list.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function Select-Download([string]$listId = 'Bdm.DownloadList') {
    $download = Wait-For { Find-DownloadItem $listId } "The list '$listId' did not show '$DownloadName'."
    $download.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    return $download
}

$download = Wait-For { Find-DownloadItem } "The visible BDM list did not show '$DownloadName'."
if ($AfterRestore) {
    Click-Element 'Bdm.Settings'
    $folder = Wait-For {
        $element = Require-Element 'Bdm.DownloadFolder'
        if (-not $element.Current.IsOffscreen) { $element } else { $null }
    } 'The settings page did not open after restoring the session.'
    if ($folder.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value -ne $DownloadFolder) {
        throw 'The configured download folder was not restored after restarting BDM.'
    }
    Save-WindowScreenshot '07-settings-restored.png'
    Click-Element 'Bdm.Home'
    $null = Wait-For { -not (Require-Element 'Bdm.DownloadList').Current.IsOffscreen } 'The home page did not return after session restoration.'
    $null = Wait-For { Find-DownloadItem } "The restored download '$DownloadName' is not visible on the home page."
    Save-WindowScreenshot '08-session-restored.png'
    Write-Output "PASS: restored download '$DownloadName' and configured download folder are visible after restarting BDM."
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
$null = Wait-For { Find-ByName 'Aucun résultat' } 'Search did not show its empty-result state.'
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
Click-Element 'Bdm.Home'
$null = Wait-For { -not (Require-Element 'Bdm.DownloadList').Current.IsOffscreen } 'The home page did not return after visiting settings.'
$null = Wait-For { Find-DownloadItem } "The download '$DownloadName' disappeared while navigating the UI."
Write-Output "PASS: visible BDM home, active filter, pause/resume, search, queue and settings flows; download folder is '$DownloadFolder'."
