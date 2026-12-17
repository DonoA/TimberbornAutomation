<#
.SYNOPSIS
  Runs a TimberbornAutomation scenario: launches one Timberborn instance per
  scenario "instances" entry (no user input), waits for them to finish, and
  checks their result files against the scenario's "expect".

.EXAMPLE
  ./tools/Run-Scenario.ps1 -Scenario examples/smoke.json

.EXAMPLE
  # From a mod's repo: build the mod and this one first, keep results there.
  ./Run-Scenario.ps1 -Scenario tests/coop.json -Build mymod.csproj, ../TimberbornAutomation/TimberbornAutomation/TimberbornAutomation.csproj -ResultsDir ./automation-results

.NOTES
  Exit codes: 0 = pass, 1 = fail, 2 = setup problem.
  Results go to <ResultsDir>\<timestamp>\ (one log and result-<role>.json per
  instance, summary.txt).

  Instances are launched directly (not through Steam) with a temporary
  steam_appid.txt in the game folder, which lets several copies run at once.
  They still connect to Steam and load Workshop mods.
  The mod manager screen is passed by clicking each game window and pressing
  Enter (real injected input), so the mouse briefly jumps while each instance
  starts; avoid typing until "Running..." is printed.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Scenario,
    [string] $ResultsDir = (Join-Path (Get-Location) 'automation-results'),
    # Projects to build (dotnet build -c Release) before running.
    [string[]] $Build = @(),
    [int] $TimeoutSec,
    [switch] $AllowErrors,
    # Logged errors matching these regexes don't fail the run (adds to the scenario's "ignoreErrors").
    [string[]] $IgnoreErrors = @(),
    [string] $GameDir = 'C:\Program Files (x86)\Steam\steamapps\common\Timberborn',
    [string] $WorkshopDir = 'C:\Program Files (x86)\Steam\steamapps\workshop\content\1062090'
)

$ErrorActionPreference = 'Stop'
$docs = [Environment]::GetFolderPath('MyDocuments')
$modsDir = Join-Path $docs 'Timberborn\Mods'
$savesDir = Join-Path $docs 'Timberborn\Saves'
$exe = Join-Path $GameDir 'Timberborn.exe'
# Must match BuiltInActions.DefaultSettlement / DefaultSave.
$settlement = 'Automation'
$saveName = 'scenario'
$started = @()

function Write-Step($msg) { Write-Host "[automation] $msg" -ForegroundColor Cyan }
function Fail-Setup($msg) { Write-Host "[automation] SETUP ERROR: $msg" -ForegroundColor Red; exit 2 }

# ---------------------------------------------------------------- scenario
if (-not (Test-Path $Scenario)) { Fail-Setup "Scenario not found: $Scenario" }
$Scenario = (Resolve-Path $Scenario).Path
$scenarioDir = Split-Path -Parent $Scenario
$sc = Get-Content $Scenario -Raw | ConvertFrom-Json
$name = if ($sc.name) { $sc.name } else { [IO.Path]::GetFileNameWithoutExtension($Scenario) }
if (-not $PSBoundParameters.ContainsKey('TimeoutSec')) { $TimeoutSec = if ($sc.timeoutSec) { [int]$sc.timeoutSec } else { 600 } }
$instances = @(if ($sc.instances) { $sc.instances } else { [pscustomobject]@{ role = 'main' } })
$IgnoreErrors += @($sc.ignoreErrors | Where-Object { $_ })
$expect = $sc.expect
$runDir = Join-Path $ResultsDir ((Get-Date -Format 'yyyyMMdd-HHmmss') + "-$name")

Add-Type -Path (Join-Path $PSScriptRoot 'WinInput.cs')

function Read-Log($path) {
    if (-not (Test-Path $path)) { return '' }
    # The game holds the log open; read with shared access.
    $fs = [System.IO.File]::Open($path, 'Open', 'Read', 'ReadWrite')
    try { (New-Object System.IO.StreamReader($fs)).ReadToEnd() } finally { $fs.Close() }
}

function Wait-ForLog($inst, $pattern, $seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        if ((Read-Log $inst.Log) -match $pattern) { return }
        if ($inst.Proc.HasExited) { throw "$($inst.Role): exited (code $($inst.Proc.ExitCode)) before '$pattern'" }
        Start-Sleep -Milliseconds 500
    }
    throw "$($inst.Role): timed out after ${seconds}s waiting for '$pattern'"
}

