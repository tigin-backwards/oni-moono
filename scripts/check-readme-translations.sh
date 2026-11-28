#!/usr/bin/env bash
# Fails when a README translation (README.CODE.md) was translated from another README.md than
# the current one. Each translation's first line names the git blob of the README.md it was
# translated from:
#   <!-- translated from README.md blob SHA -->
# where SHA is `git hash-object README.md`. A content hash needs no history, so this works in
# CI's shallow clones and survives rebases and history rewrites; the old blob still lets
# `git cat-file -p SHA` show the English a translation was made from.
set -uo pipefail
cd "$(dirname "$0")/.." || exit 1
current=$(git hash-object README.md) || exit 1
stale=()
unmarked=()
shopt -s nullglob
for f in README.*.md; do
    marker=$(head -n 1 "$f")
    if [[ $marker =~ ^\<\!--\ translated\ from\ README\.md\ blob\ ([0-9a-f]{40})\ --\>$ ]]; then
        [ "${BASH_REMATCH[1]}" = "$current" ] || stale+=("$f ${BASH_REMATCH[1]}")
    else
        unmarked+=("$f")
    fi
done
[ ${#stale[@]} -eq 0 ] && [ ${#unmarked[@]} -eq 0 ] && exit 0
if [ ${#stale[@]} -gt 0 ]; then
    echo "README.md changed since these translations were made from it:"
    for s in "${stale[@]}"; do
        echo "  ${s% *}, translated from blob ${s#* }"
    done
    echo "Translate the change into each (git cat-file -p BLOB | diff -u - README.md shows it), then"
fi
if [ ${#unmarked[@]} -gt 0 ]; then
    echo "These translations have no 'translated from' first line: ${unmarked[*]}"
    echo "Translate README.md into each, then"
fi
echo "set its first line to: <!-- translated from README.md blob $current -->"
echo "(docs/DEVELOPMENT.md, \"README translations\")"
exit 1
