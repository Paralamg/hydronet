#!/usr/bin/env bash
# Prints identifiers quoted in src/*/DESIGN.md that no C# file contains, and broken relative links.
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"

status=0
for doc in src/*/DESIGN.md; do
  while IFS= read -r name; do
    if ! git grep --untracked -qwF -e "$name" -- '*.cs'; then
      echo "$doc: $name not found"
      status=1
    fi
  done < <(grep -oE '`[A-Z][A-Za-z0-9_.]+`' "$doc" | tr -d '`' | sed 's/.*\.//' | sort -u)

  while IFS= read -r link; do
    if [[ ! -e "$(dirname "$doc")/$link" ]]; then
      echo "$doc: broken link $link"
      status=1
    fi
  done < <(grep -oE '\]\([^)#]+\)' "$doc" | sed -E 's/^\]\(//; s/\)$//' | grep -v '^http' | sort -u)
done
exit $status
