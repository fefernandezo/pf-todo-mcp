#!/bin/bash
# PreToolUse(Bash) gate: before `git commit` or `git push`, require a green `dotnet test`
# (which also builds). Exit 2 blocks the tool call and feeds stderr back to Claude.
#   - only fires for git commit / git push;
#   - skips when the change touches no .NET-relevant file;
#   - caches the git tree that last passed, so commit-then-push of the same tree runs once.
# Bypass (humans only, e.g. a docs-only emergency): PFTODO_SKIP_GATE=1.
set -uo pipefail

input="$(cat)"
cmd="$(printf '%s' "$input" | python3 -c 'import json,sys; print(json.load(sys.stdin).get("tool_input",{}).get("command",""))' 2>/dev/null)"

git_re='(^|[;&|[:space:]])git([[:space:]]+-C[[:space:]]+[^[:space:]]+)?([[:space:]]+-c[[:space:]]+[^[:space:]]+)*[[:space:]]+'
if ! printf '%s' "$cmd" | grep -qE "${git_re}(commit|push)([[:space:]]|$)"; then
  exit 0
fi
[ "${PFTODO_SKIP_GATE:-}" = "1" ] && exit 0

root="${CLAUDE_PROJECT_DIR:-$(git rev-parse --show-toplevel 2>/dev/null)}"
cd "$root" || exit 0

if printf '%s' "$cmd" | grep -qE "${git_re}commit([[:space:]]|$)"; then
  # The hook runs before the whole command, so with `git add ... && git commit` or `commit -a`
  # judge the working tree; otherwise judge what is staged.
  if printf '%s' "$cmd" | grep -qE "[[:space:]]-[a-zA-Z]*a([[:space:]]|$)|${git_re}add([[:space:]]|$)"; then
    changed="$(git diff --name-only HEAD 2>/dev/null; git ls-files --others --exclude-standard 2>/dev/null)"
    scratch="$(mktemp)"
    cp "$(git rev-parse --git-dir)/index" "$scratch" 2>/dev/null
    GIT_INDEX_FILE="$scratch" git add -A >/dev/null 2>&1
    tree="$(GIT_INDEX_FILE="$scratch" git write-tree 2>/dev/null)"
    rm -f "$scratch"
  else
    changed="$(git diff --cached --name-only 2>/dev/null)"
    tree="$(git write-tree 2>/dev/null)"
  fi
else
  base="$(git rev-parse -q --verify '@{upstream}' 2>/dev/null || git merge-base HEAD origin/main 2>/dev/null)"
  changed="$(git diff --name-only "${base:-HEAD~1}" HEAD 2>/dev/null)"
  tree="$(git rev-parse 'HEAD^{tree}' 2>/dev/null)"
fi

if ! printf '%s\n' "$changed" | grep -E '^(src|tests)/|^(global\.json|PfTodoMcp\.slnx|Directory\..*)$' \
     | grep -qE '\.(cs|csproj|props|targets|slnx|json)$'; then
  exit 0
fi

stamp="$(git rev-parse --git-dir)/pftodo-gate-ok"
if [ -n "$tree" ] && [ -f "$stamp" ] && grep -qx "$tree" "$stamp"; then
  exit 0
fi

export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
log="$(mktemp)"
if ! dotnet test >"$log" 2>&1; then
  {
    echo "BLOCKED by .claude/hooks/pre-commit-gate.sh: dotnet test failed. Fix it (never skip or disable tests)."
    grep -E ' error |failed|Failed|total:|succeeded:' "$log" | sort -u | head -40
  } >&2
  rm -f "$log"; exit 2
fi
rm -f "$log"
[ -n "$tree" ] && echo "$tree" >>"$stamp"
exit 0
