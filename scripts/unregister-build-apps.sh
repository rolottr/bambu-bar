#!/bin/zsh
# Unregisters build-directory .app bundles from Launch Services and waits until
# `lsregister -dump Bundle` stops reporting them (lsd updates asynchronously on macOS 26).
# Safe to call for paths that were never registered or have already been deleted.
set -euo pipefail

(( $# > 0 )) || exit 0

lsregister=/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister

targets=()
for app in "$@"; do
  [[ -n "$app" ]] || continue
  targets+=("${app%/}")
done
(( ${#targets} > 0 )) || exit 0

unregister_once() {
  local app
  for app in "$@"; do
    [[ -e "$app" ]] && "$lsregister" -R -u "$app" >/dev/null 2>&1 || true
    "$lsregister" -u "$app" >/dev/null 2>&1 || true
  done
}

still_registered() {
  { "$lsregister" -dump Bundle 2>/dev/null || true; } | WANT="$1" awk '
    BEGIN {
      n = split(ENVIRON["WANT"], arr, "\n")
      for (i = 1; i <= n; i++) if (arr[i] != "") want[arr[i]] = 1
    }
    /^path:/ {
      path = $0
      sub(/^path:[[:space:]]+/, "", path)
      sub(/ \(0x[[:xdigit:]]+\)$/, "", path)
      sub(/\/+$/, "", path)
      if (path in want) found[path] = 1
    }
    END {
      for (p in found) print p
    }
  '
}

unregister_once "${targets[@]}"

target_list=$(printf '%s\n' "${targets[@]}")
gc_ran=0
for attempt in 1 2 3 4 5; do
  remaining=("${(@f)$(still_registered "$target_list")}")
  remaining=(${remaining:#})
  (( ${#remaining} == 0 )) && exit 0

  unregister_once "${remaining[@]}"
  if (( ! gc_ran )); then
    for app in "${remaining[@]}"; do
      if [[ ! -e "$app" ]]; then
        "$lsregister" -gc >/dev/null 2>&1 || true
        gc_ran=1
        break
      fi
    done
  fi
  sleep 0.5
done

remaining=("${(@f)$(still_registered "$target_list")}")
remaining=(${remaining:#})
if (( ${#remaining} > 0 )); then
  printf 'warning: Launch Services still reports after retries: %s\n' "${remaining[@]}" >&2
fi
