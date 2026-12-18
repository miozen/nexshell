#!/usr/bin/env bash
# 打印 NRP-1B 隔离环境状态（只读）。
set -euo pipefail

PORT=22222
USER_NAME=nrp1b_test
PID_FILE=/run/nrp1b-sshd.pid

echo "=== NRP-1B 隔离环境状态 ==="
echo "-- 账户 --"
if id -u "$USER_NAME" >/dev/null 2>&1; then
  echo "  账户 $USER_NAME 存在（$(id "$USER_NAME")）"
else
  echo "  账户 $USER_NAME 不存在（未 setup？）"
fi
echo "-- 进程（以端口监听为准：sshd daemon 化后 pid 文件主进程退出属正常）--"
if command -v ss >/dev/null 2>&1 && ss -ltn 2>/dev/null | grep -q ":$PORT "; then
  echo "  隔离 sshd 监听中（ss 确认 127.0.0.1:$PORT）"
  ss -ltnp 2>/dev/null | grep ":$PORT " || true
elif (echo > /dev/tcp/127.0.0.1/$PORT) >/dev/null 2>&1; then
  echo "  隔离 sshd 可连接（127.0.0.1:$PORT）"
else
  echo "  隔离 sshd 未监听端口 $PORT"
fi
echo "-- pid 文件（仅参考，不作为存活判据）--"
if [ -f "$PID_FILE" ]; then
  PID="$(cat "$PID_FILE")"
  if kill -0 "$PID" 2>/dev/null; then
    echo "  pid=$PID 存活"
  else
    echo "  pid=$PID 已退出（daemon 化后常见，端口判据为准）"
  fi
else
  echo "  未发现 pid 文件"
fi
echo "-- 系统 sshd（仅观察，不操作）--"
if command -v systemctl >/dev/null 2>&1; then
  systemctl is-active ssh 2>/dev/null || echo "  系统 ssh 服务状态未知"
fi
