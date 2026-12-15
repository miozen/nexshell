#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
version="$(sed -n 's/.*<Version>\([^<]*\)<\/Version>.*/\1/p' win/NexShell.csproj)"
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo 'Invalid project version' >&2; exit 1; }
major_minor="${version%.*}"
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
check .github/workflows/release-windows.yml "default: '$version'"
check win/MainWindow.xaml.cs 'const string repo = "miozen/nexshell"'
check .github/workflows/build.yml 'GITHUB_RUN_NUMBER'
check .github/workflows/build.yml "MAJOR_MINOR=\"\${RAW%.*}\""
echo "Windows $version base version checks passed (CI builds $major_minor.<run_number>)."
