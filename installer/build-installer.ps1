param(
    [string]$Configuration = 'Release',
    [string]$OutputDirectory = ''
)

$ErrorActionPreference = 'Stop'

$installerRoot = $PSScriptRoot
$repositoryRoot = Split-Path -Parent $installerRoot
$publishDirectory = Join-Path $installerRoot 'publish'
$wixProject = Join-Path $installerRoot 'RemoteSqlite.Installer\RemoteSqlite.Installer.wixproj'
$generatedWxs = Join-Path $installerRoot 'RemoteSqlite.Installer\Components.g.wxs'

function Find-Heat {
    $candidates = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Microsoft WiX Toolset v3.14\bin\heat.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'WiX Toolset v3.14\bin\heat.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'WiX Toolset v3.11\bin\heat.exe'),
        (Join-Path $env:ProgramFiles 'Microsoft WiX Toolset v3.14\bin\heat.exe')
    )

    foreach ($candidate in $candidates) {
        if ($candidate -and (Test-Path $candidate)) {
            return $candidate
        }
    }

    $found = Get-Command heat.exe -ErrorAction SilentlyContinue
    if ($found) {
        return $found.Source
    }

    throw 'heat.exe not found. Install WiX Toolset v3 or pass its path.'
}

function Find-MSBuild {
    $found = Get-Command msbuild.exe -ErrorAction SilentlyContinue
    if ($found) {
        return $found.Source
    }

    $vsWhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path $vsWhere) {
        $path = & $vsWhere -latest -requires Microsoft.Component.MSBuild -find MSBuild\**\Bin\MSBuild.exe | Select-Object -First 1
        if ($path) {
            return $path
        }
    }

    throw 'msbuild.exe not found. Install Visual Studio Build Tools or pass its path.'
}

Write-Host 'Publishing server...'
dotnet publish (Join-Path $repositoryRoot 'src\RemoteSqlite.Server\RemoteSqlite.Server.csproj') `
    -c $Configuration -o $publishDirectory
if ($LASTEXITCODE -ne 0) {
    throw "Server publish failed with exit code $LASTEXITCODE"
}

Write-Host 'Publishing installer actions...'
dotnet publish (Join-Path $repositoryRoot 'installer\RemoteSqlite.Installer.Actions\RemoteSqlite.Installer.Actions.csproj') `
    -c $Configuration -o $publishDirectory
if ($LASTEXITCODE -ne 0) {
    throw "Installer actions publish failed with exit code $LASTEXITCODE"
}

if (Test-Path $generatedWxs) {
    Remove-Item $generatedWxs -Force
}

$heat = Find-Heat
Write-Host "Harvesting files with $heat"
$transform = Join-Path $installerRoot 'RemoteSqlite.Installer\exclude-server-exe.xsl'
& $heat dir $publishDirectory -ag -srd -cg ServerFiles -dr INSTALLFOLDER `
    -var var.PublishDir -t $transform -out $generatedWxs
if ($LASTEXITCODE -ne 0) {
    throw "heat.exe failed with exit code $LASTEXITCODE"
}

$msbuild = Find-MSBuild
Write-Host "Building MSI with $msbuild"
& $msbuild $wixProject "/p:Configuration=$Configuration" '/p:Platform=x86'
if ($LASTEXITCODE -ne 0) {
    throw "MSBuild failed with exit code $LASTEXITCODE"
}

$msi = Join-Path $installerRoot 'RemoteSqlite.Installer\bin\Release\RemoteSqliteServerSetup.msi'
if (-not (Test-Path $msi)) {
    throw "MSI was not produced at $msi"
}

if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $installerRoot 'artifacts'
}

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$destination = Join-Path $OutputDirectory 'RemoteSqliteServerSetup.msi'
Copy-Item $msi $destination -Force
Write-Host "MSI ready: $destination"
