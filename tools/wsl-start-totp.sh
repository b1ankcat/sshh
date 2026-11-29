#!/usr/bin/env bash
set -euo pipefail
DIR=/root/sshh-test
mkdir -p "$DIR"
pkill -f 'totp_ssh_server.py' 2>/dev/null || true
sleep 0.5
nohup python3 /mnt/d/A-project/other/sshh/tools/totp_ssh_server.py --port 2223 > "$DIR/totp.log" 2>&1 &
echo $! > "$DIR/totp.pid"
sleep 1.5
ss -ltn | grep 2223 || true
tail -10 "$DIR/totp.log" || true
