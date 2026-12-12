param(
    [Parameter(Mandatory = $true)][string]$Package,
    [Parameter(Mandatory = $true)][string]$Tessdata,
    [string]$Output = (Join-Path $PSScriptRoot 'dist')
)

$ErrorActionPreference = 'Stop'
$packageRoot = (Resolve-Path -LiteralPath $Package).Path
$modelRoot = (Resolve-Path -LiteralPath $Tessdata).Path
$destination = (New-Item -ItemType Directory -Force -Path $Output).FullName
New-Item -ItemType Directory -Force -Path "$destination\x64", "$destination\tessdata" | Out-Null
Copy-Item -LiteralPath "$packageRoot\lib\net48\Tesseract.dll" -Destination $destination
Copy-Item -LiteralPath "$packageRoot\x64\leptonica-1.82.0.dll", "$packageRoot\x64\tesseract50.dll" -Destination "$destination\x64"
Copy-Item -LiteralPath "$modelRoot\eng.traineddata", "$modelRoot\vie.traineddata" -Destination "$destination\tessdata"

$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$shared = @(
    '/nologo', '/platform:x64', '/optimize+',
    "/reference:$destination\Tesseract.dll", '/reference:System.Drawing.dll',
    '/reference:System.Web.Extensions.dll', '/reference:System.Net.Http.dll',
    '/resource:TftOverlay.html,TftOverlay.html',
    'TftScreenshot.cs', 'TftLiveCapture.cs', 'TftSnapshotPublisher.cs', 'TftOverlayServer.cs'
)
Push-Location $PSScriptRoot
try {
    & $compiler /main:TftScreenshot "/out:$destination\TftScreenshot.exe" @shared
    if ($LASTEXITCODE -ne 0) { throw 'Command-line build failed.' }
    & $compiler /main:TftGui /target:winexe /reference:System.Windows.Forms.dll "/out:$destination\TftOverlay.exe" @shared TftGui.cs
    if ($LASTEXITCODE -ne 0) { throw 'Desktop build failed.' }
}
finally { Pop-Location }
Get-Item -LiteralPath "$destination\TftOverlay.exe", "$destination\TftScreenshot.exe"
