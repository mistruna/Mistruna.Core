#!/usr/bin/env bash
# Prints the version to release for the current commit, or nothing when there is nothing to release.
#   breaking change ("feat!: ..." or "BREAKING CHANGE:" in the body) -> major
#   "feat: ..."                                                      -> minor
#   any other message                                                -> patch
# Commits that do not change the packages (tests, workflows, documents) are not released, unless the packages of the last
# tag never reached NuGet.
set -euo pipefail

last=$(git tag --list --sort=-v:refname | grep -m1 -E '^v[0-9]+\.[0-9]+\.[0-9]+$')

if ! git merge-base --is-ancestor "$last" HEAD; then
  echo "$last already contains a newer commit." >&2
  exit 0
fi

if git diff --quiet "$last" HEAD -- src Directory.Build.props Directory.Packages.props; then
  version=${last#v}
  status=$(curl -s -o /dev/null -w '%{http_code}' \
    "https://api.nuget.org/v3-flatcontainer/mistruna.core/$version/mistruna.core.$version.nupkg" || true)
  if [ "$status" = 404 ]; then
    echo "$version"
  else
    echo "The packages have not changed since $last." >&2
  fi
  exit 0
fi

messages=$(git log --format=%B "$last..HEAD")
IFS=. read -r major minor patch <<< "${last#v}"

if grep -qE '^[a-z]+(\([^)]*\))?!:|^BREAKING CHANGE:' <<< "$messages"; then
  echo "$((major + 1)).0.0"
elif grep -qE '^feat(\([^)]*\))?:' <<< "$messages"; then
  echo "$major.$((minor + 1)).0"
else
  echo "$major.$minor.$((patch + 1))"
fi
