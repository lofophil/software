# Reports visibility/minimized state of the Subtitle Display windows; optional -Minimize to minimize the settings window (our own app).
param([switch]$Minimize)
Add-Type -Namespace W -Name U -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool IsWindowVisible(System.IntPtr h);
[DllImport("user32.dll")] public static extern bool IsIconic(System.IntPtr h);
[DllImport("user32.dll")] public static extern bool ShowWindow(System.IntPtr h, int c);
[DllImport("user32.dll")] public static extern System.IntPtr GetWindow(System.IntPtr h, uint c);
'@
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$AE = [System.Windows.Automation.AutomationElement]
$p = Get-Process SubtitleDisplay -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $p) { "not running"; exit 1 }
$cond = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $p.Id)
foreach ($w in $AE::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $cond)) {
  $h = [IntPtr]$w.Current.NativeWindowHandle
  "{0,-40} visible={1} minimized={2} owner={3}" -f $w.Current.Name, [W.U]::IsWindowVisible($h), [W.U]::IsIconic($h), [W.U]::GetWindow($h, 4)
  if ($Minimize -and $w.Current.Name -like "*Subtitle Display*" -and $w.Current.Name -notlike "*Overlay*") { [W.U]::ShowWindow($h, 6) | Out-Null; "  -> minimized settings window" }
}
