#!/usr/bin/env bash
set -euo pipefail

DIR=/root/sshh-test
mkdir -p "$DIR"

cat > "$DIR/sshd_config" <<'EOF'
Port 2222
ListenAddress 0.0.0.0
HostKey /etc/ssh/ssh_host_ed25519_key
PidFile /root/sshh-test/sshd.pid
PasswordAuthentication yes
KbdInteractiveAuthentication no
PubkeyAuthentication yes
PermitRootLogin yes
UsePAM no
AllowTcpForwarding yes
GatewayPorts clientspecified
Subsystem sftp internal-sftp
LogLevel VERBOSE
EOF

TEST_USER="${SSHH_TEST_USER:-sshtest}"
TEST_PASSWORD="${SSHH_TEST_PASSWORD:-TestPass123!}"
WIN_USER="${WIN_USER:-$(powershell.exe -NoProfile -Command '$env:USERNAME' 2>/dev/null | tr -d '\r')}"
PUB="${SSHH_PUBKEY:-/mnt/c/Users/$WIN_USER/AppData/Local/Temp/sshh_test_ed25519.pub}"
AUTH="/home/$TEST_USER/.ssh/authorized_keys"

if [ -z "$WIN_USER" ] && [ -z "${SSHH_PUBKEY:-}" ]; then
  echo "cannot determine Windows user; set WIN_USER or SSHH_PUBKEY" >&2
  exit 1
fi

id "$TEST_USER" >/dev/null 2>&1 || useradd -m -s /bin/bash "$TEST_USER"
echo "$TEST_USER:$TEST_PASSWORD" | chpasswd
mkdir -p "/home/$TEST_USER/.ssh"
touch "$AUTH"
if ! grep -qF "$(cat "$PUB")" "$AUTH"; then
  cat "$PUB" >> "$AUTH"
fi
chown -R "$TEST_USER:$TEST_USER" "/home/$TEST_USER/.ssh"
chmod 700 "/home/$TEST_USER/.ssh"
chmod 600 "$AUTH"

/usr/sbin/sshd -t -f "$DIR/sshd_config"

if [ -f "$DIR/sshd.pid" ] && kill -0 "$(cat "$DIR/sshd.pid")" 2>/dev/null; then
  echo ALREADY_RUNNING
else
  /usr/sbin/sshd -f "$DIR/sshd_config" -E "$DIR/sshd.log"
  sleep 1
  echo STARTED
fi

ss -ltnp | grep 2222 || true
tail -5 "$DIR/sshd.log" 2>/dev/null || true
