param([switch]$UiOnly)
$ErrorActionPreference = 'Stop'
$projectDir = Split-Path $PSScriptRoot -Parent
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$testDir = Join-Path $projectDir 'test-output'
New-Item -ItemType Directory -Force -Path $testDir | Out-Null
& $compiler /nologo /target:exe /platform:x64 /optimize+ /codepage:65001 /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /out:"$testDir\TestRunner.exe" "$projectDir\src\Engine.cs" "$projectDir\src\MainForm.cs" "$PSScriptRoot\TestRunner.cs"
if ($LASTEXITCODE -ne 0) { throw 'Test compilation failed.' }
if ($UiOnly) { & "$testDir\TestRunner.exe" $testDir --ui-only }
else { & "$testDir\TestRunner.exe" $testDir }
if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
