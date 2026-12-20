# The Windows 11 Arm runner can start its desktop tests behind first-sign-in privacy setup.
# Hide that one screen without answering it. Windows PowerShell loads UI Automation from the .NET Framework.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:RUNNER_OS -ne 'Windows' -or $env:RUNNER_ARCH -ne 'ARM64' -or
    $env:GITHUB_JOB -notin @('install', 'exercise')) {
  throw 'Only the hosted Windows Arm desktop install and upgrade jobs can prepare this screen.'
}

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -Name Setup -Namespace Keypaste -MemberDefinition @'
[DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
[DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
[DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr h, int command);
'@

function OwnerId([IntPtr]$handle) {
  [uint32]$ownerId = 0
  [void][Keypaste.Setup]::GetWindowThreadProcessId($handle, [ref]$ownerId)
  return $ownerId
}

function Refuse([string]$reason) {
  throw "$reason. Refusing desktop input."
}

# UI Automation can expose both hidden and visible elements with the same name.
function RequireVisibleHeading($headings) {
  if ($headings.Count -eq 0) { Refuse 'The exact privacy heading was not found' }
  $onScreen = 0
  foreach ($heading in $headings) {
    $current = $heading.Current
    if ($current.IsOffscreen) { continue }
    $onScreen++
    $bounds = $current.BoundingRectangle
    if ($bounds.Width -gt 0 -and $bounds.Height -gt 0) { return }
  }
  if ($onScreen -eq 0) { Refuse 'All matching privacy headings are offscreen' }
  Refuse 'No onscreen privacy heading has positive width and height'
}

$handle = [Keypaste.Setup]::GetForegroundWindow()
if ($handle -eq [IntPtr]::Zero) { return }
$auto = [System.Windows.Automation.AutomationElement]
$window = $auto::FromHandle($handle)
$heading = New-Object System.Windows.Automation.PropertyCondition($auto::NameProperty, 'Choose privacy settings for your device')
$prompts = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, $heading)
if ($prompts.Count -eq 0 -and $window.Current.Name -cne 'Microsoft account') { return }

$owner = Get-Process -Id (OwnerId $handle)
$cloud = "$env:SystemRoot\SystemApps\Microsoft.Windows.CloudExperienceHost_cw5n1h2txyewy"
$hosts = @(
  "$env:SystemRoot\System32\ApplicationFrameHost.exe"
  "$env:SystemRoot\System32\WWAHost.exe"
  "$cloud\CloudExperienceHostBroker.exe"
  "$cloud\CloudExperienceHost.exe"
)
if ($owner.SessionId -ne (Get-Process -Id $PID).SessionId) { Refuse 'The setup window belongs to another session' }
if ($owner.Path -notin $hosts) { Refuse 'The window owner is not an expected Windows setup host' }
if ($window.Current.ProcessId -ne $owner.Id) { Refuse 'UI Automation and Windows disagree on the window owner' }
if ($window.Current.Name -cne 'Microsoft account') { Refuse 'The setup window title does not match' }
RequireVisibleHeading $prompts

# The foreground might have changed while UI Automation read the screen.
if ([Keypaste.Setup]::GetForegroundWindow() -ne $handle -or (OwnerId $handle) -ne $owner.Id) {
  Refuse 'The setup window or its owner changed'
}
if (-not [Keypaste.Setup]::ShowWindowAsync($handle, 0)) {
  Refuse 'Could not hide Windows privacy setup'
}
$deadline = [DateTime]::UtcNow.AddSeconds(5)
do {
  if (-not [Keypaste.Setup]::IsWindowVisible($handle) -and [Keypaste.Setup]::GetForegroundWindow() -ne $handle) {
    Write-Output 'Hid Windows privacy setup without answering it.'
    return
  }
  Start-Sleep -Milliseconds 100
} while ([DateTime]::UtcNow -lt $deadline)
Refuse 'Windows privacy setup still covers the desktop'
