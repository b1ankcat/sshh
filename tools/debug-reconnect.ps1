$ErrorActionPreference = "Stop"
$log = Join-Path $env:TEMP "sshh-reconnect-debug.log"
Remove-Item $log -Force -ErrorAction SilentlyContinue
$probe = Start-Process -FilePath "dotnet" `
    -ArgumentList @("run", "--project", "D:\A-project\other\sshh\tools\RuntimeProbe\RuntimeProbe.csproj", "--no-build", "--", "reconnect-key") `
    -RedirectStandardOutput $log -RedirectStandardError ($log + ".err") -NoNewWindow -PassThru

for ($i = 0; $i -lt 80; $i++) {
    Start-Sleep -Milliseconds 250
    if ((Test-Path $log) -and ((Get-Content $log -Raw) -match "RECONNECT_READY")) { break }
}
"---- SSH BEFORE ----"
wsl -d ubuntu2604 -u root -e bash -c "ps -eo pid,ppid,args | grep -E 'sshd' | grep -v grep; ss -tnp | grep 2222 || true"
"---- KILL ALL SSHD ----"
wsl -d ubuntu2604 -u root -e bash -c "pkill -9 sshd; sleep 1; ps -eo pid,args | grep sshd | grep -v grep || true"
Start-Sleep -Seconds 3
"---- LOG AFTER KILL ----"
Get-Content $log -ErrorAction SilentlyContinue
"---- RESTART ----"
wsl -d ubuntu2604 -u root -e bash /mnt/d/A-project/other/sshh/tools/wsl-setup-sshd.sh
for ($i = 0; $i -lt 120; $i++) {
    Start-Sleep -Milliseconds 500
    if ($probe.HasExited) { break }
}
"---- FINAL LOG ----"
Get-Content $log -ErrorAction SilentlyContinue
if (-not $probe.HasExited) { $probe.Kill() }
