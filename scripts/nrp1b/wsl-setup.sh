#!/usr/bin/env bash
# NRP-1B 一次性环境准备：安装 openssh-server、创建隔离测试账户、生成专用密钥、写独立 sshd 配置。
# 仅创建 nrp1b_* 隔离资源；不修改系统 sshd（22）、不触碰真实账户。
set -euo pipefail

PORT=22222
USER_NAME=nrp1b_test
HOME_DIR=/home/$USER_NAME
KEY_DIR=/etc/nrp1b
SSHD_DROPIN=/etc/ssh/sshd_config.d/nrp1b.conf
HOST_KEY=/etc/ssh/nrp1b_host_ed25519_key
LOG_DIR=/var/log/nrp1b

echo "[nrp1b] setup: 检查 WSL 与 root 权限"
[ -r /etc/os-release ] || { echo "非 Linux/WSL 环境" >&2; exit 1; }
grep -qi ubuntu /etc/os-release || echo "[nrp1b] 警告：当前非 Ubuntu，脚本可能需调整包名"

echo "[nrp1b] setup: 安装 openssh-server"
export DEBIAN_FRONTEND=noninteractive
apt-get update -y
apt-get install -y openssh-server

echo "[nrp1b] setup: 创建专用密钥目录 $KEY_DIR（权限 700）"
mkdir -p "$KEY_DIR"
chmod 700 "$KEY_DIR"

echo "[nrp1b] setup: 生成测试账户密钥（ed25519，无口令）"
if [ ! -f "$KEY_DIR/${USER_NAME}_ed25519" ]; then
  ssh-keygen -q -t ed25519 -N '' -C 'nrp1b-test-only' -f "$KEY_DIR/${USER_NAME}_ed25519"
fi
chmod 600 "$KEY_DIR/${USER_NAME}_ed25519"

echo "[nrp1b] setup: 创建测试账户 $USER_NAME（如不存在）"
if ! id -u "$USER_NAME" >/dev/null 2>&1; then
  useradd -m -d "$HOME_DIR" -s /bin/bash "$USER_NAME"
fi
mkdir -p "$HOME_DIR/.ssh"
chmod 700 "$HOME_DIR/.ssh"
cat "$KEY_DIR/${USER_NAME}_ed25519.pub" > "$HOME_DIR/.ssh/authorized_keys"
chmod 600 "$HOME_DIR/.ssh/authorized_keys"
chown -R "$USER_NAME:$USER_NAME" "$HOME_DIR/.ssh"
# 关键：UsePAM no 时 sshd 会把密码字段以 ! 开头的账户判为 locked，
# 从而拒绝所有认证（包括公钥）。useradd 默认密码字段为 !，passwd -l 会加剧。
# 因此设置一个随机密码解除 locked；密码认证仍由 PasswordAuthentication no 禁用。
RAND_PASS="$(head -c 24 /dev/urandom 2>/dev/null | base64 2>/dev/null | tr -d '/+=' | head -c 20)"
[ -n "$RAND_PASS" ] || RAND_PASS="nrp1b-$$-$(date +%s)"
echo "$USER_NAME:$RAND_PASS" | chpasswd
unset RAND_PASS
echo "[nrp1b] setup: 已为测试账户设置随机密码（仅解除 locked，密码认证已禁用）"

echo "[nrp1b] setup: 生成隔离 host key"
if [ ! -f "$HOST_KEY" ]; then
  ssh-keygen -q -t ed25519 -N '' -C 'nrp1b-host-key' -f "$HOST_KEY"
fi
chmod 600 "$HOST_KEY"

echo "[nrp1b] setup: 写独立 sshd drop-in 配置"
mkdir -p "$(dirname "$SSHD_DROPIN")"
mkdir -p "$LOG_DIR"
cat > "$SSHD_DROPIN" <<EOF
# NRP-1B isolated sshd - managed by scripts/nrp1b, safe to remove
Port $PORT
ListenAddress 127.0.0.1
HostKey $HOST_KEY
PidFile /run/nrp1b-sshd.pid
PasswordAuthentication no
PubkeyAuthentication yes
AuthorizedKeysFile .ssh/authorized_keys
PermitRootLogin no
AllowUsers $USER_NAME
UsePAM no
LogLevel VERBOSE
SyslogFacility AUTH
EOF

echo "[nrp1b] setup: 完成。下一步运行 wsl-start.sh"
