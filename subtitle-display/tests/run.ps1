$ErrorActionPreference='Stop'
Push-Location "$PSScriptRoot\.."
try {
    . .\environment.ps1
    dotnet test SubtitleDisplay.sln -c Release --nologo
    if($LASTEXITCODE -ne 0){throw 'Checks failed'}
} finally {Pop-Location}
