#!/usr/bin/env bash
# Puts the packed update files on a GitHub release, also when an earlier try stopped half way.
#   build/ci/upload_release.sh <repo owner/name> <token> <tag> <channel> <folder> [<commit for a new tag>]
# The release stays a draft, which no app and no visitor sees: the owner's PC checks it, signs it and publishes it
# (tools/signing/sign_release.mjs). No release for the tag yet: vpk creates the draft. A draft that is there already (vpk
# made it, then the job broke off; vpk refuses the same tag a second time): the files assets.<channel>.json names go on it
# with gh, an earlier half one replaced, then the feed. A release that is public already is left alone: its signed list
# would no longer match other files. Nothing is ever deleted. Tested by build/ci/test_upload_release.mjs with stand-ins
# for vpk and gh.
set -euo pipefail
repo=$1; token=$2; tag=$3; channel=$4; dir=$5; commit=${6:-}
export GH_TOKEN="$token"
name="SystemBoost ${tag#v}"
if state=$(gh release view "$tag" --repo "$repo" --json isDraft --jq .isDraft 2>&1); then
  if [ "$state" != true ]; then echo "::error::release $tag is public already: nothing was changed. A new build needs a new version number."; exit 1; fi
  echo "draft $tag is there already: finishing it"
  files=$(grep -o '"RelativeFileName":"[^"]*"' "$dir/assets.$channel.json" | cut -d'"' -f4)
  [ -n "$files" ] || { echo "::error::assets.$channel.json names no file"; exit 1; }
  while IFS= read -r f; do gh release upload "$tag" "$dir/$f" --clobber --repo "$repo"; done <<< "$files"
  [ ! -f "$dir/RELEASES" ] || gh release upload "$tag" "$dir/RELEASES" --clobber --repo "$repo"
  gh release upload "$tag" "$dir/releases.$channel.json" --clobber --repo "$repo"   # last: whoever reads it finds every file
  if [ "$channel" = win ]; then gh release edit "$tag" --prerelease=false --title "$name" --repo "$repo"
  else gh release edit "$tag" --prerelease --title "$name" --repo "$repo"; fi
elif [[ "$state" == *"release not found"* ]]; then
  args=(); [ "$channel" = win ] || args+=(--pre); [ -z "$commit" ] || args+=(--targetCommitish "$commit")
  vpk upload github --repoUrl "https://github.com/$repo" --token "$token" --tag "$tag" --releaseName "$name" -o "$dir" --channel "$channel" "${args[@]}"   # without --publish: a draft
else
  echo "::error::GitHub did not say whether release $tag is there: $state"; exit 1
fi
