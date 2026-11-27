#!/usr/bin/env bash
# Builds the RavenCommander .deb and .rpm packages into artifacts/packages/.
#
# Versioning: Nerdbank.GitVersioning, version.json holds "<year>.<month>" (e.g. 26.10) and the git
# height becomes the patch number (26.10.0, 26.10.1, ...). When the month changes, version.json is
# updated to the current year/month first (commit it so the next builds count from there).
#
# After packaging, tools/check-gnome-integration.sh checks the new package in a headless GNOME Shell (menu
# entry, icon, window-to-launcher match); an integration error fails the build. It is skipped (with a
# warning) where it cannot run: no gnome-shell, or a package for another architecture.
#
# Usage: [ARCH=arm64] packaging/build-packages.sh [--no-bump] [--skip-tests] [--skip-gnome-check] [deb|rpm ...]
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="$ROOT/artifacts/packages"
STAGE="$ROOT/artifacts/stage"
TOOLS="$ROOT/artifacts/tools"
NFPM_VERSION=2.49.0
NFPM_SHA256=2afaa5ffb5e3493402e31e7c67a5a1fb42133e3f66fc315ca0051934125561c7

bump=true
tests=true
gnome_check=true
arch="${ARCH:-amd64}"   # amd64 or arm64 (ARCH=arm64 builds the linux-arm64 package)
formats=()
for arg in "$@"; do
    case "$arg" in
        --no-bump) bump=false ;;
        --skip-tests) tests=false ;;
        --skip-gnome-check) gnome_check=false ;;
        deb|rpm) formats+=("$arg") ;;
        *) echo "Usage: $0 [--no-bump] [--skip-tests] [--skip-gnome-check] [deb|rpm ...]" >&2; exit 2 ;;
    esac
done
[[ ${#formats[@]} -gt 0 ]] || formats=(deb rpm)

cd "$ROOT"
dotnet tool restore >/dev/null

# ── version ──
expected="$(date +%y).$(date +%-m)"
current="$(sed -n 's/^ *"version": *"\([^"]*\)".*/\1/p' version.json)"
if [[ "$current" != "$expected" ]]; then
    if $bump; then
        # Not "nbgv set-version": that rewrites version.json and drops the other settings.
        sed -i "s/^\( *\"version\": *\"\)[^\"]*\"/\1$expected\"/" version.json
        echo "version.json: $current -> $expected (commit this change)"
    else
        echo "warning: version.json is $current, current month would be $expected" >&2
    fi
fi

if ! version="$(dotnet nbgv get-version -v SimpleVersion 2>/dev/null)"; then
    # no commit yet: NBGV has no height to count
    version="$expected.0"
    prerelease="nocommit"
elif [[ "$(dotnet nbgv get-version -v PublicRelease)" != "True" ]]; then
    # Builds outside the main branch / release tags sort before the release of the same version.
    prerelease="g$(dotnet nbgv get-version -v GitCommitIdShort)"
else
    prerelease=""
fi
echo "RavenCommander version: $version${prerelease:+~$prerelease}"

case "$arch" in
    amd64) rid=linux-x64 ;;
    arm64) rid=linux-arm64 ;;
    *) echo "ARCH must be amd64 or arm64" >&2; exit 2 ;;
esac

# ── build ──
if $tests; then
    dotnet test "$ROOT/RavenCommander.slnx" -c Release
fi

rm -rf "$STAGE"
mkdir -p "$STAGE" "$OUT"
dotnet publish "$ROOT/src/RavenCommander.Desktop/RavenCommander.Desktop.csproj" \
    -c Release -r "$rid" --self-contained true -o "$STAGE/app"
find "$STAGE/app" -name '*.pdb' -delete
# GUI apps only:
sed "s|@BIN@|/usr/bin/ravencommander|" "$ROOT/packaging/ravencommander.desktop" > "$STAGE/ravencommander.desktop"
# A umask of 002 would otherwise ship group-writable files.
chmod -R a+rX,go-w "$STAGE" "$ROOT/packaging/icons" "$ROOT/licenses" "$ROOT/THIRD_PARTY_NOTICES.md" "$ROOT/LICENSE"

# ── nfpm (single static binary, builds both formats without dpkg/rpmbuild) ──
nfpm="$(command -v nfpm || true)"
if [[ -z "$nfpm" ]]; then
    nfpm="$TOOLS/nfpm-$NFPM_VERSION/nfpm"
    if [[ ! -x "$nfpm" ]]; then
        archive="$TOOLS/nfpm_${NFPM_VERSION}_Linux_x86_64.tar.gz"
        mkdir -p "$(dirname "$nfpm")"
        curl -fsSL -o "$archive" \
            "https://github.com/goreleaser/nfpm/releases/download/v$NFPM_VERSION/nfpm_${NFPM_VERSION}_Linux_x86_64.tar.gz"
        echo "$NFPM_SHA256  $archive" | sha256sum -c --quiet -
        tar -xzf "$archive" -C "$(dirname "$nfpm")" nfpm
        rm "$archive"
    fi
fi

export RAVENCOMMANDER_VERSION="$version" RAVENCOMMANDER_PRERELEASE="$prerelease" RAVENCOMMANDER_ARCH="$arch"
for format in "${formats[@]}"; do
    rm -f "$OUT"/ravencommander*"$arch"*."$format" "$OUT"/ravencommander*"$( [[ $arch == amd64 ]] && echo x86_64 || echo aarch64 )"*."$format"
    "$nfpm" package --config "$ROOT/packaging/nfpm.yaml" --packager "$format" --target "$OUT/"
done
ls -1 "$OUT"

# ── GNOME integration check of the fresh package ──
if $gnome_check; then
    # Prefer the .deb of this build (dpkg-deb unpacks it everywhere); the .rpm has the same contents (one nfpm.yaml).
    if [[ " ${formats[*]} " == *" deb "* ]]; then
        check_pkg="$(ls -t "$OUT"/ravencommander*_"$arch".deb 2>/dev/null | head -n 1 || true)"
    else
        check_pkg="$(ls -t "$OUT"/ravencommander*."$( [[ $arch == amd64 ]] && echo x86_64 || echo aarch64 )".rpm 2>/dev/null | head -n 1 || true)"
    fi
    echo "GNOME integration check: $(basename "$check_pkg")"
    set +e
    "$ROOT/tools/check-gnome-integration.sh" "$check_pkg"
    rc=$?
    set -e
    case $rc in
        0) ;;
        77) echo "warning: GNOME integration check skipped (see SKIP above)" >&2 ;;
        *) echo "error: the package fails the GNOME integration check; fix it or pass --skip-gnome-check" >&2; exit 1 ;;
    esac
fi
