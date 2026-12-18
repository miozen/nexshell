# NRP-1B external PowerShell helper.
# ASCII-only on purpose: Windows PowerShell 5.1 reads BOM-less files as ANSI,
# so non-ASCII text breaks string quoting. No Chinese characters in this file.
#
# Run from any directory (absolute path required if not in repo root):
#   powershell -ExecutionPolicy Bypass -File "D:\20_Projects\pixshell\scripts\nrp1b\external-run.ps1" -Action all
#   powershell -ExecutionPolicy Bypass -File "D:\20_Projects\pixshell\scripts\nrp1b\external-run.ps1" -Action gui
#   powershell -ExecutionPolicy Bypass -File "D:\20_Projects\pixshell\scripts\nrp1b\external-run.ps1" -Action uia
#   powershell -ExecutionPolicy Bypass -File "D:\20_Projects\pixshell\scripts\nrp1b\external-run.ps1" -Action cleanup
#
# Actions: setup | start | smoke | status | stop | cleanup | all | gui | uia
# Safety: only nrp1b_* isolated resources, loopback port 22222; does not touch
# system sshd(22), real credentials, existing network, NexShell architecture,
# or any security policy.

[CmdletBinding()]
param(
  [string]$Distro = "Ubuntu",
  [ValidateSet("setup", "start", "smoke", "status", "stop", "cleanup", "all", "rebuild", "gui", "uia")]
  [string]$Action = "all"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$wslScriptsRel = "scripts/nrp1b"

function Convert-ToWslPath {
  param([string]$WindowsPath)
  $p = $WindowsPath -replace '\\', '/'
  if ($p -match '^([A-Za-z]):(.*)$') {
    return "/mnt/$($Matches[1].ToLower())$($Matches[2])"
  }
  return $p
}

$wslDir = Convert-ToWslPath (Join-Path $repoRoot $wslScriptsRel)
$exePath = Join-Path $repoRoot "win/bin/Release/net10.0-windows/win-x64/NexShell.exe"

function Assert-Wsl {
  $cmd = Get-Command wsl -ErrorAction SilentlyContinue
  if (-not $cmd) { throw "wsl.exe not found. Install WSL 2 first." }
}

function Invoke-WslScript {
  param([string]$Script, [switch]$AsRoot)
  $wslArgs = @("-d", $Distro)
  if ($AsRoot) { $wslArgs += @("--user", "root") }
  $wslArgs += @("--", "bash", "$wslDir/$Script")
  Write-Host "[nrp1b] wsl $Script (root=$AsRoot)" -ForegroundColor Cyan
  & wsl @wslArgs
  if ($LASTEXITCODE -ne 0) { throw "WSL script $Script failed with exit code $LASTEXITCODE" }
}

function Invoke-Preflight {
  Assert-Wsl
  Write-Host "[nrp1b] distro: $Distro" -ForegroundColor Cyan
  Write-Host "[nrp1b] normalize line endings (CRLF -> LF)" -ForegroundColor Cyan
  $sedCmd = "sed -i 's/\r`$//' $wslDir/*.sh"
  & wsl -d $Distro --user root -- bash -c $sedCmd
  if ($LASTEXITCODE -ne 0) { throw "Line-ending normalization failed" }
}

function Invoke-Gui {
  if (-not (Test-Path $exePath)) { throw "NexShell.exe not found: $exePath (build Release first)" }
  Write-Host "[nrp1b] launching NexShell: $exePath" -ForegroundColor Cyan
  Start-Process -FilePath $exePath
  Write-Host "[nrp1b] launch requested. Run snapshot menu and baseline cases in GUI." -ForegroundColor Green
}

function Invoke-UiaProbe {
  Write-Host "[nrp1b] read-only UI Automation probe (no click, no input)" -ForegroundColor Cyan
  try {
    Add-Type -AssemblyName UIAutomationClient -ErrorAction Stop
    Add-Type -AssemblyName UIAutomationTypes -ErrorAction Stop
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    "UIA_OK RootName=[$($root.Current.Name)]"
    $cond = New-Object System.Windows.Automation.PropertyCondition(
      [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
      [System.Windows.Automation.ControlType]::Window)
    $wins = $root.FindAll([System.Windows.Automation.TreeScope]::Children, $cond)
    "WindowCount=$($wins.Count)"
    $nexPids = @(Get-Process -Name NexShell -ErrorAction SilentlyContinue | ForEach-Object { $_.Id })
    "NEXSHELL_PROCESS_IDS=$($nexPids -join ',')"
    $i = 0
    foreach ($w in $wins) {
      $name = $w.Current.Name
      $procId = $w.Current.ProcessId
      if ($i -lt 12) {
        "WIN[$i] Name=[$name] Class=[$($w.Current.ClassName)] Pid=[$procId]"
      }
      if ($nexPids -contains $procId) {
        "NEXSHELL_WINDOW Name=[$name] Class=[$($w.Current.ClassName)] Pid=[$procId]"
        $menuCond = New-Object System.Windows.Automation.PropertyCondition(
          [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
          [System.Windows.Automation.ControlType]::MenuItem)
        $menus = $w.FindAll([System.Windows.Automation.TreeScope]::Descendants, $menuCond)
        $helpFound = 0
        foreach ($m in $menus) {
          if ($m.Current.Name -match " Help|Help|\u5e2e\u52a9") { $helpFound++ }
        }
        "HELP_MENU_FOUND=$helpFound"
      }
      $i++
    }
  } catch {
    "UIA_PROBE_FAIL: $($_.Exception.GetType().FullName) - $($_.Exception.Message)"
  }
}

switch ($Action) {
  "setup"   { Invoke-Preflight; Invoke-WslScript "wsl-setup.sh" -AsRoot }
  "start"   { Invoke-Preflight; Invoke-WslScript "wsl-start.sh" -AsRoot; Invoke-WslScript "wsl-status.sh" -AsRoot }
  "smoke"   { Invoke-Preflight; Invoke-WslScript "wsl-smoke.sh" -AsRoot }
  "status"  { Invoke-Preflight; Invoke-WslScript "wsl-status.sh" -AsRoot }
  "stop"    { Invoke-Preflight; Invoke-WslScript "wsl-stop.sh" -AsRoot }
  "cleanup" { Invoke-Preflight; Invoke-WslScript "wsl-cleanup.sh" -AsRoot }
  "gui"     { Invoke-Gui }
  "uia"     { Invoke-UiaProbe }
  "rebuild" {
    Invoke-Preflight
    Invoke-WslScript "wsl-setup.sh" -AsRoot
    Invoke-WslScript "wsl-stop.sh" -AsRoot
    Invoke-WslScript "wsl-start.sh" -AsRoot
    Invoke-WslScript "wsl-smoke.sh" -AsRoot
    Invoke-WslScript "wsl-status.sh" -AsRoot
  }
  "all"     {
    Invoke-Preflight
    Invoke-WslScript "wsl-setup.sh" -AsRoot
    Invoke-WslScript "wsl-start.sh" -AsRoot
    Invoke-WslScript "wsl-smoke.sh" -AsRoot
    Invoke-WslScript "wsl-status.sh" -AsRoot
    Write-Host "[nrp1b] WSL environment ready. Launch GUI then run -Action uia." -ForegroundColor Green
  }
}
