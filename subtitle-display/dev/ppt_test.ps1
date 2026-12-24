# Starts a full-screen PowerPoint slide show (test file in dev\) and reports whether the subtitle overlay
# is above the slide-show window in the z-order.  -Stop ends the slide show and closes PowerPoint.
param([switch]$Stop, [int]$Seconds = 0)
Add-Type -Namespace Z -Name W -MemberDefinition @'
[DllImport("user32.dll")] public static extern System.IntPtr GetTopWindow(System.IntPtr h);
[DllImport("user32.dll")] public static extern System.IntPtr GetWindow(System.IntPtr h, uint c);
[DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(System.IntPtr h, System.Text.StringBuilder s, int n);
[DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(System.IntPtr h, System.Text.StringBuilder s, int n);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(System.IntPtr h);
[DllImport("user32.dll")] public static extern int GetWindowLong(System.IntPtr h, int i);
'@
$pptPath = "$PSScriptRoot\ppt-test.pptx"

if ($Stop) {
  try { $app = [Runtime.InteropServices.Marshal]::GetActiveObject("PowerPoint.Application"); foreach ($w in @($app.SlideShowWindows)) { $w.View.Exit() }; foreach ($p in @($app.Presentations)) { $p.Close() }; $app.Quit() } catch { "stop: $($_.Exception.Message)" }
  "stopped"; exit 0
}

if (-not (Get-Process POWERPNT -ErrorAction SilentlyContinue) -or -not (Test-Path $pptPath)) {
  $app = New-Object -ComObject PowerPoint.Application
  if (-not (Test-Path $pptPath)) {
    $pres = $app.Presentations.Add($false)
    $s = $pres.Slides.Add(1, 12)
    $s.FollowMasterBackground = 0
    $s.Background.Fill.ForeColor.RGB = 0x804020
    $tb = $s.Shapes.AddTextbox(1, 60, 60, 800, 120); $tb.TextFrame.TextRange.Text = "PowerPoint full-screen test"; $tb.TextFrame.TextRange.Font.Size = 54
    $pres.SaveAs($pptPath); $pres.Close()
  }
} else { $app = [Runtime.InteropServices.Marshal]::GetActiveObject("PowerPoint.Application") }
$pres = $app.Presentations.Open($pptPath, $true, $false, $false)
$set = $pres.SlideShowSettings
$set.ShowPresenterView = 0
$null = $set.Run()
Start-Sleep -Seconds 3
if ($Seconds -gt 0) { Start-Sleep -Seconds $Seconds }

# walk the z-order from the top
$h = [Z.W]::GetTopWindow([IntPtr]::Zero); $i = 0; $rows = @()
while ($h -ne [IntPtr]::Zero -and $i -lt 400) {
  if ([Z.W]::IsWindowVisible($h)) {
    $c = New-Object Text.StringBuilder 256; $t = New-Object Text.StringBuilder 256
    [void][Z.W]::GetClassName($h, $c, 256); [void][Z.W]::GetWindowText($h, $t, 256)
    $top = ([Z.W]::GetWindowLong($h, -20) -band 0x8) -ne 0
    if ($c.ToString() -eq 'screenClass' -or $t.ToString() -like '*Overlay*' -or $t.ToString() -like 'PowerPoint*Slide Show*') { $rows += "z=$i class=$c title='$t' topmost=$top" }
  }
  $h = [Z.W]::GetWindow($h, 2); $i++
}
$rows
