# PhoneBox Games Tab - installer / uninstaller (Windows PowerShell 5.1 or PowerShell 7).
# Run it elevated as the same Windows user who uses PhoneBox, with the PhoneBox agent running.
#
#   .\install.ps1               build the collector (if needed), add the Games page + rule, start the collector at logon
#   .\install.ps1 -Port 9000    use this agent port instead of detecting it
#   .\install.ps1 -NoRule       do not add the "game running -> Games tab" rule
#   .\install.ps1 -Rebuild      rebuild the collector from source first
#   .\install.ps1 -Uninstall    stop the collector, remove the scheduled task, the page and the rule
param([int]$Port = 0, [switch]$NoRule, [switch]$Rebuild, [switch]$Uninstall)
$ErrorActionPreference = 'Stop'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principalCheck = New-Object Security.Principal.WindowsPrincipal($identity)
if (-not $principalCheck.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this script from an elevated PowerShell session to grant the collector hardware sensor access.'
}
$taskName = 'PhoneBox Games Tab'
$exe = Join-Path $PSScriptRoot 'bin\PhoneBoxGamesTab.exe'
$dll = Join-Path $PSScriptRoot 'bin\PhoneBoxGamesTab.dll'
$dataDir = Join-Path $env:LOCALAPPDATA 'PhoneBoxGamesTab'

function Stop-Collector {
    $task = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
    if ($task -and $task.State -eq 'Running') { Stop-ScheduledTask -TaskName $taskName }
    $sid = (Get-Process -Id $PID).SessionId
    $processes = @(Get-CimInstance Win32_Process -Filter "Name='PhoneBoxGamesTab.exe' OR Name='dotnet.exe'" |
        Where-Object {
            $_.SessionId -eq $sid -and
            ($_.Name -eq 'PhoneBoxGamesTab.exe' -or $_.CommandLine -like '*PhoneBoxGamesTab.dll*')
        })
    foreach ($process in $processes) {
        Stop-Process -Id $process.ProcessId -Force
        Wait-Process -Id $process.ProcessId -Timeout 10 -ErrorAction SilentlyContinue
    }
}

# ---- agent port: -Port, else the --port of this user's PhoneBoxAgent.exe, else the default 8765
if ($Port -eq 0) {
    $Port = 8765
    $me = $env:USERNAME
    foreach ($p in Get-CimInstance Win32_Process -Filter "Name='PhoneBoxAgent.exe'" -ErrorAction SilentlyContinue) {
        $owner = (Invoke-CimMethod -InputObject $p -MethodName GetOwner -ErrorAction SilentlyContinue).User
        if ($owner -eq $me -and $p.CommandLine -match '--port[ =](\d+)') { $Port = [int]$Matches[1] }
    }
}
$base = "http://127.0.0.1:$Port"
"PhoneBox agent: $base"

function Get-Settings {
    try { $r = Invoke-WebRequest "$base/api/settings" -UseBasicParsing -TimeoutSec 5 }
    catch { throw "The PhoneBox agent did not answer at $base. Start PhoneBox (or pass -Port <port>) and try again." }
    $json = [Text.Encoding]::UTF8.GetString($r.RawContentStream.ToArray())
    New-Item -ItemType Directory -Force $dataDir | Out-Null
    $bk = Join-Path $dataDir "settings-backup-$(Get-Date -Format yyyyMMdd-HHmmss).json"
    [IO.File]::WriteAllText($bk, $json, (New-Object Text.UTF8Encoding $false))
    "Settings backup: $bk"
    return @{ Config = ($json | ConvertFrom-Json); Version = $r.Headers['X-Config-Version'] }
}
function Save-Settings($s) {
    $body = [Text.Encoding]::UTF8.GetBytes(($s.Config | ConvertTo-Json -Depth 64))
    $h = @{}; if ($s.Version) { $h['X-Config-Version'] = "$($s.Version)" }
    Invoke-WebRequest "$base/api/settings" -Method Put -Body $body -ContentType 'application/json; charset=utf-8' -Headers $h -UseBasicParsing | Out-Null
}

# ---------------------------------------------------------------------------------------------- uninstall
if ($Uninstall) {
    if (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue) { Stop-ScheduledTask -TaskName $taskName; Unregister-ScheduledTask -TaskName $taskName -Confirm:$false }
    Stop-Collector
    $s = Get-Settings
    $s.Config.pages = @($s.Config.pages | Where-Object { $_.id -ne 'games' })
    $s.Config.rules = @($s.Config.rules | Where-Object { $_.id -ne 'games-tab-auto' })
    Save-Settings $s
    foreach ($k in 'game', 'playing') { try { Invoke-RestMethod "$base/api/push/$k" -Method Delete | Out-Null } catch { } }
    "Removed: scheduled task, collector, Games page and rule. Play history stays in $dataDir (delete it if you want)."
    return
}

