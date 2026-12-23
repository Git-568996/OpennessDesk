# Run from the repository. Only -Install deploys, and it never replaces a different installed executable.
[CmdletBinding()]
param([switch] $Install)
$ErrorActionPreference = 'Stop'
$build = Join-Path $PSScriptRoot 'build'
$api = 'C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48'
$csc = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe'
if (!(Test-Path -LiteralPath $csc)) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (!(Test-Path -LiteralPath $vswhere)) { throw 'Install Visual Studio Build Tools with .NET desktop build tools.' }
    $csc = & $vswhere -latest -products '*' -find 'MSBuild\**\Roslyn\csc.exe' | Select-Object -First 1
    if (!$csc) { throw 'Roslyn C# compiler not found.' }
}
if (!(Test-Path -LiteralPath "$api\Siemens.Engineering.Step7.dll")) { throw "Install TIA Portal V21 Openness. SDK missing in $api" }
$binary = 'OpennessDesk.exe'
$exe = Join-Path $build $binary
$tests = Join-Path $build 'OfflineTests.exe'
$flags = @('/nologo','/langversion:7.3','/warnaserror+','/deterministic+','/target:exe','/platform:x64',
    '/optimize+','/codepage:65001','/reference:System.Security.dll','/reference:System.Windows.Forms.dll',
    '/reference:System.Drawing.dll','/reference:System.Xml.Linq.dll',
    "/reference:$api\Siemens.Engineering.Base.dll","/reference:$api\Siemens.Engineering.Step7.dll")
$source = 'Program','Panel','Policy','Portal','Snapshot','Imports','Field','Guide' |
    ForEach-Object { Join-Path $PSScriptRoot "$_.cs" }
[void][IO.Directory]::CreateDirectory($build)
$art = Join-Path $build 'Artwork.exe'
$icon = Join-Path $build 'Openness.ico'
& $csc /nologo /warnaserror+ /deterministic+ /platform:x64 /reference:System.Drawing.dll "/out:$art" (Join-Path $PSScriptRoot 'Artwork.cs')
if ($LASTEXITCODE -ne 0) { throw 'Icon generator build failed' }
& $art $icon
if ($LASTEXITCODE -ne 0) { throw 'Icon generation failed' }
$flags += "/win32icon:$icon"
& $csc @flags "/out:$exe" @source
if ($LASTEXITCODE -ne 0) { throw 'Application build failed' }
& $csc @flags "/out:$tests" /main:OpennessDesk.Tests @source (Join-Path $PSScriptRoot 'Tests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Test build failed' }
$fixtures = Join-Path $build ('tests-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($fixtures)
& $tests $fixtures
if ($LASTEXITCODE -ne 0) { throw 'Offline tests failed' }
$hash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
Write-Output "SHA256 $hash"
if ($Install) {
    $dest = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'OpennessDesk'
    $target = Join-Path $dest $binary
    [void][IO.Directory]::CreateDirectory($dest)
    if (Test-Path -LiteralPath $target) {
        if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $hash) {
            throw "Different release exists. Installation cancelled to preserve approval: $target"
        }
        Write-Output "Unchanged, timestamp preserved: $target"
    } else {
        [IO.File]::Copy($exe, $target, $false)
        if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $hash) { throw 'Hash mismatch' }
        Write-Output "Installed: $target"
    }
}
