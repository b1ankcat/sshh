param(
    [string]$Repo = "D:\A-project\other\sshh",
    [string]$Wsl = "ubuntu2604"
)

$ErrorActionPreference = "Stop"
$log = Join-Path $env:TEMP "sshh-reconnect.log"
Remove-Item $log -Force -ErrorAction SilentlyContinue

$probe = Start-Process -FilePath "dotnet" `
    -ArgumentList @("run", "--project", (Join-Path $Repo "tools\RuntimeProbe\RuntimeProbe.csproj"), "--no-build", "--", "reconnect-key") `
    -RedirectStandardOutput $log `
    -RedirectStandardError ($log + ".err") `
    -NoNewWindow -PassThru

$deadline = (Get-Date).AddSeconds(25)
$ready = $false
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Milliseconds 300
    if (Test-Path $log) {
        $text = Get-Content $log -Raw -ErrorAction SilentlyContinue
        if ($text -match "RECONNECT_READY") { $ready = $true; break }
    }
    if ($probe.HasExited) { break }
}

if (-not $ready) {
    "PROBE_NEVER_READY"
    Get-Content $log -ErrorAction SilentlyContinue
    Get-Content ($log + ".err") -ErrorAction SilentlyContinue
    if (-not $probe.HasExited) { $probe.Kill() }
    exit 1
}

"STOPPING_SSHD"
wsl -d $Wsl -u root -e bash /mnt/d/A-project/other/sshh/tools/wsl-stop-sshd.sh
Start-Sleep -Seconds 4

"STARTING_SSHD"
wsl -d $Wsl -u root -e bash /mnt/d/A-project/other/sshh/tools/wsl-setup-sshd.sh

if (-not $probe.WaitForExit(60000)) {
    "PROBE_TIMEOUT"
    $probe.Kill()
}

"---- PROBE OUTPUT ----"
Get-Content $log -ErrorAction SilentlyContinue
"---- PROBE STDERR ----"
Get-Content ($log + ".err") -ErrorAction SilentlyContinue
exit $probe.ExitCode
