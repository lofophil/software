# Build script for Subtitle Display (字幕显示器)
#   .\build.ps1            -> debug build (for testing)
#   .\build.ps1 -Release   -> self-contained publish + Inno Setup installer into .\tools (64-bit)
#   .\build.ps1 -Release -Arch x86   -> 32-bit program + installer (…-x86.exe)
param([switch]$Release, [ValidateSet('x64', 'x86')][string]$Arch = 'x64')

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\environment.ps1"
Push-Location -LiteralPath $root
try {
$proj = Join-Path $root 'src\SubtitleDisplay\SubtitleDisplay.csproj'

if (-not $Release) {
    dotnet build SubtitleDisplay.sln -c Debug --nologo -v minimal
    if ($LASTEXITCODE -ne 0) { throw "build failed" }
    return
}

$rid="win-$Arch"
$publishDir = Join-Path $root ("build\candidate-"+$Arch+"-"+[Guid]::NewGuid().ToString('N').Substring(0,8))
dotnet publish $proj -c Release -r $rid --self-contained true -o $publishDir --nologo -v minimal `
    -p:PublishReadyToRun=false -p:DebugType=none -p:RestoreLockedMode=true
if ($LASTEXITCODE -ne 0) { throw "publish failed" }
Copy-Item -LiteralPath "$root\THIRD_PARTY_NOTICES.md" -Destination $publishDir
$licenses=New-Item -ItemType Directory -Path "$publishDir\Licenses"
foreach($spec in @("interop.uiautomationclient\10.19041.0","microsoft.web.webview2\1.0.4370.26","microsoft.netcore.app.runtime.$rid\8.0.20","microsoft.aspnetcore.app.runtime.$rid\8.0.20","microsoft.windowsdesktop.app.runtime.$rid\8.0.20")){
    Get-ChildItem -LiteralPath "$env:NUGET_PACKAGES\$spec" -File | Where-Object Name -Match 'LICENSE|NOTICE' | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $licenses.FullName ($spec.Split('\')[0]+'-'+$_.Name))
    }
}
if(-not (Test-Path "$publishDir\Microsoft.AspNetCore.Server.Kestrel.dll")){throw "Kestrel missing"}
$iscc = Join-Path $root 'buildtools\InnoSetup\ISCC.exe'
& $iscc /Q "/DArch=$Arch" "/DPublishDir=$publishDir" (Join-Path $root 'installer\SubtitleDisplay.iss')
if ($LASTEXITCODE -ne 0) { throw "installer build failed" }
if($Arch -eq 'x64'){
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip=Join-Path $root 'tools\SubtitleDisplay-Portable-1.3.1-x64.zip'
    $tmpZip=$publishDir+'.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($publishDir,$tmpZip)
    Copy-Item -LiteralPath $tmpZip -Destination $zip -Force
}
$publishDir | Set-Content -LiteralPath "$root\build\latest-$Arch.txt" -Encoding UTF8
$files=Get-ChildItem "$root\tools" -File | Where-Object Name -Match '1\.3\.1.*\.(zip|exe)$' | Sort-Object Name
$files | ForEach-Object { (Get-FileHash -LiteralPath $_.FullName).Hash+'  '+$_.Name } | Set-Content -LiteralPath "$root\tools\SHA256SUMS" -Encoding ascii
$files | Select-Object Name,Length
} finally { Pop-Location }
