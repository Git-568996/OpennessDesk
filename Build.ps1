# Default: rebuild everything against the installed V21 SDK and run offline tests.
# -RefreshEngine also publishes the tested engine for -Hosted builds without the SDK.
# Only -Install deploys. It never replaces a different installed executable.
[CmdletBinding()]
param([switch] $Install, [switch] $RefreshEngine, [switch] $Hosted, [switch] $UiTests, [switch] $LoopbackTests)
$ErrorActionPreference = 'Stop'
if ($Hosted -and $RefreshEngine) { throw '-Hosted cannot refresh the engine. Use a local V21 build.' }
if ($Hosted -and $LoopbackTests) { throw '-LoopbackTests requires the local SDK build.' }

$build = Join-Path $PSScriptRoot 'build'
$stage = Join-Path $build 'engine'
$eng = Join-Path $PSScriptRoot 'eng'
$dll = 'OpennessDesk.Engine.dll'
$engine = Join-Path $stage $dll
$published = Join-Path $eng $dll
$manifest = Join-Path $eng 'engine.sha256'
$binary = 'OpennessDesk.exe'
$exe = Join-Path $build $binary
$tests = Join-Path $stage 'OfflineTests.exe'
$engineFiles = 'Paths.cs','Policy.cs','PolicyStore.cs','ProjectXml.cs','Field.cs','DownloadChecks.cs','Softbus.cs','PlcPassword.cs','Portal.cs','Imports.cs','ImportRun.cs','RetirePlan.cs','RetireRun.cs','PlcRetireStore.cs','Snapshot.cs','EngineAssembly.cs'
$engineFiles += 'RetireRelations.cs','RetireTags.cs','WebApi.cs','WebTransport.cs','WebCredential.cs','WebOps.cs'
$engineFiles += 'RetireProjection.cs','RetireTypes.cs','RetireDeclarationXml.cs'
$engineFiles += 'Bridge.cs','DirectDelete.cs','HardwareOps.cs','RuntimeOps.cs','ProgramOps.cs','ProgramXml.cs'
$engineSources = $engineFiles | ForEach-Object { Join-Path $PSScriptRoot $_ }
$appSources = 'Bootstrap','Program','Panel','Appearance','ProjectPanel','NetworkPanel','LogView','Guide','Updates','UpdateSource','Version' |
    ForEach-Object { Join-Path $PSScriptRoot "$_.cs" }
$utf8 = [Text.UTF8Encoding]::new($false, $true)

function Get-EngineSourceHashes {
    # Fixed file list. The manifest cannot choose or omit a source file.
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        foreach ($path in $engineSources) {
            $text = $utf8.GetString([IO.File]::ReadAllBytes($path)).Replace("`r`n", "`n")
            $hash = [BitConverter]::ToString($sha.ComputeHash($utf8.GetBytes($text))).Replace('-', '')
            "$hash  $([IO.Path]::GetFileName($path))"
        }
    } finally { $sha.Dispose() }
}

function Get-EngineManifest([string] $Path) {
    $hash = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
    return "$sourceHashes`n$hash  eng/$dll`n"
}

function Assert-EngineManifest([string] $Path) {
    if (![IO.File]::Exists($manifest) -or ![IO.File]::Exists($Path) -or
        [IO.File]::ReadAllText($manifest, $utf8).Replace("`r`n", "`n") -cne (Get-EngineManifest $Path)) {
        throw 'Missing or stale engine. Run .\Build.ps1 -RefreshEngine with the V21 SDK and commit both eng files.'
    }
}

$sourceHashes = (Get-EngineSourceHashes) -join "`n"
if ($Hosted) { Assert-EngineManifest $published }
if (Test-Path -LiteralPath (Join-Path $build $dll)) {
    throw "Unexpected $dll beside the standalone executable. Use a clean build directory."
}

# VS Build Tools and full Visual Studio editions both ship Roslyn.
$roslyn = 'MSBuild\Current\Bin\Roslyn\csc.exe'
$csc = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\2022\BuildTools\$roslyn"
if (!(Test-Path -LiteralPath $csc)) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (!(Test-Path -LiteralPath $vswhere)) { throw 'Install Visual Studio Build Tools with .NET desktop build tools.' }
    $csc = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find $roslyn | Select-Object -First 1
    if (!$csc) { throw 'Roslyn C# compiler not found.' }
}
[void][IO.Directory]::CreateDirectory($stage)
$flags = @('/nologo','/langversion:7.3','/warnaserror+','/deterministic+','/platform:x64',
    '/optimize+','/codepage:65001',"/pathmap:$PSScriptRoot=/_/",
    '/reference:System.Security.dll','/reference:System.Windows.Forms.dll','/reference:System.Drawing.dll',
    '/reference:System.Xml.Linq.dll','/reference:System.Web.Extensions.dll','/reference:System.Net.Http.dll')

