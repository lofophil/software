# Clicks the edit-position toggle in the Subtitle Display settings window (our own app) via UI Automation.
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$AE = [System.Windows.Automation.AutomationElement]
$wins = $AE::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)
$win = $null
foreach ($w in $wins) { if ($w.Current.Name -like "*Subtitle Display*") { $win = $w } }
if (-not $win) { "settings window not found"; exit 1 }
$btn = $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
    (New-Object System.Windows.Automation.PropertyCondition($AE::AutomationIdProperty, "EditToggle")))
if (-not $btn) { "toggle not found"; exit 1 }
$btn.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
"toggled"
