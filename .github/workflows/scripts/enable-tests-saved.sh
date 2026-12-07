#!/usr/bin/env bash
# Reports whether Enable Tests persisted STREAM_TESTS_ENABLED before the editor aborted.
#
# Unity can exit 134 during batchmode quit after the define method has returned.
# When the symbol is already in ProjectSettings, another editor launch is wasted
# and can hit the same shutdown abort. Missing symbol means the write did not land.
set -euo pipefail

settings="${1:-ProjectSettings/ProjectSettings.asset}"
saved=false

if [ -f "${settings}" ] && grep -q 'STREAM_TESTS_ENABLED' "${settings}"; then
  saved=true
  echo "STREAM_TESTS_ENABLED is in ${settings}. Continuing without another editor launch."
else
  echo "STREAM_TESTS_ENABLED was not written to ${settings}."
fi

if [ -n "${GITHUB_OUTPUT:-}" ]; then
  echo "saved=${saved}" >> "${GITHUB_OUTPUT}"
fi
