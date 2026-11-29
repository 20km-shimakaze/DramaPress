$ErrorActionPreference = 'Stop'
$projectDir = $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path $compiler)) { throw '.NET Framework 4.8 build tools are required.' }
$distDir = Join-Path $projectDir 'dist\DramaPress'
New-Item -ItemType Directory -Force -Path $distDir | Out-Null
$sources = Get-ChildItem (Join-Path $projectDir 'src') -Filter *.cs | ForEach-Object FullName
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /win32manifest:"$projectDir\app.manifest" /out:"$distDir\DramaPress.exe" $sources
if ($LASTEXITCODE -ne 0) { throw 'Compilation failed.' }
Copy-Item -LiteralPath (Join-Path $projectDir 'README.md') -Destination (Join-Path $distDir 'README.md')
Copy-Item -LiteralPath (Join-Path $projectDir 'app.config') -Destination (Join-Path $distDir 'DramaPress.exe.config')
Write-Output "Built: $distDir\DramaPress.exe"
