# Dump the UI Automation tree of the Sunflower tab in Chrome/Edge (read-only).
param([int]$MaxDepth = 40, [string]$Out = "$PSScriptRoot\uia_dump.txt")
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$AE = [System.Windows.Automation.AutomationElement]
$root = $AE::RootElement
$cond = New-Object System.Windows.Automation.PropertyCondition($AE::ClassNameProperty, "Chrome_WidgetWin_1")
$wins = $root.FindAll([System.Windows.Automation.TreeScope]::Children, $cond)
$sb = New-Object System.Text.StringBuilder
$walker = [System.Windows.Automation.TreeWalker]::RawViewWalker
function Dump($el, $depth) {
    if ($depth -gt $MaxDepth) { return }
    $c = $el.Current
    $val = ""
    try { $vp = $el.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern); $val = $vp.Current.Value } catch {}
    $r = $c.BoundingRectangle; if ($r.IsEmpty -or [double]::IsInfinity($r.X)) { $r = New-Object System.Windows.Rect(0,0,0,0) }
    [void]$sb.AppendLine(("  " * $depth) + "[" + $c.ControlType.ProgrammaticName.Replace("ControlType.","") + "] name='" + $c.Name + "' class='" + $c.ClassName + "' aid='" + $c.AutomationId + "' val='" + $val + "' rect=" + [int]$r.X + "," + [int]$r.Y + "," + [int]$r.Width + "x" + [int]$r.Height + " off=" + $c.IsOffscreen)
    $ch = $walker.GetFirstChild($el)
    while ($ch -ne $null) { Dump $ch ($depth + 1); $ch = $walker.GetNextSibling($ch) }
}
foreach ($w in $wins) {
    $name = $w.Current.Name
    $procId = $w.Current.ProcessId
    $pn = (Get-Process -Id $procId).ProcessName
    [void]$sb.AppendLine("=== WINDOW '$name' proc=$pn")
    if ($name -like "*Sunflower*" -and $pn -eq $env:DUMP_PROC) { Dump $w 0 }
}
$sb.ToString() | Out-File -Encoding utf8 $Out
"written $Out"
