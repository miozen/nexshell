#!/usr/bin/env bash
# 一键复跑：setup → start → smoke → status。重复执行前请先 wsl-cleanup.sh。
set -euo pipefail
DIR="$(dirname "$0")"
echo "[nrp1b] run-all: 环境准备"
bash "$DIR/wsl-setup.sh"
echo "[nrp1b] run-all: 启动隔离 sshd"
bash "$DIR/wsl-start.sh"
echo "[nrp1b] run-all: 回环自检"
bash "$DIR/wsl-smoke.sh"
echo "[nrp1b] run-all: 状态"
bash "$DIR/wsl-status.sh"
echo "[nrp1b] run-all: 完成"
