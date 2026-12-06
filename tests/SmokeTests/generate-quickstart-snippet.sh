#!/usr/bin/env bash
set -euo pipefail

# Extracts the README Quickstart C# snippet (between the
# <!-- quickstart-snippet:start/end --> markers) and writes it, with only the
# test attribute (and MSTest's required [TestClass]) added, into a smoke test
# project. This keeps the smoke tests compiling the exact text a customer
# would paste from the README, instead of a hand-copied cousin that can drift.
#
# Usage: generate-quickstart-snippet.sh <nunit|mstest|tunit> <output-file>
#
# Name the output file without a ".g.cs"/".designer.cs"/"generated" name:
# Roslyn treats those as auto-generated and disables nullable annotations
# unless the file has its own #nullable directive, which the README
# snippet doesn't.

if [[ $# -ne 2 ]]; then
  echo "usage: $0 <nunit|mstest|tunit> <output-file>" >&2
  exit 1
fi

framework="$1"
output="$2"
repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
readme="$repo_root/README.md"

between_markers="$(awk '
  /<!-- quickstart-snippet:start -->/ { flag=1; next }
  /<!-- quickstart-snippet:end -->/ { flag=0 }
  flag
' "$readme")"

# Drop the ```csharp fence line and the closing ``` fence line.
snippet="$(printf '%s\n' "$between_markers" | sed '1d;$d')"

if [[ -z "$snippet" ]]; then
  echo "error: could not extract the README Quickstart snippet from $readme" >&2
  echo "error: check the <!-- quickstart-snippet:start/end --> markers are still around the csharp fence" >&2
  exit 1
fi

tmp="$(mktemp)"
trap 'rm -f "$tmp"' EXIT
printf '%s\n' "$snippet" > "$tmp"

case "$framework" in
  nunit)
    sed -i 's/\[Fact\]/[Test]/' "$tmp"
    ;;
  mstest)
    sed -i 's/\[Fact\]/[TestMethod]/' "$tmp"
    sed -i '/^public class WeatherServerTests$/i [TestClass]' "$tmp"
    ;;
  tunit)
    sed -i 's/\[Fact\]/[Test]/' "$tmp"
    ;;
  *)
    echo "error: unknown framework '$framework' (expected nunit, mstest or tunit)" >&2
    exit 1
    ;;
esac

if grep -q '\[Fact\]' "$tmp"; then
  echo "error: [Fact] still present after swapping for $framework; the README snippet may have changed shape" >&2
  exit 1
fi

mkdir -p "$(dirname "$output")"
cp "$tmp" "$output"
