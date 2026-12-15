#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
version="$(sed -n 's/.*<Version>\([^<]*\)<\/Version>.*/\1/p' win/NexShell.csproj)"
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo 'Invalid project version' >&2; exit 1; }
check() { grep -Fq -- "$2" "$1" || { echo "Version mismatch: $1" >&2; exit 1; }; }
check win/NexShell.csproj "<AssemblyVersion>$version.0</AssemblyVersion>"
check win/NexShell.csproj "<FileVersion>$version.0</FileVersion>"
check win/MainWindow.xaml.cs "AppVersion = \"$version\""
check win/installer/NexShell.iss "#define MyAppVersion \"$version\""
check win/installer/package-win.ps1 "[string]\$Version = '$version'"
check .github/workflows/release-windows.yml "default: '$version'"
check win/MainWindow.xaml.cs 'const string repo = "miozen/nexshell"'
check .github/workflows/build.yml 'GITHUB_RUN_NUMBER'
echo "Windows $version base version checks passed (CI appends build number)."