# The game always shows its mod manager first; Enter starts the game with
# the enabled mods. Keep clicking + pressing Enter until this mod has loaded.
function Pass-ModManager($inst) {
    $deadline = (Get-Date).AddSeconds(120)
    while ((Get-Date) -lt $deadline) {
        $log = Read-Log $inst.Log
        if ($log -match '\[Automation\] (Loaded|Finished)') { return }
        if ($inst.Proc.HasExited) { throw "$($inst.Role): exited at the mod manager (code $($inst.Proc.ExitCode))" }
        $inst.Proc.Refresh()
        # Steam connects just before the mod manager appears.
        if ($inst.Proc.MainWindowHandle -ne [IntPtr]::Zero -and $log -match 'Steam client') {
            $null = [WinInput]::ClickAndEnter($inst.Proc.MainWindowHandle)
        }
        Start-Sleep -Seconds 3
    }
    throw "$($inst.Role): never got past the mod manager (is TimberbornAutomation enabled?)"
}

function Start-Instance($spec) {
    $role = $spec.role
    $log = Join-Path $runDir "$role.log"
    $argList = @(
        '-logFile', "`"$log`"",
        '-screen-fullscreen', '0', '-screen-width', '960', '-screen-height', '540',
        '-automation', '-automationRole', $role,
        '-automationScenario', "`"$Scenario`"",
        '-automationOut', "`"$runDir`""
    )
    if ($spec.keepAlive) { $argList += '-automationKeepAlive' }
    foreach ($a in @($spec.args | Where-Object { $_ })) { $argList += "$a" }
    $p = Start-Process -FilePath $exe -ArgumentList $argList -WorkingDirectory $GameDir -PassThru
    $null = $p.Handle  # cache the handle so ExitCode is available after exit
    $script:started += $p
    Write-Step "Started $role (pid $($p.Id)), log: $log"
    return [pscustomobject]@{ Proc = $p; Log = $log; Role = $role; KeepAlive = [bool]$spec.keepAlive; Result = (Join-Path $runDir "result-$role.json") }
}

# Mod id -> folders, from Documents\Timberborn\Mods and the Workshop.
function Get-InstalledMods {
    $map = @{}
    foreach ($root in $modsDir, $WorkshopDir) {
        if (-not (Test-Path $root)) { continue }
        foreach ($m in Get-ChildItem $root -Directory) {
            $manifest = Get-ChildItem $m.FullName -Recurse -Depth 1 -Filter manifest.json | Select-Object -First 1
            if (-not $manifest) { continue }
            try { $id = (Get-Content $manifest.FullName -Raw | ConvertFrom-Json).Id } catch { continue }
            if (-not $map.ContainsKey($id)) { $map[$id] = @() }
            $map[$id] += $m.FullName
        }
    }
    return $map
}

# ---------------------------------------------------------------- checking
function Get-Expected($value, $role, $default) {
    # A value or { "<role>": value } (roles not listed get the default).
    if ($null -eq $value) { return $default }
    if ($value -is [pscustomobject]) {
        $v = $value.PSObject.Properties[$role]
        if ($v) { return $v.Value } else { return $default }
    }
    return $value
}

function Get-SampleKey($s) {
    ($s.PSObject.Properties | Where-Object { $_.Name -ne 'epoch' -and $_.Name -ne 'tick' } |
        Sort-Object Name | ForEach-Object { "$($_.Name)=$($_.Value)" }) -join ' '
}

function Compare-Series($a, $b, $roleA, $roleB) {
    # Returns @{ Epochs = @(@{ Epoch; Compared; Bad }) }, comparing samples with the same epoch+tick.
    $out = @()
    $epochs = @(@($a) + @($b) | ForEach-Object { [int]$_.epoch } | Sort-Object -Unique)
    foreach ($ep in $epochs) {
        $byTick = @{}
        foreach ($s in @($a | Where-Object { [int]$_.epoch -eq $ep })) { $byTick[[int]$s.tick] = $s }
        $compared = 0; $bad = $null
        foreach ($s in @($b | Where-Object { [int]$_.epoch -eq $ep })) {
            $o = $byTick[[int]$s.tick]
            if ($null -eq $o) { continue }
            $compared++
            if ((Get-SampleKey $o) -ne (Get-SampleKey $s)) {
                $bad = "tick $($s.tick)`n    $roleA $(Get-SampleKey $o)`n    $roleB $(Get-SampleKey $s)"
                break
            }
        }
        $out += @{ Epoch = $ep; Compared = $compared; Bad = $bad }
    }
    return $out
}

function Test-Results($insts) {
    $summary = New-Object System.Collections.Generic.List[string]
    $ok = $true
    $res = @{}
    foreach ($inst in $insts) {
        $role = $inst.Role
        if (-not (Test-Path $inst.Result)) { $summary.Add("$role`: NO RESULT FILE (crashed, killed or timed out)"); $ok = $false; continue }
        $r = Get-Content $inst.Result -Raw | ConvertFrom-Json
        $res[$role] = $r
        $ignored = @($r.errors | Where-Object { $e = $_; @($IgnoreErrors | Where-Object { $e -match $_ }).Count -gt 0 })
        $real = @($r.errors | Where-Object { $ignored -notcontains $_ })
        # errorCount can exceed the captured list (capped at 50); count the overflow as real.
        $realCount = $r.errorCount - $ignored.Count
        $counters = ($r.counters.PSObject.Properties | ForEach-Object { "$($_.Name)=$($_.Value)" }) -join ' '
        $summary.Add("$role`: status=$($r.status) epoch=$($r.epoch) tick=$($r.lastTick) $counters errors=$realCount (+$($ignored.Count) ignored) time=$([math]::Round($r.realtimeSeconds))s")

        $wantStatus = Get-Expected $expect.status $role 'completed'
        if ($r.status -ne $wantStatus) { $ok = $false; $summary.Add("  FAIL expected status $wantStatus; detail: $(($r.detail -split "`n")[0])") }

        $wantCounters = Get-Expected $expect.counters $role $null
        # $expect.counters is either { name: n } or { role: { name: n } }.
        if ($expect.counters -and -not ($expect.counters.PSObject.Properties | Where-Object { $_.Value -is [pscustomobject] })) { $wantCounters = $expect.counters }
        foreach ($c in @($wantCounters.PSObject.Properties | Where-Object { $_ })) {
            $got = $r.counters.PSObject.Properties[$c.Name]
            $gotValue = if ($got) { [int]$got.Value } else { 0 }
            if ($gotValue -ne [int]$c.Value) { $ok = $false; $summary.Add("  FAIL expected counter $($c.Name)=$($c.Value), got $gotValue") }
        }

        foreach ($cp in $r.checkpoints) { $summary.Add("  trigger: epoch $($cp.epoch) tick $($cp.tick) $($cp.checkpoint) -> $($cp.action)") }
        if ($realCount -gt 0) {
            if (-not $AllowErrors) { $ok = $false }
            $real | Select-Object -First 5 | ForEach-Object { $summary.Add("  error: " + ($_ -split "`n")[0]) }
        }
    }

    foreach ($cmp in @($expect.compare | Where-Object { $_ })) {
        $roleA, $roleB = $cmp.between
        $mode = if ($cmp.mode) { $cmp.mode } else { 'match' }
        $label = "compare $($cmp.series) $roleA/$roleB ($mode)"
        if (-not ($res.ContainsKey($roleA) -and $res.ContainsKey($roleB))) { $ok = $false; $summary.Add("$label`: missing results"); continue }
        $a = $res[$roleA].series.PSObject.Properties[$cmp.series]
        $b = $res[$roleB].series.PSObject.Properties[$cmp.series]
        if (-not $a -or -not $b) { $ok = $false; $summary.Add("$label`: series missing"); continue }
        $epochs = Compare-Series $a.Value $b.Value $roleA $roleB
        $final = ($epochs | ForEach-Object { $_.Epoch } | Measure-Object -Maximum).Maximum
        $anyBad = @($epochs | Where-Object { $_.Bad }).Count -gt 0
        $summary.Add("$label`:")
        foreach ($e in $epochs) {
            $allowed = ($mode -eq 'mismatch') -or ($mode -eq 'matchFinalEpoch' -and $e.Epoch -ne $final)
            if ($e.Bad) {
                if (-not $allowed) { $ok = $false }
                $summary.Add("  epoch $($e.Epoch): MISMATCH at $($e.Bad)$(if ($allowed) { "`n    (" + $(if ($mode -eq 'mismatch') { 'expected' } else { 'allowed before the final epoch' }) + ")" })")
            } elseif ($e.Compared -eq 0) {
                if ($mode -ne 'mismatch' -and $e.Epoch -eq $final) { $ok = $false }
                $summary.Add("  epoch $($e.Epoch): no overlapping ticks")
            } else {
                $summary.Add("  epoch $($e.Epoch): match for all $($e.Compared) compared ticks")
            }
        }
        if ($mode -eq 'mismatch' -and -not $anyBad) { $ok = $false; $summary.Add("  FAIL expected a mismatch, but everything matched") }
    }

    $summary.Insert(0, "scenario: $name")
    $summary.Insert(0, $(if ($ok) { 'RESULT: PASS' } else { 'RESULT: FAIL' }))
    $summary | Set-Content (Join-Path $runDir 'summary.txt') -Encoding utf8
    $summary | ForEach-Object { Write-Host $_ }
    return $ok
}

# ---------------------------------------------------------------- setup
if (-not (Test-Path $exe)) { Fail-Setup "Timberborn.exe not found at $exe" }
if (Get-Process Timberborn -ErrorAction SilentlyContinue) {
    Fail-Setup 'Timberborn is already running. Close it first (this script only stops games it started).'
}
New-Item -ItemType Directory -Force $runDir | Out-Null

foreach ($proj in $Build) {
    Write-Step "Building $proj..."
    $buildLog = Join-Path $runDir ("build-" + [IO.Path]::GetFileNameWithoutExtension($proj) + '.log')
    & dotnet build $proj -c Release *> $buildLog
    if ($LASTEXITCODE -ne 0) {
        Get-Content $buildLog | Select-String ' error ' | Select-Object -First 20 | ForEach-Object { Write-Host $_ }
        Fail-Setup "Build failed (see $buildLog)"
    }
}

# Mods: this one plus the scenario's requiresMods, each installed exactly
# once (a mod both in Mods and subscribed on the Workshop can crash the game).
$installed = Get-InstalledMods
foreach ($id in @('TimberbornAutomation') + @($sc.requiresMods | Where-Object { $_ })) {
    if (-not $installed.ContainsKey($id)) { Fail-Setup "Mod '$id' is not installed (Documents\Timberborn\Mods or Workshop)" }
    if ($installed[$id].Count -gt 1) { Fail-Setup "Mod '$id' is installed more than once: $($installed[$id] -join ', ')" }
}

if ($sc.save) {
    $saveFile = $sc.save
    if (-not [IO.Path]::IsPathRooted($saveFile)) {
        $saveFile = if (Test-Path (Join-Path $scenarioDir $saveFile)) { Join-Path $scenarioDir $saveFile } else { Join-Path $savesDir $saveFile }
    }
    if (-not (Test-Path $saveFile)) { Fail-Setup "Save not found: $($sc.save)" }
    $saveDir = Join-Path $savesDir $settlement
    New-Item -ItemType Directory -Force $saveDir | Out-Null
    Get-ChildItem $saveDir -File | Remove-Item -Force
    Copy-Item $saveFile (Join-Path $saveDir "$saveName.timber")
    Write-Step "Save: $saveFile -> Saves\$settlement\$saveName.timber"
}

# ---------------------------------------------------------------- run
$insts = @()
try {
    # Without steam_appid.txt a directly launched Timberborn.exe quits at once
    # (Steam restart). It also lets several instances run.
    $appIdFile = Join-Path $GameDir 'steam_appid.txt'
    if (-not (Test-Path $appIdFile)) {
        Set-Content $appIdFile '1062090' -Encoding ascii -NoNewline
        $createdAppId = $true
    }

    Write-Step "Scenario '$name': $($instances.Count) instance(s), timeout ${TimeoutSec}s"
    foreach ($spec in $instances) {
        $inst = Start-Instance $spec
        $insts += $inst
        Pass-ModManager $inst
        $waitFor = if ($spec.waitFor) { $spec.waitFor } else { '\[Automation\] (Checkpoint: mainMenu|Finished)' }
        Wait-ForLog $inst $waitFor 180
        Write-Step "$($inst.Role) ready"
    }
    Write-Step 'Running...'

    $deadline = (Get-Date).AddSeconds($TimeoutSec + 60)
    while ((Get-Date) -lt $deadline) {
        # Done when every instance has exited, except kept-alive ones that have written results.
        $waiting = @($insts | Where-Object { -not $_.Proc.HasExited -and -not ($_.KeepAlive -and (Test-Path $_.Result)) })
        if ($waiting.Count -eq 0) { break }
        # On fatal errors the game shows a crash screen and never quits.
        foreach ($inst in $waiting) {
            if ((Read-Log $inst.Log) -match 'Creating an error report') { throw "$($inst.Role) crashed (see $($inst.Log))" }
        }
        Start-Sleep -Seconds 2
    }
}
catch {
    Write-Host "[automation] $($_.Exception.Message)" -ForegroundColor Red
}
finally {
    foreach ($p in $started) {
        if (-not $p.HasExited) {
            Write-Step "Stopping pid $($p.Id)"
            Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
        }
    }
    Start-Sleep -Seconds 1
    if ($createdAppId) { Remove-Item -Force $appIdFile -ErrorAction SilentlyContinue }
}

$pass = Test-Results $insts
Write-Step "Results in $runDir"
if ($pass) { exit 0 } else { exit 1 }
