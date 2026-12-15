[CmdletBinding()]
param([switch]$Test, [switch]$Versioned)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Push-Location -LiteralPath $PSScriptRoot
try {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    if (!(Test-Path -LiteralPath "$framework\csc.exe")) {
        $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
    }
    foreach ($folder in 'build', 'dist') {
        [void][IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot $folder))
    }
    & .\src\MakeIcon.ps1 -Output (Join-Path $PSScriptRoot 'build\GTNH.ico')
    $common = @(
        '/nologo', '/codepage:65001', '/optimize+', '/warn:4', '/warnaserror+', '/platform:anycpu',
        '/win32icon:build\GTNH.ico', '/win32manifest:src\app.manifest',
        '/resource:src\Main.xaml,Main.xaml', '/resource:build\GTNH.ico,GTNH.ico',
        '/r:System.Runtime.Serialization.dll', '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll', '/r:System.Net.Http.dll'
        "/r:$framework\WPF\WindowsBase.dll", "/r:$framework\WPF\PresentationCore.dll",
        "/r:$framework\WPF\PresentationFramework.dll", '/r:System.Xaml.dll'
    )
    $source = @((Get-ChildItem -LiteralPath src -Filter '*.cs').FullName)
    $app = 'dist\GTNH-Client-Migrator.exe'
    if ($Versioned) {
        $manifest = [xml](Get-Content -Raw -LiteralPath .\src\app.manifest)
        $version = [version]$manifest.assembly.assemblyIdentity.version
        $app = "dist\GTNH-Client-Migrator-$($version.ToString(3)).exe"
    }
    & "$framework\csc.exe" @common /target:winexe "/out:$app" @source
    if ($LASTEXITCODE -ne 0) { throw 'Application build failed.' }
    if ($Test) {
        $tests = @((Get-ChildItem -LiteralPath tests -Filter '*.cs').FullName)
        & "$framework\csc.exe" @common /target:exe /main:GtnhMigrator.Tests /out:build\Tests.exe @source @tests
        if ($LASTEXITCODE -ne 0) { throw 'Test build failed.' }
        & .\build\Tests.exe
        if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
    }
    Get-FileHash -LiteralPath $app -Algorithm SHA256 | Format-List Path, Hash
}
finally { Pop-Location }
