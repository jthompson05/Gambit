<#
  Quick dev loop: closes Gambit, rebuilds the Debug version (incremental, a few seconds),
  and starts it again. Nothing is packaged.

    .\dev.ps1                      build and run
    .\dev.ps1 -NoRun               build only
    .\dev.ps1 --page puzzles       pass options through to Gambit (see README)

  In a Debug build, edits to Web\chesscom.css apply to the open page as soon as you save,
  with no rebuild.
#>
param(
    [switch]$NoRun,
    [Parameter(ValueFromRemainingArguments = $true)][string[]]$AppArgs
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'Gambit.csproj'

# Close any running copy (debug or published): Gambit only allows one instance.
Get-Process Gambit -ErrorAction SilentlyContinue | ForEach-Object {
    $null = $_.CloseMainWindow()
    if (-not $_.WaitForExit(3000)) { $_.Kill() }
}

$sw = [Diagnostics.Stopwatch]::StartNew()
dotnet build $project -c Debug -p:Platform=x64 -nologo -v:q -clp:ErrorsOnly
if ($LASTEXITCODE -ne 0) { Write-Host "Build failed." -ForegroundColor Red; exit $LASTEXITCODE }
Write-Host ("Built in {0:N1} s" -f $sw.Elapsed.TotalSeconds) -ForegroundColor Green

if ($NoRun) { return }

$outDir = (dotnet msbuild $project -nologo -getProperty:OutDir -p:Configuration=Debug -p:Platform=x64).Trim()
if (-not [IO.Path]::IsPathRooted($outDir)) { $outDir = Join-Path $PSScriptRoot $outDir }
$exe = Join-Path $outDir 'Gambit.exe'
if ($AppArgs) { Start-Process $exe -ArgumentList $AppArgs } else { Start-Process $exe }
