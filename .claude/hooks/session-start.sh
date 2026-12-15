#!/bin/bash
# SessionStart hook: provision the .NET 11 SDK so build/test work in Claude Code on the web
# (the container is ephemeral and starts without dotnet). Best effort: never fails the session.
set -uo pipefail

# Only run in remote (Claude Code on the web) sessions.
if [ "${CLAUDE_CODE_REMOTE:-}" != "true" ]; then
  exit 0
fi

if [ -n "${CLAUDE_ENV_FILE:-}" ]; then
  {
    echo 'export DOTNET_CLI_TELEMETRY_OPTOUT=1'
    echo 'export DOTNET_NOLOGO=1'
  } >> "$CLAUDE_ENV_FILE"
fi

has_sdk11() { command -v dotnet >/dev/null 2>&1 && dotnet --list-sdks 2>/dev/null | grep -qE '^11\.'; }

if has_sdk11; then
  echo "[session-start] .NET SDK already present: $(dotnet --list-sdks | tr '\n' ' ')"
  exit 0
fi

SUDO=""
[ "$(id -u)" -ne 0 ] && SUDO="sudo"
export DEBIAN_FRONTEND=noninteractive

# 1) apt (Ubuntu or Microsoft feed), when the package is available there.
echo "[session-start] trying apt-get install dotnet-sdk-11.0..."
$SUDO apt-get update -y >/dev/null 2>&1 || true
if $SUDO apt-get install -y dotnet-sdk-11.0 >/dev/null 2>&1 && has_sdk11; then
  echo "[session-start] .NET SDK ready (apt): $(dotnet --version)"
  exit 0
fi

# 2) Copy the SDK out of the official image (builds.dotnet.microsoft.com may be blocked by the proxy).
if command -v docker >/dev/null 2>&1; then
  if ! docker info >/dev/null 2>&1 && command -v dockerd >/dev/null 2>&1; then
    ($SUDO dockerd >/tmp/dockerd.log 2>&1 &) ; sleep 5
  fi
  echo "[session-start] copying the SDK from mcr.microsoft.com/dotnet/sdk:11.0..."
  if docker pull -q mcr.microsoft.com/dotnet/sdk:11.0 >/dev/null 2>&1; then
    cid="$(docker create mcr.microsoft.com/dotnet/sdk:11.0)"
    $SUDO rm -rf /opt/dotnet && $SUDO docker cp "$cid:/usr/share/dotnet" /opt/dotnet
    docker rm "$cid" >/dev/null 2>&1
    $SUDO ln -sf /opt/dotnet/dotnet /usr/local/bin/dotnet
    if has_sdk11; then
      [ -n "${CLAUDE_ENV_FILE:-}" ] && echo 'export DOTNET_ROOT=/opt/dotnet' >> "$CLAUDE_ENV_FILE"
      echo "[session-start] .NET SDK ready (image): $(dotnet --version)"
      exit 0
    fi
  fi
fi

echo "[session-start] WARNING: could not install the .NET 11 SDK; dotnet build/test will not work in this session." >&2
exit 0
