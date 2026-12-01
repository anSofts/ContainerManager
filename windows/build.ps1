<#
.SYNOPSIS
    Compila ContainerManager per Windows in build\ContainerManager.exe.
.PARAMETER Test
    Esegue prima i test unitari.
.PARAMETER SelfContained
    Include il runtime .NET nell'eseguibile (nessun prerequisito sul PC di destinazione).
.PARAMETER Runtime
    win-x64 (predefinito) o win-arm64.
#>
param(
    [switch]$Test,
    [switch]$SelfContained,
    [ValidateSet('win-x64', 'win-arm64')][string]$Runtime = 'win-x64'
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

if ($Test) {
    dotnet test ..\core\tests\ManagerCore.Tests -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Test non superati.' }
}

$output = Join-Path $PSScriptRoot 'build'
if (Test-Path $output) { Remove-Item -Recurse -Force $output }
$arguments = @(
    'publish', 'src\ContainerManager\ContainerManager.csproj',
    '-c', 'Release', '-r', $Runtime, '-o', $output,
    "--self-contained=$($SelfContained.IsPresent.ToString().ToLowerInvariant())",
    '-p:PublishSingleFile=true', '-p:DebugType=none'
)
if ($SelfContained) { $arguments += '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=true' }
dotnet @arguments
if ($LASTEXITCODE -ne 0) { throw 'Compilazione non riuscita.' }
Write-Host "Creato $(Join-Path $output 'ContainerManager.exe')"
