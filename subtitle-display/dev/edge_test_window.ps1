# Minimize / restore the TEST Edge window (profile dev\edge-test-profile only), or switch its active tab away (-NewTab).
param([ValidateSet('min','restore','newtab','closetab')][string]$Do = 'min')
Add-Type -Namespace E -Name W -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool ShowWindow(System.IntPtr h, int c);
[DllImport("user32.dll")] public static extern bool IsIconic(System.IntPtr h);
'@
$pids = (Get-CimInstance Win32_Process -Filter "Name='msedge.exe'" | Where-Object { $_.CommandLine -like "*edge-test-profile*" }).ProcessId
$wins = Get-Process -Id $pids -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 }
foreach ($w in $wins) {
  switch ($Do) {
    'min'     { [E.W]::ShowWindow($w.MainWindowHandle, 6) | Out-Null }
    'restore' { [E.W]::ShowWindow($w.MainWindowHandle, 9) | Out-Null }
  }
  "{0} '{1}' minimized={2}" -f $w.Id, $w.MainWindowTitle, [E.W]::IsIconic($w.MainWindowHandle)
}
if ($Do -eq 'newtab') {
  Start-Process "C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe" -ArgumentList "--user-data-dir=$PSScriptRoot\edge-test-profile",'about:blank'
  "opened a new tab (mock tab is now in the background)"
}
