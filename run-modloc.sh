#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$SCRIPT_DIR"

if ! command -v dotnet >/dev/null 2>&1; then
  echo "[ModLoc] .NET 10 SDK was not found on your PATH." >&2
  echo "Download it from: https://dotnet.microsoft.com/download/dotnet/10.0" >&2
  echo "See INSTALL.md for full installation instructions." >&2
  exit 1
fi

exec dotnet run --project "src/ModLoc.Cli/ModLoc.Cli.csproj" -c Release -- "$@"
