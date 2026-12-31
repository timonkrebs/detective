#!/usr/bin/env bash
# Builds all projects and runs the tests, on any platform and in CI. That includes
# the WPF app: it runs on Windows only, but compiles everywhere.
set -euo pipefail
cd "$(dirname "$0")"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

projects=(
  src/Detective.Core
  src/Detective.ViewModels
  src/Detective.Mcp
  src/Detective.Api
  src/Detective.Cli
  src/Detective.Wpf
  test/Detective.Tests
)

for p in "${projects[@]}"; do
  echo "==> building $p"
  dotnet build "$p" -c Release --nologo
done

echo "==> running tests"
dotnet test test/Detective.Tests -c Release --nologo

echo
echo "Build OK."
