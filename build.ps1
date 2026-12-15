[CmdletBinding()]
# -Versioned is retained for existing build commands. Both filenames are always verified.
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
    $manifest = [xml](Get-Content -Raw -LiteralPath .\src\app.manifest)
    $version = [version]$manifest.assembly.assemblyIdentity.version
    $app = Join-Path $PSScriptRoot 'build\GTNH-Client-Migrator.exe'
    & "$framework\csc.exe" @common /target:winexe "/out:$app" @source
    if ($LASTEXITCODE -ne 0) { throw 'Application build failed.' }
    $digest = (Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash
    function Assert-MigratorBinary([string]$Path) {
        if ([Reflection.AssemblyName]::GetAssemblyName($Path).Version -ne $version -or
            [version][Diagnostics.FileVersionInfo]::GetVersionInfo($Path).FileVersion -ne $version -or
            (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $digest) {
            throw "Manifest version, assembly version, file version or SHA-256 mismatch: $Path"
        }
    }
    Assert-MigratorBinary $app
    if ($Test) {
        $tests = @((Get-ChildItem -LiteralPath tests -Filter '*.cs').FullName)
        & "$framework\csc.exe" @common /target:exe /main:GtnhMigrator.Tests /out:build\Tests.exe @source @tests
        if ($LASTEXITCODE -ne 0) { throw 'Test build failed.' }
        & .\build\Tests.exe
        if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
    }
    $outputs = @(
        (Join-Path $PSScriptRoot 'dist\GTNH-Client-Migrator.exe')
        (Join-Path $PSScriptRoot "dist\GTNH-Client-Migrator-$($version.ToString(3)).exe")
    )
    # Check both destinations before updating either, including in-use portable copies.
    foreach ($path in $outputs) {
        if (Test-Path -LiteralPath $path) {
            try { [IO.File]::Open($path, 'Open', 'ReadWrite', 'None').Dispose() }
            catch { throw "Close the running application and check write access to $path. No release files were updated." }
        }
    }
    foreach ($path in $outputs) {
        [IO.File]::Copy($app, $path, $true)
        Assert-MigratorBinary $path
    }
    Write-Output "Verified both portable EXEs: $version"
    Get-FileHash -LiteralPath $outputs -Algorithm SHA256 | Format-List Path, Hash
}
finally { Pop-Location }
