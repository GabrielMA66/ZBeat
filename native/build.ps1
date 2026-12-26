$ErrorActionPreference = 'Stop'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$install = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $install) { throw 'Visual C++ build tools are required.' }
$msvc = Get-ChildItem -LiteralPath (Join-Path $install 'VC\Tools\MSVC') -Directory | Sort-Object Name -Descending | Select-Object -First 1
$sdk = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10'
$version = Get-ChildItem -LiteralPath (Join-Path $sdk 'Include') -Directory | Sort-Object Name -Descending | Select-Object -First 1
$build = Join-Path $PSScriptRoot 'build'
New-Item -ItemType Directory -Path $build -Force | Out-Null
$includeDirs = @((Join-Path $msvc.FullName 'include'))
foreach ($component in @('ucrt','shared','um','winrt','cppwinrt')) { $includeDirs += Join-Path $version.FullName $component }
$argsForCompiler = @('/nologo','/std:c++20','/EHsc','/O2','/MT','/LD','/W4','/DUNICODE','/D_UNICODE','/utf-8')
foreach ($dir in $includeDirs) { $argsForCompiler += '/I' + $dir }
$argsForCompiler += @('Capture.cpp', ('/Fo' + (Join-Path $build 'Capture.obj')), '/link', ('/OUT:' + (Join-Path $build 'WuwaCapture.dll')), ('/IMPLIB:' + (Join-Path $build 'WuwaCapture.lib')))
$argsForCompiler += '/LIBPATH:' + (Join-Path $msvc.FullName 'lib\x64')
foreach ($component in @('um','ucrt')) { $argsForCompiler += '/LIBPATH:' + (Join-Path $sdk ('Lib\' + $version.Name + '\' + $component + '\x64')) }
$argsForCompiler += @('windowsapp.lib','d3d11.lib','dxgi.lib','dwmapi.lib','user32.lib','ole32.lib','runtimeobject.lib')
Push-Location -LiteralPath $PSScriptRoot
try {
    & (Join-Path $msvc.FullName 'bin\Hostx64\x64\cl.exe') @argsForCompiler
    if ($LASTEXITCODE -ne 0) { throw "Native build failed: $LASTEXITCODE" }
} finally {
    Pop-Location
}
