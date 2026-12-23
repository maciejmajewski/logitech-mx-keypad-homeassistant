#!/usr/bin/env bash
# Builds the plugin package and publishes it as a GitHub release.
#
#   bash scripts/release.sh             # tag v<version>, push it, create the release with the .lplug4
#   bash scripts/release.sh --dry-run   # everything except tagging, pushing and publishing
#
# The version comes from package/metadata/LoupedeckPackage.yaml.
# Requires the .NET SDK and logiplugintool, a clean working tree on main that is in sync
# with origin, and the gh CLI logged in.
set -euo pipefail

cd "$(dirname "$0")/.."

dry_run=false
for arg in "$@"; do
  case "$arg" in
    --dry-run) dry_run=true ;;
    *) echo "unknown argument: $arg" >&2; exit 2 ;;
  esac
done

# The .NET installer and `dotnet tool install` put these outside the PATH of
# non-login shells.
PATH="$PATH:/usr/local/share/dotnet:$HOME/.dotnet/tools"
# logiplugintool targets .NET 10; this lets it run on a newer runtime too.
export DOTNET_ROLL_FORWARD=Major DOTNET_NOLOGO=1

for tool in dotnet logiplugintool; do
  if ! command -v "$tool" >/dev/null; then
    echo "$tool not found; see Installation in the README" >&2
    exit 1
  fi
done
if ! $dry_run && ! command -v gh >/dev/null; then
  echo "gh not found; it publishes the release" >&2
  exit 1
fi

version=$(sed -n 's/^version: *//p' package/metadata/LoupedeckPackage.yaml)
name=$(sed -n 's/^name: *//p' package/metadata/LoupedeckPackage.yaml)
tag="v$version"
asset="$name-$version.lplug4"

if ! $dry_run; then
  if [ -n "$(git status --porcelain)" ]; then
    echo "working tree is not clean; commit or stash first" >&2
    exit 1
  fi
  branch=$(git rev-parse --abbrev-ref HEAD)
  if [ "$branch" != "main" ]; then
    echo "releases are cut from main, not $branch" >&2
    exit 1
  fi
  git fetch -q origin main
  if [ "$(git rev-parse HEAD)" != "$(git rev-parse origin/main)" ]; then
    echo "main is not in sync with origin/main; push or pull first" >&2
    exit 1
  fi
  if git rev-parse -q --verify "refs/tags/$tag" >/dev/null || git ls-remote --exit-code --tags origin "$tag" >/dev/null 2>&1; then
    echo "tag $tag already exists; bump the version in LoupedeckPackage.yaml" >&2
    exit 1
  fi
  if gh release view "$tag" >/dev/null 2>&1; then
    echo "release $tag already exists on GitHub" >&2
    exit 1
  fi
fi

echo "==> $name $version: test, build, pack"
dotnet test
rm -rf bin/Release
dotnet build src -c Release
logiplugintool pack ./bin/Release/ "./$asset"
logiplugintool verify "./$asset"
echo "==> packaged $asset ($(du -h "$asset" | cut -f1))"

notes=$(cat <<NOTES
The package is unsigned: the Logi Plugin Service loads it only in developer mode
(\`logiplugintool devmode set true\`). Building from source is the documented way to install;
see the README. To install this package instead, remove a linked development build first
(\`HomeAssistantPlugin.link\` in the Plugin Service's Plugins folder), then double-click
\`$asset\`. Write \`~/.config/logitech-options-plus-home-assistant/config.json\` as described in the
[README](https://github.com/maciejmajewski/logitech-mx-keypad-homeassistant#installation)
and add keys from the Home Assistant groups in Options+.
NOTES
)

if $dry_run; then
  echo "==> dry run: would tag $tag, push it and publish release $tag with $asset"
  exit 0
fi

echo "==> tagging $tag"
git tag -a "$tag" -m "$name $version"
git push -q origin "$tag"

echo "==> publishing release $tag"
gh release create "$tag" "$asset" --title "$name $version" --notes "$notes" --generate-notes
echo "==> done: $(gh release view "$tag" --json url -q .url)"
