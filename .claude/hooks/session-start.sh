#!/bin/bash
# SessionStart hook for Claude Code on the web.
#
# The web containers ship a newer .NET SDK than this repo targets and no .NET 9
# shared runtime at all. `dotnet build` still works (global.json rolls forward),
# but `dotnet test` does not: the test host is a net9.0 app, so it needs
# Microsoft.NETCore.App and Microsoft.AspNetCore.App 9.0.x present, and aborts
# with "You must install or update .NET to run this application" without them.
#
# The usual remedy - dotnet-install.sh - does not work here, because the agent
# proxy denies builds.dotnet.microsoft.com (403 on CONNECT). nuget.org is
# reachable, though, and Microsoft ships the very same shared-framework files as
# the Microsoft.*.App.Runtime.linux-x64 packages, so this fetches those and
# unpacks them into the SDK's shared-framework directory.
#
# Safe to re-run: every step is skipped when its result is already in place.
set -euo pipefail

# Local checkouts are expected to have a real .NET 9 SDK (see AGENTS.md), so
# leave them alone - this works around a web-container gap, nothing else.
if [ "${CLAUDE_CODE_REMOTE:-}" != "true" ]; then
  exit 0
fi

PROJECT_DIR="${CLAUDE_PROJECT_DIR:-$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)}"

# Patch level of the .NET 9 shared runtime to install. Any 9.0.x satisfies the
# net9.0 test host's 9.0.0 floor; this is pinned so sessions are reproducible.
DOTNET9_VERSION="${DOTNET9_VERSION:-9.0.19}"

log() { echo "[session-start] $*"; }

install_shared_runtime() {
  local pkg="$1" name="$2" dest_root="$3"
  local dest="$dest_root/$name/$DOTNET9_VERSION"

  if [ -d "$dest" ]; then
    log "$name $DOTNET9_VERSION already present, skipping"
    return 0
  fi

  local lower tmp
  lower="$(echo "$pkg" | tr '[:upper:]' '[:lower:]')"
  tmp="$(mktemp -d)"

  log "fetching $pkg $DOTNET9_VERSION from nuget.org"
  if ! curl -fsSL --retry 3 --retry-delay 2 \
      "https://api.nuget.org/v3-flatcontainer/$lower/$DOTNET9_VERSION/$lower.$DOTNET9_VERSION.nupkg" \
      -o "$tmp/pkg.nupkg"; then
    log "WARNING: could not download $pkg - 'dotnet test' may not run"
    rm -rf "$tmp"
    return 0
  fi

  unzip -q "$tmp/pkg.nupkg" -d "$tmp/x"

  # Unpack into a staging dir first, then move into place in one step, so an
  # interrupted run cannot leave a half-populated framework directory behind
  # (which would look "already present" to the next run).
  mkdir -p "$tmp/stage"
  cp -r "$tmp/x/runtimes/linux-x64/lib/net9.0/." "$tmp/stage/"
  if [ -d "$tmp/x/runtimes/linux-x64/native" ]; then
    cp -r "$tmp/x/runtimes/linux-x64/native/." "$tmp/stage/"
  fi

  mkdir -p "$dest_root/$name"
  mv "$tmp/stage" "$dest"
  rm -rf "$tmp"
  log "installed $name $DOTNET9_VERSION"
}

# --- .NET 9 shared runtime -------------------------------------------------
if command -v dotnet >/dev/null 2>&1; then
  if dotnet --list-runtimes 2>/dev/null | grep -q '^Microsoft.NETCore.App 9\.'; then
    log ".NET 9 runtime already available, skipping runtime install"
  else
    DOTNET_BIN="$(readlink -f "$(command -v dotnet)")"
    SHARED_ROOT="$(dirname "$DOTNET_BIN")/shared"

    if [ -w "$(dirname "$SHARED_ROOT")" ] || [ -w "$SHARED_ROOT" ]; then
      install_shared_runtime "Microsoft.NETCore.App.Runtime.linux-x64" "Microsoft.NETCore.App" "$SHARED_ROOT"
      install_shared_runtime "Microsoft.AspNetCore.App.Runtime.linux-x64" "Microsoft.AspNetCore.App" "$SHARED_ROOT"
    else
      log "WARNING: $SHARED_ROOT is not writable - skipping .NET 9 runtime install"
    fi
  fi
else
  log "WARNING: dotnet not on PATH - skipping .NET setup"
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
