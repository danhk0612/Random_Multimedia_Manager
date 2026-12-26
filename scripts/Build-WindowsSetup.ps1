#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$OutputDirectory = 'artifacts/setup',
    [switch]$Development
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not $IsWindows) { throw 'Windows x64 with .NET Framework 4.8 is required.' }
$root = Split-Path $PSScriptRoot -Parent
$setup = 'src/RandomMultimediaManager.Setup'
$release = 'src/RandomMultimediaManager.App/Updates/ProductRelease.cs'
Push-Location -LiteralPath $root
try {
    $sha = (git rev-parse HEAD).Trim()
    if ($sha -cnotmatch '^[a-f0-9]{40}$') { throw 'The release requires an exact source revision.' }
    $pending = git status --porcelain
    if ($LASTEXITCODE -or ($pending -and -not $Development)) {
        throw 'Build the public installer from a clean checkout.'
    }
    $sdk = (Get-Content global.json -Raw | ConvertFrom-Json).sdk.version
    if ((dotnet --version).Trim() -ne $sdk) { throw "SDK $sdk required." }
    $line = dotnet --list-sdks | Where-Object { $_.StartsWith("$sdk [") } | Select-Object -First 1
    if ($line -notmatch '\[(.+)\]$') { throw 'Cannot locate the SDK compiler.' }
    $compiler = Join-Path $Matches[1] "$sdk/Roslyn/bincore/csc.dll"
    $framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
    $source = Get-Content $release -Raw
    if ($source -cnotmatch 'const string Installer = "([A-Za-z0-9.-]+\.exe)"') { throw 'Missing installer name.' }
    $name = $Matches[1]
    if ($source -cnotmatch 'const string Tag = "(v[0-9]+\.[0-9]+\.[0-9]+(?:-preview\.[0-9]+)?)"') { throw 'Missing release tag.' }
    $tag = $Matches[1]
    if ($Development) { $name = 'SetupDevelopment.exe' }
    $out = [IO.Directory]::CreateDirectory($OutputDirectory).FullName
    $exe = Join-Path $out $name
    if (Test-Path -LiteralPath $exe) { throw "Output already exists: $exe" }
    $temp = [IO.Directory]::CreateDirectory((Join-Path $out ([Guid]::NewGuid().ToString('N')))).FullName
    $archive = Join-Path $temp 'Source.zip'
    $revision = Join-Path $temp 'Commit.txt'
    $packages = Join-Path $temp 'Packages.txt'
    try {
        [IO.File]::WriteAllText($revision, $sha)
        [IO.File]::WriteAllText($packages, ([IO.File]::ReadAllText("$setup/Packages.txt") -replace "\r\n", "`n"))
        [string[]]$inputs = @('LICENSE', 'global.json', 'NuGet.Config', 'packaging/USER_GUIDE.md')
        $listOptions = @('--cached')
        if ($Development) { $listOptions += @('--others', '--exclude-standard') }
        $files = git ls-files @listOptions -- src
        if ($LASTEXITCODE) { throw 'Cannot enumerate app sources.' }
        $inputs += @($files | Where-Object {
            $_ -cmatch '^src/RandomMultimediaManager\.(App|Core|Player)/(.+\.(cs|xaml|sql|csproj)|packages\.lock\.json)$' -and
            $_ -notmatch '/(bin|obj)/'
        })
        [Array]::Sort($inputs, [StringComparer]::Ordinal)
        $zip = [IO.Compression.ZipFile]::Open($archive, [IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($item in $inputs) {
                $entry = $zip.CreateEntry($item, [IO.Compression.CompressionLevel]::NoCompression)
                $entry.LastWriteTime = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
                $entry.ExternalAttributes = 0
                $bytes = [Text.Encoding]::UTF8.GetBytes(([IO.File]::ReadAllText($item) -replace "\r\n", "`n"))
                $stream = $entry.Open()
                try { $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
            }
        }
        finally { $zip.Dispose() }
        $options = @('-noconfig', '-nostdlib+', '-platform:x64', '-optimize+', '-deterministic+', '-warnaserror+',
            '-langversion:latest', '-codepage:65001', '-nologo', "-out:$exe", "-win32manifest:$setup/app.manifest",
            "-pathmap:$root=/_", "-resource:$archive,Source.zip", "-resource:$revision,Commit.txt",
            "-resource:$packages,Packages.txt", '-resource:LICENSE,LICENSE')
        foreach ($reference in 'mscorlib','System','System.Core','System.IO.Compression','System.IO.Compression.FileSystem','System.Drawing','System.Windows.Forms') {
            $options += "-reference:$framework/$reference.dll"
        }
        $options += '-target:winexe'
        $options += $release
        $options += @($files | Where-Object { $_ -cmatch '^src/RandomMultimediaManager\.Setup/[^/]+\.cs$' })
        dotnet $compiler @options
        if ($LASTEXITCODE) { throw 'Setup compile failed.' }
        $digest = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
        Write-Output "Built $name ($tag, $sha) with $($inputs.Count) text inputs. SHA256 $digest"
    }
    finally {
        foreach ($part in $archive, $revision, $packages) {
            if (Test-Path -LiteralPath $part -PathType Leaf) { Remove-Item -LiteralPath $part }
        }
        [IO.Directory]::Delete($temp)
    }
}
finally { Pop-Location }
