#!/usr/bin/env bash
# The linters, as scripts/check.sh and CI's lint job run them: each prints one line, and the
# script fails if any found something. A linter whose pinned binary is not here is skipped with
# a note (scripts/fetch-lint-tools.sh fetches them; this script never downloads).
#   scripts/lint.sh          check
#   scripts/lint.sh --fix    apply the formatters' changes and the safe fixes first
set -uo pipefail
source "$(dirname "$0")/env.sh"
source "$root/scripts/lint-tools.sh"
cd "$root" || exit 1
fix=0
[ "${1:-}" = --fix ] && fix=1
failed=()
# run NAME CMD...: CMD's output only when it fails, and its time.
run() {
    local name=$1 out lines status=0 start=$SECONDS
    shift
    out=$("$@" 2>&1) || status=$?
    if [ $status -eq 0 ]; then
        echo "lint $name: ok ($((SECONDS - start)) s)"
    else
        echo "lint $name: failed ($((SECONDS - start)) s)"
        mapfile -t lines <<< "$out"
        printf '  %s\n' "${lines[@]:0:60}"
        failed+=("$name")
    fi
}
skip() { echo "lint $1 skipped: no $2 (scripts/fetch-lint-tools.sh)"; }

# C# whitespace (.editorconfig): indentation, line ends, final newlines, trailing whitespace,
# spacing; not in out/ or .claude/ (worktrees). src/ThirdParty keeps the form it comes in, and
# generated sources are skipped.
if dotnet --version > /dev/null 2>&1; then
    [ $fix -eq 0 ] || dotnet format whitespace --folder --exclude src/ThirdParty out .claude -v q
    run format dotnet format whitespace --folder --exclude src/ThirdParty out .claude --verify-no-changes -v q
else
    echo "lint format skipped: no .NET SDK for global.json ($(dotnet --version 2>&1 | head -1))"
fi

mapfile -t shell_files < <(git ls-files '*.sh')
if [ -x "$shellcheck_bin" ]; then
    run shellcheck "$shellcheck_bin" -f gcc "${shell_files[@]}"
else
    skip shellcheck "$shellcheck_bin"
fi

# ruff (ruff.toml): its lint rules, and its formatter.
if [ -x "$ruff_bin" ]; then
    [ $fix -eq 0 ] || { "$ruff_bin" format -q .; "$ruff_bin" check -q --fix . || true; }
    run ruff "$ruff_bin" check --output-format concise .
    run ruff-format "$ruff_bin" format --check .
else
    skip ruff "$ruff_bin"
fi

# actionlint on .github/workflows, with the pinned shellcheck on their run: scripts (and
# .shellcheckrc's SC2012, which a script on standard input does not read).
if [ -x "$actionlint_bin" ]; then
    sc=()
    [ -x "$shellcheck_bin" ] && sc=(-shellcheck "$shellcheck_bin")
    run actionlint env SHELLCHECK_OPTS="-e SC2012" "$actionlint_bin" -no-color "${sc[@]}"
else
    skip actionlint "$actionlint_bin"
fi

# The README translations, made from the current README.md (docs/DEVELOPMENT.md).
run readme-translations "$root/scripts/check-readme-translations.sh"

[ ${#failed[@]} -eq 0 ] || { echo "lint failed: ${failed[*]}"; exit 1; }
