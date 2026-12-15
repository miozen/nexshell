#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
version="$(sed -n 's/.*<Version>\([^<]*\)<\/Version>.*/\1/p' win/NexShell.csproj)"
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo 'Invalid project version' >&2; exit 1; }
check() { grep -Fq -- "$2" "$1" || { echo "Version mismatch: $1" >&2; exit 1; }; }
check win/NexShell.csproj "<AssemblyVersion>$version.0</AssemblyVersion>"
check win/NexShell.csproj "<FileVersion>$version.0</FileVersion>"
# UI 从程序集版本动态读取，不再硬编码 0.2.0；确保读取逻辑存在且无旧常量残留。
check win/MainWindow.xaml.cs 'ReadAppVersion()'
check win/MainWindow.xaml.cs 'GetExecutingAssembly().GetName().Version'
if grep -Fq 'const string AppVersion' win/MainWindow.xaml.cs; then
  echo 'Stale hardcoded AppVersion constant found' >&2
  exit 1
fi
check win/installer/NexShell.iss "#define MyAppVersion \"$version\""
check win/installer/package-win.ps1 "[string]\$Version = '$version'"
# release-windows.yml 是禁用的遗留 workflow（if: false），且其 default 不再随发布写回
# （GITHUB_TOKEN 无 workflows 权限，禁止 App 修改 .github/workflows/），故不参与版本对齐。
check win/MainWindow.xaml.cs 'const string repo = "miozen/nexshell"'
# 发布流程：语义版本 patch+1、防重入闸门、独立测试构建 workflow 必须存在。
check .github/workflows/build.yml 'NEXT="$a.$b.$((10#$c + 1))"'
check .github/workflows/build.yml "startsWith(github.event.head_commit.message, 'chore(release):')"
check .github/workflows/build-test.yml 'workflow_dispatch:'
check .github/workflows/build-test.yml 'retention-days: 7'
echo "Windows $version version checks passed (publish bumps patch to $version -> next; test builds use source version)."
