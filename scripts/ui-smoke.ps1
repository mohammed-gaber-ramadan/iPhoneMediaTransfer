[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$Executable)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
function Get-Control($Root, [string]$Id) {
    $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $Id)
    $element = $Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
    if (-not $element) { throw "Missing UI element: $Id" }
    return $element
}
function Open-Dialog($Window, $Button, [string]$Title) {
    $invoke = [System.Windows.Automation.InvokePattern]$Button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
    $invoke.Invoke()
    $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $Title)
    $deadline = [DateTime]::UtcNow.AddSeconds(12)
    while ([DateTime]::UtcNow -lt $deadline) {
        $dialog = $Window.FindFirst([System.Windows.Automation.TreeScope]::Children, $condition)
        if ($dialog) { return $dialog }
        Start-Sleep -Milliseconds 250
    }
    throw "$Title did not open."
}
$appProcess = Start-Process -FilePath $Executable -PassThru
try {
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    $window = $null
    while ([DateTime]::UtcNow -lt $deadline) {
        $appProcess.Refresh()
        if ($appProcess.HasExited) { throw 'Desktop exited during startup.' }
        if ($appProcess.MainWindowHandle -ne [IntPtr]::Zero) {
            $window = [System.Windows.Automation.AutomationElement]::FromHandle($appProcess.MainWindowHandle)
            break
        }
        Start-Sleep -Milliseconds 250
    }
    if (-not $window) { throw 'Desktop window did not appear within 30 seconds.' }
    $elements = @{}
    foreach ($automationId in @('Devices','DriverHelpButton','ScanButton','CollectionFilter','TypeFilter','FormatFilter','SortFiles','ResetFiltersButton','AdvancedFilters','FilterStatus','SelectAllCheckBox','MediaGrid','PreviewPane','Destination','TransferOptionsExpander','CopyButton','ImportButton','ManifestButton','AlbumsButton','HistoryButton','ProgressTitle','ProgressText','CompletedStatus','AlreadyCopiedStatus','SkippedStatus','FailedStatus')) {
        $elements[$automationId] = Get-Control $window $automationId
    }
    $advanced = [System.Windows.Automation.ExpandCollapsePattern]$elements['AdvancedFilters'].GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    if ($advanced.Current.ExpandCollapseState -ne [System.Windows.Automation.ExpandCollapseState]::Collapsed) { throw 'Advanced filters are open by default.' }
    $advanced.Expand()
    Start-Sleep -Milliseconds 200
    foreach ($automationId in @('FromDate','ToDate','MinSize','SourceFolderFilter')) { $elements[$automationId] = Get-Control $window $automationId }
    $expander = [System.Windows.Automation.ExpandCollapsePattern]$elements['TransferOptionsExpander'].GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    $expander.Expand()
    Start-Sleep -Milliseconds 200
    foreach ($automationId in @('IncludeDuplicates','Verification','Duplicates','Originals')) {
        $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $automationId)
        $element = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        if (-not $element) { throw "Missing expanded UI element: $automationId" }
        $elements[$automationId] = $element
    }
    $windowPattern = [System.Windows.Automation.WindowPattern]$window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)
    if ($windowPattern.Current.WindowVisualState -ne [System.Windows.Automation.WindowVisualState]::Maximized) { throw 'Desktop did not start maximized.' }
    $destinationValue = [System.Windows.Automation.ValuePattern]$elements['Destination'].GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    if ($destinationValue.Current.Value -ne 'D:\') { throw 'D:\ is not the startup destination.' }
    $duplicateToggle = [System.Windows.Automation.TogglePattern]$elements['IncludeDuplicates'].GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    if ($duplicateToggle.Current.ToggleState -ne [System.Windows.Automation.ToggleState]::On) { throw 'Intentional duplicate copying is not selected by default.' }
    foreach ($automationId in @('FromDate','ToDate','MinSize','MediaGrid')) { if ($elements[$automationId].Current.IsOffscreen) { throw "$automationId is clipped or offscreen at startup." } }
    foreach ($automationId in @('FromDate','ToDate')) {
        $editCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit)
        $dateText = $elements[$automationId].FindFirst([System.Windows.Automation.TreeScope]::Descendants, $editCondition)
        if (-not $dateText) { throw "$automationId does not expose its date text field." }
        $pickerBounds = $elements[$automationId].Current.BoundingRectangle
        $textBounds = $dateText.Current.BoundingRectangle
        $pickerCenter = $pickerBounds.Top + ($pickerBounds.Height / 2)
        $textCenter = $textBounds.Top + ($textBounds.Height / 2)
        if ([Math]::Abs($pickerCenter - $textCenter) -gt 3) { throw "$automationId text is not vertically centered." }
    }
    if ($elements['Devices'].Current.Name -like 'DeviceInfo*') { throw 'Connected device displays an internal object value.' }
    foreach ($automationId in @('CompletedStatus','AlreadyCopiedStatus','SkippedStatus','FailedStatus')) { if ($elements[$automationId].Current.IsOffscreen) { throw "$automationId is not visible in the transfer status card." } }
    $advanced.Collapse()
    $expander.Collapse()
    $albumsWindow = Open-Dialog $window $elements['AlbumsButton'] 'Albums'
    $guide = Get-Control $albumsWindow 'GuideTab'
    $guideSelection = [System.Windows.Automation.SelectionItemPattern]$guide.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
    $guideSelection.Select()
    if (-not $guideSelection.Current.IsSelected) { throw 'The Shortcut guide could not be opened.' }
    $albumsPattern = [System.Windows.Automation.WindowPattern]$albumsWindow.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)
    $albumsPattern.Close()
    $historyWindow = Open-Dialog $window $elements['HistoryButton'] 'Transfer history'
    $historyPattern = [System.Windows.Automation.WindowPattern]$historyWindow.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)
    $historyPattern.Close()
    Write-Host 'PASS desktop startup, toolbar and advanced filters, preview pane, Albums and Shortcut guide, centered date filters, D:\ default, separate result counts, and transfer history. This does not exercise a USB transfer or media decode.'
}
finally {
    if (-not $appProcess.HasExited) { $appProcess.CloseMainWindow() | Out-Null }
    if (-not $appProcess.WaitForExit(5000)) { Stop-Process -Id $appProcess.Id -Force }
}
