# Both candidates side by side: start, stay up, restart, forced end, exit. Needs a signed-in Windows desktop and the Release tests.
param([int]$Seconds=300,[string]$X86)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot\..\..").Path
if(!$X86){$X86=(Get-Content "$root\build\latest-x86.txt" -Encoding UTF8).Trim()}
$tests="$root\tests\bin\Release\net8.0-windows\Tests.exe"
$runs=foreach($program in "$root\tools\SubtitleDisplay-Portable-1.3.0-x64.zip","$X86\SubtitleDisplay.exe"){
    Start-Process -FilePath $tests -ArgumentList 'app',"`"$program`"",$Seconds -NoNewWindow -PassThru
}
$runs | Wait-Process
if($runs | Where-Object ExitCode -ne 0){throw 'Smoke test failed'}
