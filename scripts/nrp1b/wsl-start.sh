#!/usr/bin/env bash
# 启动 NRP-1B 隔离 sshd 实例；独立 pid/config/hostkey，不触碰系统 sshd。
set -euo pipefail

SSHD_CONFIG=/etc/ssh/sshd_config.d/nrp1b.conf
PID_FILE=/run/nrp1b-sshd.pid
LOG_DIR=/var/log/nrp1b

echo "[nrp1b] start: 检查隔离配置"
[ -f "$SSHD_CONFIG" ] || { echo "缺少 $SSHD_CONFIG，请先运行 wsl-setup.sh" >&2; exit 1; }

if [ -f "$PID_FILE" ] && kill -0 "$(cat "$PID_FILE")" 2>/dev/null; then
  echo "[nrp1b] start: 隔离 sshd 已在运行，pid=$(cat "$PID_FILE")"
  exit 0
fi

echo "[nrp1b] start: 创建 privilege separation 目录 /run/sshd（WSL 下不会由 systemd 自动创建）"
mkdir -p /run/sshd
chmod 755 /run/sshd

SSHD_BIN=/usr/sbin/sshd
[ -x "$SSHD_BIN" ] || SSHD_BIN="$(command -v sshd)"

echo "[nrp1b] start: 校验配置语法（$SSHD_BIN）"
"$SSHD_BIN" -t -f "$SSHD_CONFIG"

echo "[nrp1b] start: 启动隔离 sshd"
mkdir -p "$LOG_DIR"
# sshd 特权分离需以绝对路径 re-exec，故用 $SSHD_BIN 而非裸命令名。
"$SSHD_BIN" -f "$SSHD_CONFIG" -E "$LOG_DIR/sshd.log"
sleep 1
if [ -f "$PID_FILE" ]; then
  echo "[nrp1b] start: 已启动 pid=$(cat "$PID_FILE")"
else
  echo "[nrp1b] start: 未找到 pid 文件，请检查 $LOG_DIR/sshd.log" >&2
  exit 1
fi

echo "[nrp1b] start: 完成。可运行 wsl-status.sh 与 wsl-smoke.sh"
