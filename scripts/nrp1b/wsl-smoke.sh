#!/usr/bin/env bash
# NRP-1B 回环自检：用专用密钥连接隔离 sshd，验证认证与命令执行。
# 这是环境自检，不等同于 NexShell GUI 基线；GUI 基线须在桌面控制可用时另行采集。
set -euo pipefail

PORT=22222
USER_NAME=nrp1b_test
KEY=/etc/nrp1b/${USER_NAME}_ed25519

echo "[nrp1b] smoke: 检查专用密钥"
[ -f "$KEY" ] || { echo "缺少专用密钥，请先运行 wsl-setup.sh" >&2; exit 1; }
chmod 600 "$KEY"

echo "[nrp1b] smoke: SSH 版本交换"
if ! ssh -i "$KEY" -p "$PORT" \
  -o StrictHostKeyChecking=no -o UserKnownHostsFile=/dev/null \
  -o BatchMode=yes -o ConnectTimeout=5 \
  "$USER_NAME@127.0.0.1" 'echo NRP1B_SMOKE_OK; id -un; uptime'; then
    echo "[nrp1b] smoke: 连接失败。以下为 sshd 日志尾部（用于定位，无凭据正文）：" >&2
    tail -n 25 /var/log/nrp1b/sshd.log 2>/dev/null | sed 's/^/    /' >&2 || echo "    (无日志)" >&2
    exit 1
  fi
echo "[nrp1b] smoke: 完成（环境自检通过；GUI 基线待采集）"
