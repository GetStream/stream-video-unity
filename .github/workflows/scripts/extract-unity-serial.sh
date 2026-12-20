#!/usr/bin/env bash
# unity-builder v4.8.2 reads the serial embedded in a personal .ulf
# (<DeveloperData Value="..."/>, base64, skip 4 leading bytes) and activates
# with -serial. game-ci/cli, which unity-builder v6 and unity-test-runner
# v4.4.0 shell out to, loads that .ulf as a file instead. The file is bound
# to the machine that created it, so a hosted runner gets "Machine bindings
# don't match" and the CLI falls back to email/password Personal activation.
# That fallback assigns no seat on Unity 2021.3.
#
# Export the same serial v4 used. Once UNITY_SERIAL, UNITY_EMAIL, and
# UNITY_PASSWORD are all set, the CLI selects serial activation. Its Ubuntu
# entrypoint randomizes the container machine id when the serial starts with F.
set -euo pipefail

if [ -z "${UNITY_LICENSE:-}" ]; then
  echo "::error::UNITY_LICENSE is empty."
  exit 1
fi

if [ -z "${GITHUB_ENV:-}" ]; then
  echo "::error::GITHUB_ENV is empty."
  exit 1
fi

serial="$(
  UNITY_LICENSE="$UNITY_LICENSE" python3 - <<'PY'
import base64
import os
import sys

license_text = os.environ.get("UNITY_LICENSE", "")
start_key = '<DeveloperData Value="'
end_key = '"/>'
start = license_text.find(start_key)
if start < 0:
    sys.stderr.write("UNITY_LICENSE has no DeveloperData serial.\n")
    sys.exit(1)
start += len(start_key)
end = license_text.find(end_key, start)
if end < 0:
    sys.stderr.write("UNITY_LICENSE DeveloperData value is truncated.\n")
    sys.exit(1)

# Same transform as unity-builder v4 BuildParameters.getSerialFromLicenseFile:
# base64-decode, interpret as binary/latin1, drop the 4-byte header.
decoded = base64.b64decode(license_text[start:end], validate=True).decode("latin1")
if len(decoded) <= 4:
    sys.stderr.write("UNITY_LICENSE DeveloperData value is too short to contain a serial.\n")
    sys.exit(1)
sys.stdout.write(decoded[4:])
PY
)"

if ! [[ "$serial" =~ ^[A-Za-z0-9-]{20,40}$ ]]; then
  echo "::error::Extracted Unity serial has an unexpected shape (length ${#serial})."
  exit 1
fi

# Register the mask before the value is written anywhere else.
echo "::add-mask::${serial}"
if [ "${#serial}" -ge 4 ]; then
  # ${var%????} is the last-4 trim that works on the Bash 3.2 still shipped on macOS.
  echo "::add-mask::${serial%????}XXXX"
fi

{
  echo "UNITY_SERIAL<<__UNITY_SERIAL__"
  echo "$serial"
  echo "__UNITY_SERIAL__"
} >> "$GITHUB_ENV"

echo "Exported UNITY serial from the license file (length ${#serial})."
