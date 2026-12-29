# Offline tests for a StudioCheck build. Writes to a fresh directory, without opening the real profile.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Bin,
    [Parameter(Mandatory)][string]$Output,
    [switch]$KeepFrames
)
$ErrorActionPreference = 'Stop'
$app = Join-Path (Resolve-Path -LiteralPath $Bin).Path 'ScreenEditor.dll'
$checker = Join-Path $PSScriptRoot '../screen-editor/qa/SceneStudio/CheckMotion.cjs'
$null = Get-Item -LiteralPath $app,$checker
$null = Get-Command node,dotnet
if (Test-Path -LiteralPath $Output) { throw 'Choose a new output directory' }
$dir = (New-Item -ItemType Directory -Path $Output).FullName

function Read-SceneEnvironment([string]$Path, [string[]]$Signals) {
    $json = dotnet $app --studio --evaluate-world $Path @Signals
    if ($LASTEXITCODE) { throw "Cannot evaluate $Path" }
    return ($json | ConvertFrom-Json).values
}

$targets = [ordered]@{
    Fjord   = @{cpu=@('waves','fillPower'); ram=@('fall')}
    Eclipse = @{cpu=@('power','rimPower'); ram=@('fall'); gpu=@('fillPower')}
    Rain    = @{cpu=@('power','fall','waves'); gpu=@('fillPower')}
}
foreach ($name in $targets.Keys) {
    $scene = Join-Path $Bin "$name.screenscene"
    $base = Read-SceneEnvironment $scene @()
    foreach ($signal in $targets[$name].Keys) {
        $low = Read-SceneEnvironment $scene @("$signal.load=0")
        $high = Read-SceneEnvironment $scene @("$signal.load=100")
        foreach ($key in $targets[$name][$signal]) {
            if ($null -eq $low.$key -or $null -eq $high.$key -or $high.$key -le $low.$key) {
                throw "$name $signal did not raise $key"
            }
        }
        foreach ($other in $targets[$name].Keys) {
            if ($other -eq $signal) { continue }
            foreach ($key in $targets[$name][$other]) {
                if ($base.$key -ne $low.$key -or $base.$key -ne $high.$key) {
                    throw "$name $signal unexpectedly changed $key"
                }
            }
        }
    }
    $raw = Join-Path $dir "$name.rgba"
    dotnet $app --frames $scene $raw | Out-File (Join-Path $dir "$name.log") -Encoding utf8
    if ($LASTEXITCODE) { throw "Failed to render $name" }
    $stats = node $checker $raw $name --verify
    if ($LASTEXITCODE) { throw "Invalid frames for $name" }
    $stats | Set-Content -LiteralPath (Join-Path $dir "$name.json") -Encoding ascii
    Write-Output "$name $stats"
    if (!$KeepFrames) { Remove-Item -LiteralPath $raw }
}