# ---------------------------------------------------------------------------------------------- install
# 1) collector
$rebuildCollector = $Rebuild -or -not (Test-Path $dll)
if (-not $rebuildCollector) {
    $dllTime = (Get-Item $dll).LastWriteTimeUtc
    $sourceFiles = Get-ChildItem (Join-Path $PSScriptRoot 'collector') -File -Recurse |
        Where-Object { $_.Extension -in '.cs', '.csproj', '.json' }
    $rebuildCollector = [bool]($sourceFiles | Where-Object { $_.LastWriteTimeUtc -gt $dllTime } | Select-Object -First 1)
}
if ($rebuildCollector) {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'The collector is missing or out of date and the .NET SDK is not installed. Download a release zip, or install the .NET 10 SDK.' }
    Stop-Collector
    & dotnet publish (Join-Path $PSScriptRoot 'collector') -c Release -o (Join-Path $PSScriptRoot 'bin') --nologo -p:UseAppHost=false
    if ($LASTEXITCODE) { throw 'Collector publish failed. Check the build output above, then close any running collector or resolve file permissions and retry.' }
}

# 2) Games page (after the last page) + rule
$s = Get-Settings
$html = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'widget\games-widget-modern.html'), [Text.Encoding]::UTF8)
$page = [pscustomobject][ordered]@{
    id = 'games'; title = 'Games'; icon = [char]::ConvertFromUtf32(0x1F3AE); enabled = $true
    idleSec = 0   # stay on the Games tab while playing instead of going back home
    widgets = @([pscustomobject][ordered]@{ id = 'games'; type = 'html'; x = 0; y = 0; w = 12; h = 6; options = [ordered]@{ title = 'Games'; html = $html } })
}
$pages = @($s.Config.pages | Where-Object { $_.id -ne 'games' })
if (@($s.Config.pages | Where-Object { $_.id -eq 'games' }).Count) {   # keep its place if it was already there
    $pages = @($s.Config.pages | ForEach-Object { if ($_.id -eq 'games') { $page } else { $_ } })
} else { $pages += $page }
$s.Config.pages = $pages
$rules = @($s.Config.rules | Where-Object { $_.id -ne 'games-tab-auto' })
if (-not $NoRule) {
    $rules += [pscustomobject][ordered]@{
        id = 'games-tab-auto'; name = 'Game running -> Games tab'; enabled = $true
        when = 'push'; match = 'playing'; then = 'goto'; page = 'games'; whileActive = $true; priority = 6
    }
}
$s.Config.rules = $rules
Save-Settings $s
"Games page added" + $(if ($NoRule) { '.' } else { ', with the rule that opens it while you play.' })

# 3) scheduled task: start the collector at logon, restart it if it crashes
$user = "$env:USERDOMAIN\$env:USERNAME"
if (Test-Path $exe) {
    $action = New-ScheduledTaskAction -Execute $exe -Argument "--port $Port" -WorkingDirectory (Split-Path $exe)
} else {
    $dotnet = (Get-Command dotnet -ErrorAction Stop).Source
    $launcher = Join-Path (Split-Path $dll) 'PhoneBoxGamesTab.vbs'
    $launcherContent = @"
Set shell = CreateObject("WScript.Shell")
shell.Run """$dotnet"" ""$dll"" --port $Port", 0, True
"@
    [IO.File]::WriteAllText($launcher, $launcherContent, (New-Object Text.UTF8Encoding $false))
    $wscript = Join-Path $env:WINDIR 'System32\wscript.exe'
    $action = New-ScheduledTaskAction -Execute $wscript -Argument "//B //NoLogo `"$launcher`"" -WorkingDirectory (Split-Path $dll)
}
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -MultipleInstances IgnoreNew `
    -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 5 -RestartInterval (New-TimeSpan -Minutes 1)
$principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest
Register-ScheduledTask -TaskName $taskName -Description "PhoneBox Games Tab collector: FPS and play time for the PhoneBox Games page ($exe)." `
    -Action $action -Trigger $trigger -Settings $settings -Principal $principal -Force | Out-Null
Stop-Collector
Start-ScheduledTask -TaskName $taskName
"Collector started (scheduled task '$taskName', starts at logon). Log: $dataDir\collector.log"
"Open a game to try it."
