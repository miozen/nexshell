#!/usr/bin/env bash
# 停止 NRP-1B 隔离 sshd；只终止监听 127.0.0.1:22222 的进程，绝不影响系统 sshd(22)。
set -euo pipefail

PORT=22222
PID_FILE=/run/nrp1b-sshd.pid

# 收集监听隔离端口的 pid（sshd daemon 化后 pid 文件主进程会退出，须按端口定位）。
PIDS=""
if command -v ss >/dev/null 2>&1; then
  PIDS="$(ss -ltnp 2>/dev/null | grep "127.0.0.1:$PORT " | grep -o 'pid=[0-9]*' | cut -d= -f2 | sort -u || true)"
fi
# 兜底：pid 文件里的 pid 若仍存活也纳入。
if [ -f "$PID_FILE" ]; then
  FALLBACK="$(cat "$PID_FILE")"
  if [ -n "$FALLBACK" ] && kill -0 "$FALLBACK" 2>/dev/null; then
    PIDS="$(printf '%s\n%s\n' "$PIDS" "$FALLBACK" | grep -v '^$' | sort -u)"
  fi
fi

if [ -z "$PIDS" ]; then
  echo "[nrp1b] stop: 端口 $PORT 无监听进程，无需停止"
else
  for PID in $PIDS; do
    echo "[nrp1b] stop: 终止隔离 sshd pid=$PID"
    kill "$PID" 2>/dev/null || true
  done
  for _ in 1 2 3 4 5; do
    STILL="$(ss -ltn 2>/dev/null | grep -c "127.0.0.1:$PORT " || true)"
    [ "$STILL" -eq 0 ] && break
    sleep 1
  done
  if command -v ss >/dev/null 2>&1 && ss -ltn 2>/dev/null | grep -q "127.0.0.1:$PORT "; then
    echo "[nrp1b] stop: 端口仍监听，对隔离 pid 发送 SIGKILL" >&2
    for PID in $PIDS; do kill -9 "$PID" 2>/dev/null || true; done
  fi
fi
rm -f "$PID_FILE"
echo "[nrp1b] stop: 完成（系统 sshd 22 未受影响）"
