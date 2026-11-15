#!/usr/bin/env bash
# Reproducible build: restore, build (warnings as errors), test, publish a self-contained linux package.
set -euo pipefail
cd "$(dirname "$0")"
RID="${RID:-linux-x64}"
CONFIG="${CONFIG:-Release}"
export CI=true DOTNET_CLI_TELEMETRY_OPTOUT=1

dotnet restore RavenCommander.slnx
dotnet build RavenCommander.slnx -c "$CONFIG" --no-restore -warnaserror
dotnet test RavenCommander.slnx -c "$CONFIG" --no-build
# every requirement of plan.md has marked code and tests (writes docs/parity/README.md)
python3 tools/parity-report.py --check
if [[ "${1:-}" == "packages" ]]; then
  packaging/build-packages.sh --skip-tests --no-bump
fi
if [[ "${1:-}" == "publish" ]]; then
  dotnet publish src/RavenCommander.Desktop -c "$CONFIG" -r "$RID" --self-contained -o "artifacts/publish/$RID"
  echo "Published to artifacts/publish/$RID"
fi
