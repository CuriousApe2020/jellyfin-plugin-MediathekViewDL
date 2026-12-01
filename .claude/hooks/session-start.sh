#!/bin/bash
# SessionStart hook for Claude Code on the web.
#
# The project targets .NET 10 (see global.json). Web containers do not always
# ship a dotnet SDK at all; builds.dotnet.microsoft.com (dotnet-install.sh) is
# blocked by the agent proxy, but Ubuntu's own package mirror is reachable, and
# Ubuntu 24.04 packages the .NET 10 SDK as dotnet-sdk-10.0. That SDK brings the
# matching shared runtimes, so `dotnet test` works without any extra step.
#
# Safe to re-run: every step is skipped when its result is already in place.
set -euo pipefail

# Local checkouts are expected to have a real .NET 10 SDK (see AGENTS.md), so
# leave them alone - this works around a web-container gap, nothing else.
if [ "${CLAUDE_CODE_REMOTE:-}" != "true" ]; then
  exit 0
fi

PROJECT_DIR="${CLAUDE_PROJECT_DIR:-$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)}"

log() { echo "[session-start] $*"; }

# --- .NET 10 SDK -----------------------------------------------------------
if command -v dotnet >/dev/null 2>&1 && dotnet --list-sdks 2>/dev/null | grep -q '^10\.'; then
  log ".NET 10 SDK already available, skipping SDK install"
else
  log "installing dotnet-sdk-10.0 from the Ubuntu package mirror"
  if ! { apt-get update -qq && DEBIAN_FRONTEND=noninteractive apt-get install -y -qq dotnet-sdk-10.0; } >/dev/null 2>&1; then
    log "WARNING: could not install dotnet-sdk-10.0 - 'dotnet build' will not run"
    exit 0
  fi
fi

# --- NuGet packages --------------------------------------------------------
log "restoring NuGet packages"
dotnet restore "$PROJECT_DIR/Jellyfin.Plugin.MediathekViewDL.sln"

# --- Vue frontend ----------------------------------------------------------
# The MSBuild build invokes the Vite build, so node_modules has to exist before
# `dotnet build` runs, not just before `npm test`.
VUE_DIR="$PROJECT_DIR/Jellyfin.Plugin.MediathekViewDL/Configuration/Web/VueJS"
if [ -d "$VUE_DIR" ]; then
  log "installing npm dependencies"
  npm install --prefix "$VUE_DIR" --no-audit --no-fund
fi

log "done"
