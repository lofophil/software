# Closes (X) the Subtitle Display settings window via UI Automation (our own app) and reports process/window state.
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$AE = [System.Windows.Automation.AutomationElement]
$p = Get-Process SubtitleDisplay -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $p) { "not running"; exit 1 }
$cond = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $p.Id)
foreach ($w in $AE::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $cond)) {
  if ($w.Current.Name -like "*Subtitle Display*" -and $w.Current.Name -notlike "*Overlay*") {
    $w.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close(); "closed settings window (X)"
  }
}