if ($Hosted) {
    [IO.File]::Copy($published, $engine, $true)
    Assert-EngineManifest $engine
    $testFile = Join-Path $PSScriptRoot 'HostedTests.cs'
    $testRefs = @()
} else {
    $api = 'C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48'
    $testRefs = foreach ($name in 'Base','Step7') {
        $ref = Join-Path $api "Siemens.Engineering.$name.dll"
        if (![IO.File]::Exists($ref)) { throw "Install TIA Portal V21 Openness and STEP 7. Missing $ref" }
        "/reference:$ref"
    }
    $sim = Join-Path ([Environment]::GetFolderPath('CommonProgramFilesX86')) 'Siemens\PLCSIMADV\API\8.0\Siemens.Simatic.Simulation.Runtime.Api.x64.dll'
    if (![IO.File]::Exists($sim)) { throw 'Install the S7-PLCSIM Advanced V8.0 x64 API or use -Hosted for a cached engine.' }
    & $csc @flags /target:library "/out:$engine" @testRefs "/reference:$sim" @engineSources
    if ($LASTEXITCODE -ne 0) { throw 'Engine build failed' }
    $testFile = Join-Path $PSScriptRoot 'Tests.cs'
}
$testedManifest = Get-EngineManifest $engine

$art = Join-Path $build 'Artwork.exe'
$icon = Join-Path $build 'Openness.ico'
& $csc @flags /target:exe "/out:$art" (Join-Path $PSScriptRoot 'Artwork.cs')
if ($LASTEXITCODE -ne 0) { throw 'Icon generator build failed' }
& $art $icon
if ($LASTEXITCODE -ne 0) { throw 'Icon generation failed' }

# Only the application embeds the engine. The tests load it in their own directory.
$flags += @('/target:exe',"/win32icon:$icon","/reference:$engine")
& $csc @flags /main:OpennessDesk.Bootstrap "/resource:$engine,$dll" "/out:$exe" @appSources
if ($LASTEXITCODE -ne 0) { throw 'Application build failed' }
$sharedTests = 'BindingTests.cs','DownloadTests.cs','UpdateTests.cs','UpgradeTests.cs','SplitTests.cs','ConfirmationTests.cs','ImportPlanTests.cs','RetireTests.cs' | ForEach-Object { Join-Path $PSScriptRoot $_ }
$sharedTests += Join-Path $PSScriptRoot 'RetireTagTests.cs'
$sharedTests += 'RetireFlowTests.cs','RetireProjectionTests.cs','RetireTypeTests.cs' | ForEach-Object { Join-Path $PSScriptRoot $_ }
$sharedTests += 'RetireDeclarationXmlTests.cs','RetireDeclarationFlowTests.cs' | ForEach-Object { Join-Path $PSScriptRoot $_ }
$sharedTests += 'BridgeTests.cs','DirectDeleteTests.cs' | ForEach-Object { Join-Path $PSScriptRoot $_ }
$sharedTests += 'HardwareOpsTests.cs','RuntimeOpsTests.cs','ProgramOpsTests.cs' | ForEach-Object { Join-Path $PSScriptRoot $_ }
if (!$Hosted) { $sharedTests += 'RetireDeclarationSdkTests.cs','WebTlsTests.cs' | ForEach-Object { Join-Path $PSScriptRoot $_ } }
$sharedTests += 'CleanupTests.cs','WebApiTests.cs','WebCredentialTests.cs','WebOpsTests.cs' | ForEach-Object { Join-Path $PSScriptRoot $_ }
& $csc @flags /main:OpennessDesk.Tests "/out:$tests" @testRefs @appSources $testFile @sharedTests
if ($LASTEXITCODE -ne 0) { throw 'Test build failed' }
$fixtures = Join-Path $build ('tests-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($fixtures)
$priorLoopback = $env:OPENNESSDESK_TEST_LOOPBACK
try {
    $env:OPENNESSDESK_TEST_LOOPBACK = if ($LoopbackTests) { '1' } else { '0' }
    & $tests $fixtures
} finally {
    $env:OPENNESSDESK_TEST_LOOPBACK = $priorLoopback
}
if ($LASTEXITCODE -ne 0) { throw 'Offline tests failed' }

if ($UiTests) {
    # No real CLI, tray activation, Siemens resolver, authorization or project services.
    $uiExe = Join-Path $stage 'DeskUiTests.exe'
    $uiSources = 'UiTests','Panel','Appearance','ProjectPanel','NetworkPanel','LogView','Guide','Updates','UpdateSource','Version' |
        ForEach-Object { Join-Path $PSScriptRoot "$_.cs" }
    & $csc @flags /main:OpennessDesk.UiTests "/out:$uiExe" @uiSources
    if ($LASTEXITCODE -ne 0) { throw 'UI test build failed' }
    $uiFolder = Join-Path $build ('ui-' + [Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($uiFolder)
    & $uiExe $uiFolder
    if ($LASTEXITCODE -ne 0) { throw 'Isolated UI tests failed' }
}

if (((Get-EngineSourceHashes) -join "`n") -cne $sourceHashes -or (Get-EngineManifest $engine) -cne $testedManifest) {
    throw 'Engine or sources changed during the build. Rebuild before publishing.'
}
if ($Hosted) { Assert-EngineManifest $engine }
if ($RefreshEngine) {
    [void][IO.Directory]::CreateDirectory($eng)
    [IO.File]::Copy($engine, $published, $true)
    [IO.File]::WriteAllText($manifest, $testedManifest, $utf8)
    Assert-EngineManifest $published
    Write-Output "Refreshed $published and $manifest"
}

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
