param([switch]$Baseline, [string]$MSBuildPath)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
if (-not $MSBuildPath) {
    $buildCommand = Get-Command MSBuild.exe -ErrorAction SilentlyContinue
    if ($buildCommand) { $MSBuildPath = $buildCommand.Source }
    else {
        $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
        if (Test-Path -LiteralPath $vswhere) {
            $MSBuildPath = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
        }
    }
}
if (-not $MSBuildPath) { throw 'MSBuild was not found. Pass -MSBuildPath with the installed MSBuild.exe path.' }
& $MSBuildPath (Join-Path $projectRoot 'RTA.PH.realme.Plugin20261202jack.csproj') /t:Rebuild /p:Configuration=Release /warnaserror /nologo /verbosity:minimal
if ($LASTEXITCODE -ne 0) { throw 'Plugin Release build failed.' }
$testOutput = Join-Path $projectRoot 'obj\SoaRegression'
New-Item -ItemType Directory -Force -Path $testOutput | Out-Null
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$testExe = Join-Path $testOutput 'SoaExpiredReceivablesTests.exe'
& $compiler /nologo /warnaserror /r:System.Data.dll /r:System.Data.DataSetExtensions.dll "/out:$testExe" (Join-Path $PSScriptRoot 'SoaExpiredReceivablesTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Regression test compilation failed.' }
if ($Baseline) { & $testExe $projectRoot --baseline } else { & $testExe $projectRoot }
if ($LASTEXITCODE -ne 0) { throw 'SOA regression tests failed.' }
