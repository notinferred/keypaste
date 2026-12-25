# First-sign-in setup can cover the hosted Windows Arm desktop even when UI Automation exposes no children.
# Identify it without changing focus. The launch driver repeats this check before it can hide the original window.
param([IntPtr]$ExpectedWindow = [IntPtr]::Zero, [uint32]$ExpectedOwner = 0)
$recheck = $PSBoundParameters.Count -ne 0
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

[DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);
[DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
[DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
private static extern int GetPackageFamilyName(IntPtr process, ref uint length, System.Text.StringBuilder family);

public static bool HasPackageFamily(uint processId, string expected) {
    const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
    if (process == IntPtr.Zero) return false;
    try {
        uint length = (uint)expected.Length + 1;
        var family = new System.Text.StringBuilder((int)length);
        return GetPackageFamilyName(process, ref length, family) == 0 && family.ToString() == expected;
    } finally {
        CloseHandle(process);
    }
}
'@

function OwnerId([IntPtr]$handle) {
  [uint32]$ownerId = 0
  [void][Keypaste.Setup]::GetWindowThreadProcessId($handle, [ref]$ownerId)
  return $ownerId
}

function Refuse([string]$reason) {
  throw "$reason. Refusing desktop input."
}

function RequireWindowIdentity($window, $owner) {
  if ($window.Current.ProcessId -ne $owner.Id) { Refuse 'UI Automation and Windows disagree on the window owner' }
  if ($window.Current.Name -cne 'Microsoft account') { Refuse 'The setup window title does not match' }
}

# Only the read before installation writes the job record. Rechecking must match it exactly.
function RecordSetup([string]$state) {
  if ($recheck) {
    if ($state -cne "$($ExpectedWindow.ToInt64()):$ExpectedOwner") { Refuse 'The original setup window changed' }
    return
  }
  [IO.File]::AppendAllText($env:GITHUB_ENV, "KEYPASTE_WINDOWS_SETUP=$state" + [Environment]::NewLine)
}

function Visible($info) {
  if ($info.IsOffscreen) { return $false }
  $bounds = $info.BoundingRectangle
  return $bounds.Width -gt 0 -and $bounds.Height -gt 0
}

function RequireSetupWindow($window, $headings, [string]$text) {
  foreach ($heading in $headings) {
    if (Visible $heading.Current) { return }
  }

  # A web view can expose a wrapped heading only as separate lines in the raw tree.
  $walker = [System.Windows.Automation.TreeWalker]::RawViewWalker
  $types = [System.Windows.Automation.ControlType]
  $cache = New-Object System.Windows.Automation.CacheRequest
  $cache.TreeFilter = [System.Windows.Automation.Automation]::RawViewCondition
  foreach ($property in @($auto::NameProperty, $auto::ControlTypeProperty, $auto::IsOffscreenProperty,
      $auto::BoundingRectangleProperty, $auto::IsTextPatternAvailableProperty)) {
    $cache.Add($property)
  }

  # Cache the properties with each step and bound the work even if the provider keeps returning nodes.
  $parents = New-Object System.Collections.Queue
  $parents.Enqueue($window)
  $seen = $visible = $documents = $providers = 0
  $timer = [Diagnostics.Stopwatch]::StartNew()
  :walk while ($parents.Count -and $timer.Elapsed.TotalSeconds -lt 10) {
    $prefix = ''
    $node = $walker.GetFirstChild($parents.Dequeue(), $cache)
    while ($node -and $timer.Elapsed.TotalSeconds -lt 10) {
      $parents.Enqueue($node)
      $info = $node.Cached
      $seen++
      if ($info.ControlType -eq $types::Document) { $documents++ }
      if ($node.GetCachedPropertyValue($auto::IsTextPatternAvailableProperty)) { $providers++ }

      # Only consecutive visible text siblings can complete a prefix of the exact heading.
      $line = ''
      if (Visible $info) {
        $visible++
        $name = ([string]$info.Name -replace '\s+', ' ').Trim()
        if ($text.Equals($name)) { return }
        if ($info.ControlType -eq $types::Text) { $line = $name }
      }
      if ($line -and $text.StartsWith("$line ", [StringComparison]::Ordinal)) {
        $prefix = $line
      } elseif ($line -and $prefix) {
        $prefix += " $line"
        if ($text.Equals($prefix)) { return }
        if (-not $text.StartsWith("$prefix ", [StringComparison]::Ordinal)) { $prefix = '' }
      } else {
        $prefix = ''
      }

      if ($seen -ge 256 -or $timer.Elapsed.TotalSeconds -ge 10) { break walk }
      $node = $walker.GetNextSibling($node, $cache)
    }
  }
  $limited = $seen -ge 256 -or $timer.Elapsed.TotalSeconds -ge 10
  # The hosted Arm setup screen can expose no children. Only a complete empty read permits package identity in place of the heading.
  if (-not $limited -and $headings.Count -eq 0 -and $seen -eq 0 -and $null -eq $node) {
    $info = $window.Current
    if (-not [string]::Equals($owner.Path, $wwaHost, [StringComparison]::OrdinalIgnoreCase) -or
        $info.ClassName -cne 'Windows.UI.Core.CoreWindow' -or $info.IsOffscreen -ne $false -or
        -not (Visible $info) -or -not [Keypaste.Setup]::IsWindowVisible($handle)) {
      Refuse 'An empty automation tree requires the visible Windows setup host'
    }
    if (-not [Keypaste.Setup]::HasPackageFamily($owner.Id, $setupFamily)) {
      Refuse 'Could not verify the package family of the Windows setup host'
    }
    if ($null -ne $walker.GetFirstChild($window, $cache) -or $timer.Elapsed.TotalSeconds -ge 10) {
      Refuse 'Could not confirm that the setup automation tree is still empty'
    }
    Write-Output 'Verified the Windows setup package with an empty automation tree.'
    return
  }
  Refuse "No visible privacy heading (raw nodes $seen, visible $visible, documents $documents, text providers $providers, limit reached $limited)"
}

$handle = [Keypaste.Setup]::GetForegroundWindow()
if ($recheck -and ($ExpectedWindow -eq [IntPtr]::Zero -or $ExpectedOwner -eq 0 -or
    $handle -ne $ExpectedWindow -or (OwnerId $handle) -ne $ExpectedOwner)) {
  Refuse 'The expected setup window is no longer in front'
}
if ($handle -eq [IntPtr]::Zero) { RecordSetup 'none'; return }
$auto = [System.Windows.Automation.AutomationElement]
$window = $auto::FromHandle($handle)
$headingText = 'Choose privacy settings for your device'
$heading = New-Object System.Windows.Automation.PropertyCondition($auto::NameProperty, $headingText)
$prompts = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, $heading)
if ($null -eq $prompts) { Refuse 'The heading query returned no collection' }
if ($prompts.Count -eq 0 -and $window.Current.Name -cne 'Microsoft account') { RecordSetup 'none'; return }

$owner = Get-Process -Id (OwnerId $handle)
$setupFamily = 'Microsoft.Windows.CloudExperienceHost_cw5n1h2txyewy'
$cloud = "$env:SystemRoot\SystemApps\$setupFamily"
$wwaHost = "$env:SystemRoot\System32\WWAHost.exe"
$hosts = @(
  "$env:SystemRoot\System32\ApplicationFrameHost.exe"
  $wwaHost
  "$cloud\CloudExperienceHostBroker.exe"
  "$cloud\CloudExperienceHost.exe"
)
if ($owner.SessionId -ne (Get-Process -Id $PID).SessionId) { Refuse 'The setup window belongs to another session' }
if ($owner.Path -notin $hosts) { Refuse 'The window owner is not an expected Windows setup host' }
RequireWindowIdentity $window $owner
RequireSetupWindow $window $prompts $headingText

# The window or its owner might have changed while UI Automation read the screen.
RequireWindowIdentity $window $owner
if ([Keypaste.Setup]::GetForegroundWindow() -ne $handle -or (OwnerId $handle) -ne $owner.Id) {
  Refuse 'The setup window or its owner changed'
}
if (-not [Keypaste.Setup]::IsWindowVisible($handle)) { Refuse 'The setup window is no longer visible' }
RecordSetup "$($handle.ToInt64()):$($owner.Id)"
