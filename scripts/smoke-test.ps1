<#
Starts the published app on a desktop session, checks its main window through UI Automation,
saves a screenshot, and checks that nothing crashed.
#>
param(
    [Parameter(Mandatory)] [string]$App,
    [Parameter(Mandatory)] [string]$Output
)
$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force $Output | Out-Null
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing

function Save-Screenshot([string]$Name) {
    $bounds = [System.Windows.Forms.SystemInformation]::VirtualScreen
    $bitmap = [System.Drawing.Bitmap]::new($bounds.Width, $bounds.Height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.CopyFromScreen($bounds.Location, [System.Drawing.Point]::Empty, $bounds.Size)
    $bitmap.Save((Join-Path (Resolve-Path $Output) "$Name.png"))
    $graphics.Dispose(); $bitmap.Dispose()
}

$started = Get-Date
$process = Start-Process (Resolve-Path $App) -PassThru
try {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id)
    for ($i = 0; $i -lt 60; $i++) {
        $window = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $condition)
        if ($window -or $process.HasExited) { break }
        Start-Sleep -Milliseconds 500
    }
    if ($process.HasExited) { throw "The app exited during startup with code $($process.ExitCode)." }
    if (-not $window) { throw "The main window did not appear." }
    Start-Sleep 2
    Save-Screenshot "main"
    $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition) |
        ForEach-Object { "$($_.Current.ControlType.ProgrammaticName) | $($_.Current.AutomationId) | $($_.Current.Name)" }
    "Main window appeared: $($window.Current.Name)"
}
finally {
    if (-not $process.HasExited) { $process.Kill() }
    Get-WinEvent -FilterHashtable @{ LogName = "Application"; StartTime = $started; Level = 2 } -ErrorAction SilentlyContinue |
        ForEach-Object { $_.Message }
}
