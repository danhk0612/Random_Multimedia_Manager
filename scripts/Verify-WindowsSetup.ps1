#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Installer,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [switch]$Online,
    [string]$Cache
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path $PSScriptRoot -Parent
Push-Location -LiteralPath $root
try {
    if ($Online -and $Cache) { throw 'Choose online or cached verification.' }
    $binary = Get-Item -LiteralPath $Installer
    if (Test-Path -LiteralPath $OutputDirectory) { throw 'Use a new verification directory.' }
    $out = [IO.Directory]::CreateDirectory($OutputDirectory).FullName
    $copy = Join-Path $out $binary.Name
    Copy-Item -LiteralPath $binary.FullName -Destination $copy
    if ((Get-FileHash -LiteralPath $copy).Hash -ne (Get-FileHash -LiteralPath $binary.FullName).Hash) { throw 'Installer copy mismatch.' }
    $sdk = (Get-Content global.json -Raw | ConvertFrom-Json).sdk.version
    if ((dotnet --version).Trim() -ne $sdk) { throw "SDK $sdk required." }
    $line = dotnet --list-sdks | Where-Object { $_.StartsWith("$sdk [") } | Select-Object -First 1
    if ($line -notmatch '\[(.+)\]$') { throw 'Cannot locate the SDK compiler.' }
    $compiler = Join-Path $Matches[1] "$sdk/Roslyn/bincore/csc.dll"
    $framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
    $runner = Join-Path $out 'SetupVerification.exe'
    $options = @('-noconfig', '-nostdlib+', '-platform:x64', '-optimize+', '-target:exe', '-langversion:latest',
        '-codepage:65001', '-nologo', '-warnaserror+', "-out:$runner", "-reference:$copy",
        '-win32manifest:src/RandomMultimediaManager.Setup/app.manifest')
    foreach ($reference in 'mscorlib','System','System.Core','System.IO.Compression','System.Windows.Forms') {
        $options += "-reference:$framework/$reference.dll"
    }
    dotnet $compiler @options tests/RandomMultimediaManager.Setup.Tests/SetupVerification.cs
    if ($LASTEXITCODE) { throw 'Test runner compile failed.' }
    $parameters = @(Join-Path $out 'test')
    if ($Online) { $parameters += '--online' }
    elseif ($Cache) { $parameters += (Resolve-Path -LiteralPath $Cache).Path }
    & $runner @parameters
    if ($LASTEXITCODE) { throw "Setup tests failed ($LASTEXITCODE)." }
}
finally { Pop-Location }
