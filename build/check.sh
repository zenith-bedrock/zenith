#!/usr/bin/env sh
# Builds the solution and, only if the build succeeded, runs the tests (ADR §223).
#
# A build error stops here, so a stale test assembly is never run: `dotnet test --no-build` after a failed build silently tests the
# last good build. By default it runs the fast loop (no Integration or Timing tests, ADR §199); --full runs everything.
#
#   build/check.sh                       build, then the fast tests
#   build/check.sh --full                build, then every test
#   build/check.sh --filter "FullyQualifiedName~Totem"
#   build/check.sh --max-cpu 2           a loaded machine: fewer build nodes
set -u
cd "$(dirname "$0")/.." || exit 1

full=0
filter=""
maxcpu=""
while [ $# -gt 0 ]; do
  case "$1" in
    --full) full=1 ;;
    --filter) shift; filter="${1:-}" ;;
    --max-cpu) shift; maxcpu="${1:-}" ;;
    *) echo "unknown option: $1" >&2; exit 2 ;;
  esac
  shift
done

if [ -n "$maxcpu" ]; then
  dotnet build zenith.sln -c Release --nologo -v q "-m:$maxcpu"
else
  dotnet build zenith.sln -c Release --nologo -v q
fi
status=$?
if [ $status -ne 0 ]; then
  echo "Build failed: no tests were run." >&2
  exit $status
fi

if [ -n "$filter" ]; then
  exec dotnet test zenith.sln -c Release --nologo --no-build --filter "$filter"
elif [ $full -eq 1 ]; then
  exec dotnet test zenith.sln -c Release --nologo --no-build
else
  exec dotnet test zenith.sln -c Release --nologo --no-build --filter "Category!=Integration&Category!=Timing"
fi
