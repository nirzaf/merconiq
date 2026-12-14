#!/bin/sh
set -eu
counters=$(grep -E '<Counters[[:space:]]' "$1")
[ "$(printf '%s\n' "$counters" | wc -l | tr -d '[:space:]')" = 1 ]
value() {
  result=$(printf '%s\n' "$counters" | sed -n "s/.*[[:space:]]$1=\"\([0-9][0-9]*\)\".*/\1/p")
  [ -n "$result" ] || return 1
  printf '%s\n' "$result"
}
total=$(value total)
[ "$total" -ge 24 ]
[ "$(value executed)" -eq "$total" ]
[ "$(value passed)" -eq "$total" ]
for failure in failed error timeout aborted inconclusive passedButRunAborted notRunnable notExecuted disconnected; do
  [ "$(value "$failure")" -eq 0 ]
done
printf 'All %s forecast cases passed; minimum baseline is 24.\n' "$total"
