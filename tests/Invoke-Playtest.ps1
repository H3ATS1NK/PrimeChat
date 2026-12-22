#requires -Version 7.0
# The supplied plugin and any local Dalamud libraries must be trusted. Tests execute a copy in a separate process.
[CmdletBinding()]
param([string]$PluginDirectory, [string]$LauncherDirectory, [string]$NamesFile, [string]$ImGuiDirectory)
$ErrorActionPreference = 'Stop'
if (($LauncherDirectory -or $NamesFile -or $ImGuiDirectory) -and !$PluginDirectory) { throw 'Supply -PluginDirectory for live, offscreen or release checks.' }
$outDir = Join-Path $PSScriptRoot ('TestResults/' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
New-Item -ItemType Directory -Path $outDir | Out-Null
$report = Join-Path $outDir 'Playtest.md'
$script:failed = $false
function Add-Result([string]$status, [string]$message) {
    if ($status -eq 'FAIL') { $script:failed = $true }
    Write-Host "[$status] $message"
    Add-Content -LiteralPath $report -Value "- **$status** $message"
}
function Invoke-Checks([string]$name, [string]$project, [string[]]$extra = @()) {
    $params = @('test', (Join-Path $PSScriptRoot $project), '-c', 'Release', '--nologo',
        '--results-directory', $outDir, '--logger', "trx;LogFileName=$name.trx") + $extra
    & dotnet @params | Out-Host
    $exitCode = $LASTEXITCODE
    $path = Join-Path $outDir "$name.trx"
    if (!(Test-Path -LiteralPath $path)) { Add-Result FAIL "$name produced no test results."; return }
    [xml]$result = Get-Content -LiteralPath $path -Raw
    $c = $result.TestRun.ResultSummary.Counters
    $status = if ($exitCode -eq 0 -and [int]$c.total -gt 0 -and $c.passed -eq $c.total) {'PASS'} else {'FAIL'}
    Add-Result $status "$name ran $($c.total) cases, $($c.passed) passed, $($c.failed) failed, $($c.notExecuted) skipped."
    foreach ($test in $result.TestRun.Results.UnitTestResult) {
        if ($test.outcome -ne 'Passed') {Add-Content -LiteralPath $report -Value "  - $($test.outcome) $($test.testName)"}
    }
}
function Open-SharedText([string]$path) {
    $stream = [IO.File]::Open($path, 'Open', 'Read', [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
    return [IO.StreamReader]::new($stream)
}
function Test-LiveSession([string]$folder, [datetime]$dllTime) {
    # Never emit log lines, sender names or message bodies.
    $log = Join-Path $folder 'dalamud.log'
    if (!(Test-Path -LiteralPath $log)) { Add-Result SKIP 'No Dalamud log available.'; return }
    $reader = Open-SharedText $log
    $loaded = $null
    $warn = $errors = 0
    try {
        while ($null -ne ($line = $reader.ReadLine())) {
            if ($line -match '\[LocalPlugin\] (?:Unloading PrimeChat|Loading PrimeChat\.dll)\s*$') { $loaded = $null }
            if ($line -match '^(.{30}) .*\[LocalPlugin\] Finished loading PrimeChat\s*$') {
                $loaded = [datetimeoffset]::ParseExact($Matches[1], 'yyyy-MM-dd HH:mm:ss.fff zzz', [cultureinfo]::InvariantCulture)
                $warn = $errors = 0
            }
            if ($loaded -and $line -match 'Prime ?Chat') {
                if ($line -match '\[(ERR|FTL)\]') { $errors++ }
                if ($line -match '\[WRN\]') { $warn++ }
            }
        }
    } finally { $reader.Dispose() }
    if (!$loaded -or $loaded.UtcDateTime -lt $dllTime) {
        Add-Result SKIP 'No completed load after this DLL timestamp in the current log.'
        return
    }
    $state = if ($errors) {'FAIL'} elseif ($warn) {'REVIEW'} else {'PASS'}
    Add-Result $state "Last completed Prime Chat load $($loaded.ToString('yyyy-MM-dd HH:mm:ss zzz')). Subsequent tagged errors $errors, warnings $warn."
    $history = Join-Path $folder 'pluginConfigs/PrimeChat/history'
    if (!(Test-Path -LiteralPath $history)) { Add-Result SKIP 'No local history folder.'; return }
    $total = $combat = $unknown = $outgoing = $incoming = $group = $linked = 0
    $since = $loaded.ToUnixTimeMilliseconds()
    foreach ($file in Get-ChildItem -LiteralPath $history -File -Filter 'chat-*.jsonl') {
        if ($file.LastWriteTimeUtc -lt $loaded.UtcDateTime) { continue }
        $reader = Open-SharedText $file.FullName
        try {
            while ($null -ne ($line = $reader.ReadLine())) {
                # Only count channel headers and the structured link marker from HistoryCodec.
                if ($line -notmatch '^\{"v":1,"t":(\d+),"c":(\d+)[,}]') { $unknown++; continue }
                if ([long]$Matches[1] -lt $since) { continue }
                $total++
                $channel = [int]$Matches[2]
                if ($channel -eq 12) { $outgoing++ }
                if ($channel -eq 13) { $incoming++ }
                if ($channel -in 14,15,32) { $group++ }
                if ($line.Contains('"l":{"k":')) { $linked++ }
                if (($channel -ge 41 -and $channel -le 49) -or $channel -eq 58) { $combat++ }
            }
        } finally { $reader.Dispose() }
    }
    $state = if ($combat) {'FAIL'} elseif ($unknown) {'REVIEW'} elseif (!$total) {'SKIP'} else {'PASS'}
    Add-Result $state "History since load contained $total recognized rows, $combat battle rows. Unrecognized headers in scanned files $unknown. This sample cannot establish whether a battle occurred."
    Add-Result INFO "Local history has $outgoing outgoing tell rows, $incoming incoming, $group party or alliance rows and $linked rows with links. These counts cannot confirm delivery, clicks or duty participation."
}
Set-Content -LiteralPath $report -Value "# Prime Chat playtest · $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss K')"
Add-Content -LiteralPath $report -Value @('', 'Session scenarios overlap across runs. All game-facing actions use test services. No test drives the game client.', '')
Invoke-Checks 'Core' 'PrimeChat.Tests'
Invoke-Checks 'Simulation' 'PrimeChat.Playtests'
if ($PluginDirectory) {
    $dll = Get-Item -LiteralPath (Join-Path $PluginDirectory 'PrimeChat.dll')
    $manifest = Get-Content -LiteralPath (Join-Path $PluginDirectory 'PrimeChat.json') -Raw | ConvertFrom-Json
    $sha = (Get-FileHash -LiteralPath $dll.FullName).Hash
    $version = [Reflection.AssemblyName]::GetAssemblyName($dll.FullName).Version.ToString()
    if ($manifest.InternalName -ne 'PrimeChat' -or $manifest.AssemblyVersion -ne $version) { throw 'Manifest and DLL disagree.' }
    Add-Result PASS "Prime Chat $version, API $($manifest.DalamudApiLevel). DLL SHA-256 $sha"
    [string[]]$checkArgs = if ($NamesFile) { @('--names', $NamesFile) } else { @('--no-names') }
    & dotnet run --project (Join-Path $PSScriptRoot 'ReleaseCheck') -c Release -- $dll.FullName @checkArgs
    if ($LASTEXITCODE) { Add-Result FAIL 'DLL release checks failed.' }
    else { Add-Result PASS 'DLL release checks passed.' }
    if (!$NamesFile) { Add-Result SKIP 'No private terms file supplied.' }
    $artifacts = Join-Path $outDir 'binary'
    Invoke-Checks 'Installed' 'PrimeChat.Playtests' @('--artifacts-path', $artifacts, "-p:PrimeChatBinary=$($dll.FullName)")
    if ($ImGuiDirectory) {
        $bindings = (Get-Item -LiteralPath $ImGuiDirectory).FullName
        Invoke-Checks 'Offscreen' 'PrimeChat.Offscreen' @('--artifacts-path', $artifacts,
            "-p:PrimeChatBinary=$($dll.FullName)", "-p:ImGuiDirectory=$bindings",
            '--blame-hang-timeout', '30s', '--blame-hang-dump-type', 'none')
        Add-Result INFO 'Offscreen tests use an isolated ImGui context, synthetic messages and the default font. Legacy runs its feed without the game-dependent tab strip.'
    }
    else { Add-Result SKIP 'Supply -ImGuiDirectory to exercise the installed UI offscreen.' }
    $copies = @(Get-ChildItem -LiteralPath $artifacts -Recurse -Filter 'PrimeChat.dll' -File)
    if (!$copies -or ($copies | Where-Object { (Get-FileHash -LiteralPath $_.FullName).Hash -ne $sha }) -or
        (Get-FileHash -LiteralPath $dll.FullName).Hash -ne $sha) { Add-Result FAIL 'Test DLL copy or installation changed.' }
    else { Add-Result PASS 'Every test copy matches the installed DLL byte for byte.' }
}
if ($LauncherDirectory) { Test-LiveSession $LauncherDirectory $dll.LastWriteTimeUtc }
Add-Content -LiteralPath $report -Value @('', '## Beyond automated coverage', '',
    '- Native player and party menus, correct character, available commands and unchanged target',
    '- Server delivery, physical keybinds, hardware focus, in-game fonts, textures and HUD placement',
    '- Live duty transitions, PvP suppression and native chat restoration on unload')
Write-Host "Report $report"
if ($script:failed) { throw 'At least one playtest check failed. See the report.' }
