#!/usr/bin/env bash
set -euo pipefail
DIR=/root/sshh-test
PIDFILE="$DIR/sshd.pid"
TEST_USER="${SSHH_TEST_USER:-sshtest}"

if [ -f "$PIDFILE" ]; then
  PID=$(cat "$PIDFILE")
  # 先终止已经建立的会话子进程，否则只杀监听进程时现有连接不会断开。
  # OpenSSH 10 把会话进程命名为 sshd-session，旧版本则是 sshd: <user>。
  pkill -TERM -f "sshd-session: $TEST_USER" 2>/dev/null || true
  pkill -TERM -f "sshd: $TEST_USER" 2>/dev/null || true
  if kill -0 "$PID" 2>/dev/null; then
    kill "$PID"
    for _ in $(seq 1 50); do
      if ! kill -0 "$PID" 2>/dev/null; then
        break
      fi
      sleep 0.1
    done
    echo STOPPED
  else
    echo STALE_PID
  fi
  rm -f "$PIDFILE"
else
  echo NO_PIDFILE
fi

ss -ltn | grep ':2222 ' || true
