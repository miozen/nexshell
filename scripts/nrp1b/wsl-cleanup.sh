#!/usr/bin/env bash
# 清理 NRP-1B 全部隔离资源；只匹配 nrp1b_* 命名，不触碰系统 sshd、22 端口或真实账户。
set -euo pipefail

PORT=22222
USER_NAME=nrp1b_test
HOME_DIR=/home/$USER_NAME
KEY_DIR=/etc/nrp1b
SSHD_DROPIN=/etc/ssh/sshd_config.d/nrp1b.conf
HOST_KEY=/etc/ssh/nrp1b_host_ed25519_key
LOG_DIR=/var/log/nrp1b
PID_FILE=/run/nrp1b-sshd.pid

echo "[nrp1b] cleanup: 先停止隔离 sshd"
bash "$(dirname "$0")/wsl-stop.sh" || true

echo "[nrp1b] cleanup: 删除 drop-in 配置"
rm -f "$SSHD_DROPIN"

echo "[nrp1b] cleanup: 删除测试账户 $USER_NAME 及家目录"
if id -u "$USER_NAME" >/dev/null 2>&1; then
  userdel -r "$USER_NAME" 2>/dev/null || { userdel "$USER_NAME" 2>/dev/null || true; rm -rf "$HOME_DIR"; }
fi

echo "[nrp1b] cleanup: 删除隔离密钥与日志目录"
rm -rf "$KEY_DIR" "$LOG_DIR"
rm -f "$HOST_KEY" "${HOST_KEY}.pub"
rm -f "$PID_FILE"

# 仅当系统 sshd 配置语法仍正常时重载；失败则仅告警，不影响现有服务。
SSHD_BIN=/usr/sbin/sshd
[ -x "$SSHD_BIN" ] || SSHD_BIN="$(command -v sshd)"
if command -v systemctl >/dev/null 2>&1 && "$SSHD_BIN" -t >/dev/null 2>&1; then
  systemctl reload ssh 2>/dev/null || true
else
  echo "[nrp1b] cleanup: 系统 sshd 未重载（未运行或配置校验失败），现有服务未受影响"
fi

echo "[nrp1b] cleanup: 完成，隔离资源已移除"
