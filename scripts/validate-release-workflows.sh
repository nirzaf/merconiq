#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
RESOLVER="$ROOT_DIR/scripts/resolve-release-candidate.sh"
DOCKER_WORKFLOW="$ROOT_DIR/.github/workflows/docker.yml"
RELEASE_WORKFLOW="$ROOT_DIR/.github/workflows/release.yml"

fail() {
  echo "release workflow harness failed: $*" >&2
  exit 1
}

bash -n "$RESOLVER" || fail 'resolver has invalid Bash syntax'
bash -n "${BASH_SOURCE[0]}" || fail 'harness has invalid Bash syntax'
bash -n "$ROOT_DIR/scripts/wait-for-validated-sha.sh" || fail 'validation gate has invalid Bash syntax'

for file in "$DOCKER_WORKFLOW" "$RELEASE_WORKFLOW"; do
  [[ -f "$file" ]] || fail "missing workflow: $file"
  grep -Fq 'ref: ${{ github.sha }}' "$file" || fail "${file##*/} does not pin checkout to github.sha"
  grep -Fq 'scripts/resolve-release-candidate.sh' "$file" || fail "${file##*/} does not use the shared resolver"
  grep -Fq 'inputs.dry_run' "$file" || fail "${file##*/} has no dry-run gate"
  ! grep -Fq 'github.event.inputs' "$file" || fail "${file##*/} interpolates legacy event inputs"
done

grep -Fq 'mode docker' "$DOCKER_WORKFLOW" || fail 'Docker workflow does not select docker validation mode'
grep -Fq 'mode release' "$RELEASE_WORKFLOW" || fail 'Release workflow does not select release validation mode'
grep -Fq 'group: docker-${{ github.event_name }}-${{ inputs.ref || github.ref }}' "$DOCKER_WORKFLOW" \
  || fail 'Docker concurrency group does not isolate event and candidate ref'
grep -Fq "cancel-in-progress: \${{ github.event_name == 'push' && github.ref == 'refs/heads/master' }}" "$DOCKER_WORKFLOW" \
  || fail 'Docker cancellation is not limited to superseded master pushes'
grep -Fq 'type=raw,value=sha-${{ steps.candidate.outputs.candidate_sha }},priority=100' "$DOCKER_WORKFLOW" \
  || fail 'Docker workflow does not tag the selected candidate by its full SHA'
! grep -Fq 'type=sha' "$DOCKER_WORKFLOW" \
  || fail 'Docker workflow derives its SHA tag from the workflow context instead of the selected candidate'
grep -Fq 'sha-${CANDIDATE_SHA}' "$RELEASE_WORKFLOW" \
  || fail 'Release workflow does not verify the immutable full-SHA image tag'

# OCI downloads must resolve unambiguously, while promotion retains master and semver aliases.
grep -Fxq '          tags: ${{ env.IMAGE }}:sha-${{ steps.candidate.outputs.candidate_sha }}' "$DOCKER_WORKFLOW" \
  || fail 'staged OCI output must have only the immutable source name'
! grep -Fxq '          tags: ${{ steps.meta.outputs.tags }}' "$DOCKER_WORKFLOW" \
  || fail 'release aliases must not be attached to the staged OCI archive'
for pattern in 'type=ref,event=branch' 'type=raw,value=latest' 'type=semver,pattern={{version}}' \
  'type=semver,pattern={{major}}.{{minor}}' 'type=semver,pattern={{major}}' \
  'CANDIDATE_TAGS: ${{ needs.stage-image.outputs.tags }}'; do
  grep -Fq "$pattern" "$DOCKER_WORKFLOW" || fail "missing promotion metadata: $pattern"
done

