#!/usr/bin/env bash
set -euo pipefail
DIR=/root/sshh-test
mkdir -p "$DIR/www"
printf 'LOCAL_FORWARD_OK\n' > "$DIR/www/index.html"
if [ -f "$DIR/http.pid" ] && kill -0 "$(cat "$DIR/http.pid")" 2>/dev/null; then
  echo HTTP_ALREADY_RUNNING
else
  cd "$DIR/www"
  nohup python3 -m http.server 18080 --bind 127.0.0.1 > "$DIR/http.log" 2>&1 &
  echo $! > "$DIR/http.pid"
  sleep 1
  echo HTTP_STARTED
fi
ss -ltn | grep 18080 || true
curl -sS http://127.0.0.1:18080/ || true
