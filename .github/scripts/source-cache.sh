#!/usr/bin/env bash
set -euo pipefail

if [[ $# != 1 || ( $1 != restore && $1 != save ) ]]; then
    echo 'Usage: source-cache.sh restore|save' >&2
    exit 2
fi

# Keep downloads outside checkout's clean workspace. The build scripts still
# validate every source archive against their pins before use. Never cache
# generated binaries, packages, or credentials here.
cache="${RUNNER_TOOL_CACHE:?}/opentui-source-downloads/v1"
shopt -s nullglob
for path in .build_output/cache .build_output/tree-sitter/sources; do
    source="$cache/$path"
    target="$path"
    if [[ $1 == save ]]; then
        source="$path"
        target="$cache/$path"
    fi
    [[ -d $source ]] || continue
    mkdir -p "$target"
    for archive in "$source"/*.tgz "$source"/*.source "$source"/*.tar.gz "$source"/metadata-*.json; do
        [[ -f $archive && ! -L $archive ]] || continue
        destination="$target/${archive##*/}"
        if [[ $1 == save ]]; then
            # A canceled job must not leave a partial file in the persistent cache.
            temporary=$(mktemp "$target/.download.XXXXXX")
            trap 'rm -f -- "$temporary"' EXIT
            cp --reflink=auto -- "$archive" "$temporary"
            mv -fT -- "$temporary" "$destination"
            trap - EXIT
        else
            cp --reflink=auto -- "$archive" "$destination"
        fi
    done
done
