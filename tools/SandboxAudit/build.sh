#!/usr/bin/env bash
# Builds tools/SandboxAudit/SandboxAudit.dll (the sandbox's preference and integration audit,
# docs/SANDBOX.md) with the Visual Studio C++ build tools on the Windows side, into DEST.
#   tools/SandboxAudit/build.sh DEST_DIR
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
dest="$1"
win_temp="$(cd /mnt/c && cmd.exe /c 'echo %TEMP%' 2>/dev/null | tr -d '\r')"
stage="$(wslpath "$win_temp")/oni-sandbox-audit-$$"
rm -rf "$stage"; mkdir -p "$stage"
trap 'rm -rf "$stage"' EXIT
cp "$here/audit.cpp" "$here/build.cmd" "$stage/"
(cd "$stage" && cmd.exe /c build.cmd 2>&1 | tr -d '\r') || true
[ -f "$stage/SandboxAudit.dll" ] || { echo "SandboxAudit: the build failed" >&2; exit 1; }
cp "$stage/SandboxAudit.dll" "$dest/"
