#!/usr/bin/env bash
# TEMPORARY: runs ModelContextProtocol.Tests repeatedly to measure the flaky stdio failures.
# Inputs (env): MODE (targeted|fullsuite), VARIANT (fixed|baseline), CONFIGURATION, TFMS (space-separated),
# DURATION_MIN, DUMP_TYPE (mini|none). Results go to artifacts/loop.
set -u

out="artifacts/loop"
mkdir -p "$out"
summary="$out/summary.txt"

targeted='FullyQualifiedName~StdioClientTransportTests|FullyQualifiedName~ConnectConcurrently_Stdio'
if [ "$MODE" = "targeted" ]; then
  filter="$targeted"
  # The baseline has the old product code, so the new framing tests would fail on every run there.
  [ "$VARIANT" = "fixed" ] && filter="$filter|FullyQualifiedName~StreamTransportFramingTests"
else
  filter='(Execution!=Manual)'
  [ "$VARIANT" = "baseline" ] && filter='(Execution!=Manual)&FullyQualifiedName!~StreamTransportFramingTests'
fi

end=$(( $(date +%s) + DURATION_MIN * 60 ))
runs=0; failed_runs=0; i=0
echo "mode=$MODE variant=$VARIANT configuration=$CONFIGURATION tfms='$TFMS' duration=${DURATION_MIN}m filter='$filter'" | tee "$summary"

while [ "$(date +%s)" -lt "$end" ]; do
  i=$((i + 1))
  for tfm in $TFMS; do
    dir="$out/$i-$tfm"
    start=$(date +%s)
    dotnet test tests/ModelContextProtocol.Tests --no-build --configuration "$CONFIGURATION" --framework "$tfm" \
      --filter "$filter" \
      --blame-hang --blame-hang-timeout 3m --blame-hang-dump-type "$DUMP_TYPE" --blame-crash \
      --logger "trx;LogFileName=results.trx" --results-directory "$dir" > "$dir.log" 2>&1
    code=$?
    runs=$((runs + 1))
    secs=$(( $(date +%s) - start ))
    if [ $code -eq 0 ]; then
      echo "iteration $i $tfm: passed (${secs}s)" >> "$summary"
      # Keep only failing runs' outputs, so the artifact stays small.
      rm -rf "$dir" "$dir.log"
    else
      failed_runs=$((failed_runs + 1))
      names=$(grep -ho 'testName="[^"]*"[^>]*outcome="Failed"' "$dir"/*.trx 2>/dev/null | sed -E 's/testName="([^"]*)".*/\1/' | sort -u | tr '\n' ';')
      hang=$(grep -iE "aborted|hang" "$dir.log" | head -3 | tr '\n' ' ')
      echo "iteration $i $tfm: FAILED exit=$code (${secs}s) failed=[${names}] ${hang}" | tee -a "$summary"
    fi
  done
done

echo "TOTAL runs=$runs failed_runs=$failed_runs" | tee -a "$summary"
{
  echo "### $MODE / $VARIANT / $CONFIGURATION / ${RUNNER_OS:-local}"
  echo
  echo "Runs: $runs, failed runs: $failed_runs"
  echo
  echo '```'
  grep -E "FAILED|TOTAL" "$summary" | head -50
  echo '```'
} >> "${GITHUB_STEP_SUMMARY:-/dev/null}"
exit 0
