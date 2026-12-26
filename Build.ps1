$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
& .\native\build.ps1
Copy-Item -LiteralPath .\native\build\WuwaCapture.dll -Destination $PSScriptRoot -Force
dotnet publish .\ZBeat.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o .\release
if ($LASTEXITCODE -ne 0) {throw 'Build failed'}
Copy-Item -LiteralPath .\使用说明.md -Destination .\release -Force
$test=Start-Process -FilePath '.\release\ZBeat.exe' -ArgumentList '--test --report .\release\checks.txt' -WindowStyle Hidden -PassThru -Wait
Get-Content .\release\checks.txt
if ($test.ExitCode -ne 0) {throw 'Tests failed'}