TEST_DIR="$(mktemp -d)"
trap 'rm -rf "$TEST_DIR"' EXIT
git init --bare "$TEST_DIR/remote.git" >/dev/null
git init "$TEST_DIR/source" >/dev/null
git -C "$TEST_DIR/source" config user.email harness@example.invalid
git -C "$TEST_DIR/source" config user.name harness
printf 'candidate\n' > "$TEST_DIR/source/file.txt"
git -C "$TEST_DIR/source" add file.txt
git -C "$TEST_DIR/source" commit -m candidate >/dev/null
git -C "$TEST_DIR/source" branch -M master
git -C "$TEST_DIR/source" remote add origin "$TEST_DIR/remote.git"
git -C "$TEST_DIR/source" push origin master >/dev/null
git -C "$TEST_DIR/source" tag v1.2.3
git -C "$TEST_DIR/source" push origin v1.2.3 >/dev/null
git -C "$TEST_DIR/source" tag -a v1.2.4 -m annotated-candidate
git -C "$TEST_DIR/source" push origin v1.2.4 >/dev/null

candidate_sha="$(git -C "$TEST_DIR/source" rev-parse HEAD)"
(
  cd "$TEST_DIR/source"
  "$RESOLVER" --remote origin --ref master --mode docker --event-name push --event-sha "$candidate_sha" >/dev/null
  "$RESOLVER" --remote origin --ref v1.2.3 --mode release >/dev/null
  "$RESOLVER" --remote origin --ref v1.2.4 --mode release >/dev/null
)

if (
  cd "$TEST_DIR/source"
  "$RESOLVER" --remote origin --ref 'master;touch-pwned' --mode docker >/dev/null 2>&1
); then
  fail 'malformed ref was accepted'
fi

if (
  cd "$TEST_DIR/source"
  "$RESOLVER" --remote origin --ref v1.2.3 --mode release --event-name push --event-sha \
    0000000000000000000000000000000000000000 >/dev/null 2>&1
); then
  fail 'stale push SHA was accepted'
fi

if (
  cd "$TEST_DIR/source"
  "$RESOLVER" --remote origin --ref master --mode release >/dev/null 2>&1
); then
  fail 'branch was accepted as a release candidate'
fi

git -C "$TEST_DIR/source" branch v1.2.3
git -C "$TEST_DIR/source" push origin refs/heads/v1.2.3:refs/heads/v1.2.3 >/dev/null
if (
  cd "$TEST_DIR/source"
  "$RESOLVER" --remote origin --ref v1.2.3 --mode docker >/dev/null 2>&1
); then
  fail 'ambiguous branch/tag ref was accepted'
fi

# Notes must include the root, a side-branch commit, and the merge itself.
git -C "$TEST_DIR/source" switch -c notes-side >/dev/null
git -C "$TEST_DIR/source" commit --allow-empty -m 'side subject with @mention and `markup`' >/dev/null
git -C "$TEST_DIR/source" switch master >/dev/null
git -C "$TEST_DIR/source" merge --no-ff notes-side -m 'merge notes fixture' >/dev/null
(
  cd "$TEST_DIR/source"
  sha="$(git rev-parse HEAD)"
  digest="sha256:$(printf '%064d' 1)"
  python3 "$ROOT_DIR/scripts/write-master-release-notes.py" --sha "$sha" --digest "$digest" --output "$TEST_DIR/notes"
  grep -Fq "Commit history (3 commits)" "$TEST_DIR/notes/release-notes.md"
  grep -Fq "ghcr.io/nirzaf/merconiq@$digest" "$TEST_DIR/notes/release-notes.md"
  grep -Fq 'merge notes fixture' "$TEST_DIR/notes/commit-history.md"
  grep -Fq 'side subject' "$TEST_DIR/notes/commit-history.md"
  grep -Fq 'candidate' "$TEST_DIR/notes/commit-history.md"
  if python3 "$ROOT_DIR/scripts/write-master-release-notes.py" --sha "$sha" --digest invalid --output "$TEST_DIR/notes" >/dev/null 2>&1; then
    fail 'release notes accepted an invalid image digest'
  fi
)
grep -Fq 'needs: build-and-push' "$DOCKER_WORKFLOW" || fail 'master release does not require Docker success'
grep -Fq -- '--prerelease --latest=false' "$DOCKER_WORKFLOW" || fail 'master release can change stable latest'

echo 'release workflow harness passed: structure, concurrency isolation, valid refs, malformed refs, stale SHAs, and release kind checks'
