# Fork workflow

How to work with this fork (`prolepsis-dotnet/mongo-efcore-provider`). The fork publishes `Prolepsis.EntityFrameworkCore.MongoDB` and is
expected to stay well ahead of upstream (`mongodb/mongo-efcore-provider`), because much of the work stacks on EF-322d, which may never
be merged there. See `FORK.md` for the branch model.

Remotes: `origin` = the fork, `upstream` = mongodb/mongo-efcore-provider.

The model in one paragraph: **`future` is the trunk.** Fork-only work branches from `future`, is PR'd inside the fork, and merges back.
Work that does not depend on fork-only code branches from `upstream/main` instead, goes upstream as a PR, and is then merged into `future`.
`main` only mirrors upstream.

---

## 0. One-time setup

```
git config rerere.enabled true      # remember conflict resolutions and replay them on later merges
```

Already done on GitHub (listed here for reference if the fork is ever recreated):
- `future` is the fork's default branch, so it is where PRs and visitors land.
  It was named `release` until December 2026 (#201). Never create or push a branch named `release` again: old links redirect only
  while that name is unused. `release/<version>` names are fine.
- `.github/workflows/github-actions-atlastest.yml` runs on PRs to `future` and `prolepsis` (it originally listed only `main` and `release/*`).

---

## 1. Which kind of change is this?

| The change... | Branch from | Goes to |
|---|---|---|
| does not depend on fork-only code (bug fix, small feature that also makes sense on upstream) | `upstream/main` | upstream PR, **and** merge into `future` |
| depends on fork-only code (EF-322d or anything built on it) | `future` | in-fork PR into `future` only |

If in doubt, try the upstream-bound route first: write the change on `upstream/main`. If it won't compile or work without fork-only
code, it is fork-only.

### 1.1 While upstream `main` is not taking changes: `future` first

When nothing can be approved into `main` for a while, every change, including one that does not depend on fork-only code, is built
the fork-only way (section 2) so that work on `future` is not held up:

- File an issue in the fork first. The branch is `issue-<n>-<short-name>`, cut from `future`.
- Open an in-fork PR into `future` titled in plain words and ending `(Fixes #<n>)`. Merge it into `future` with `--no-ff` (2.3).
- A change that has an upstream PR open for it (an `EF-nnnn` number) says so in the issue and the PR. The two copies meet when `main`
  is merged into `future` (section 4).
- Everything on `future` is expected to reach `main` eventually, so there is no label for "upstream-bound". The `--no-ff` merge
  commit is what lets us lift a change out later (section 5).
- Several commits that must land separately are separate issues and PRs. If one depends on another, say so in the PR and merge
  them in order.

---

## 2. Fork-only change

### 2.1 Build it

```
git fetch origin
git switch -c EF-nnnn future          # use fork-<name> if there is no JIRA number
```

- Commit messages start with the JIRA number: `EF-nnnn: Description`.
- Keep the branch **linear and focused on one feature**, with meaningful commits. You may want to extract those commits later
  (section 5).
- If `future` moves while you work, `git rebase future` is fine on this branch, because it is private to you and the fork.
- Build and test: `dotnet build MongoDB.EFCoreProvider.sln -c "Debug EF10"`, or run `test-all.cmd` / `./test-all.sh` (or `/test-all`) for EF10 and EF11 (on `prolepsis`; `future` still has EF8 and EF9).

### 2.2 In-fork PR

```
git push -u origin EF-nnnn
gh pr create --repo prolepsis-dotnet/mongo-efcore-provider --base future --head EF-nnnn
```

Use the PR for the record and for CI. Review is optional if it is only you.

### 2.3 Merge into `future`

```
git switch future
git pull --ff-only origin future
git merge --no-ff EF-nnnn -m "Merge EF-nnnn: Description"
```

`--no-ff` keeps a merge commit. That marks where the feature starts and ends, which makes it easy to revert or to extract later:
`git log --oneline <merge>^1..<merge>^2` lists exactly its commits.

Then add or update the row in "Changes not in upstream" in `FORK.md`, build and test on `future` (`/test-all`) and
`git push origin future`.

To ship, see section 6.

---

## 3. Upstream-bound change (does not depend on fork-only code)

### 3.1 Build it on a clean base

```
git fetch upstream
git switch -c EF-nnnn upstream/main
```

- Commit messages and the PR title start with the JIRA number: `EF-nnnn: Description`.
- Check `BREAKING-CHANGES.md` before opening the PR. Breaks are measured against the latest *released* package.
- Build and test on this branch alone (`/test-all`): the point is that it works against upstream without fork code.

### 3.2 Open the upstream PR

```
git push -u origin EF-nnnn
gh pr create --repo mongodb/mongo-efcore-provider --base main --head prolepsis-dotnet:EF-nnnn --title "EF-nnnn: Description"
```

### 3.3 Bring it into `future`

```
git switch future
git merge --no-ff EF-nnnn -m "Merge EF-nnnn: Description"
```

This is where conflicts with fork-only rewrites (EF-322d) show up. Resolve them here, in `future`, then build and test. rerere
remembers the resolution if the branch is merged again. List the change in `FORK.md` and push.

The **same fix often has to be done twice**: once the way upstream's code looks, once adjusted to the fork's. That is the price of
a PR that upstream can take. Put the adjustment in the merge resolution, or in a small fork-only commit on `future` straight after the merge.

### 3.4 Review feedback on the open PR

Commit to `EF-nnnn`, push it, then `git switch future && git merge EF-nnnn && git push origin future`.

If upstream moved and the PR now conflicts, **merge** upstream into the branch and push:

```
git switch EF-nnnn
git merge upstream/main
git push origin EF-nnnn
```

Don't rebase a branch that is already merged into `future`: it would get new commit hashes, and the next merge would
conflict with the old ones. Upstream squashes PRs, so the PR branch's history doesn't matter to them.

---

## 4. Syncing with upstream

Do this regularly, weekly or after each upstream merge. Small frequent merges are much easier than one large one, and the more the fork diverges, the more
this matters.

### 4.1 Update the mirror

```
git fetch upstream
git switch main
git merge --ff-only upstream/main
git push origin main
```

If `--ff-only` fails, something was committed to `main` by mistake. Move it to a branch, then reset `main` to `upstream/main`.

### 4.2 Merge into `future`

```
git switch future
git merge main
```

Resolve conflicts (rerere will reapply earlier resolutions), build, run `/test-all`, and push. Where an upstream change collides with
a fork-only rewrite (such as EF-322d), the fork's behaviour is generally the one to keep, with the upstream fix re-applied on top.
Record any regression that the tests find and that also affects upstream in `docs/upstream-regressions.md`.

### 4.3 When upstream merges one of your PRs

The merge usually conflicts, because upstream squashed your commits and often edited them in review. Git doesn't match
commits up, not even identical patches: it compares both tips with their last common commit, which is older than both copies of
the work. Wherever `future` has moved on since the copy was taken, that shows up as a conflict. The same happens when upstream
takes a whole block of `future` history, as `upstream/dev` was doing in November 2026.

Below, `M` is the commit on `main` that brings your work back (use its SHA).

**First, sync up to just before it** as in 4.2 (`git merge M^` for a squashed PR; for a block of commits, the last `main`
commit before the block), so that what is left is only the returning work. Then try `git merge M`.

**A few small conflicts:** resolve them by hand. Don't use `git checkout --theirs <file>` unless `future` has exactly what you
sent upstream, that is, `git diff <your PR branch> HEAD -- <file>` prints nothing. Otherwise it replaces the whole file and
discards whatever `future` has changed in it, with no further warning.

**Many conflicts:** run `git merge --abort`, then give git a better common commit, `C`, by temporarily recording it as a second
parent of `M`:

```
git replace --graft M $(git rev-parse M^@) C
git merge-base --all HEAD M      # C must be listed
git merge M
# resolve, make the checks below, build, run /test-all, commit
git replace -d M                 # always, also if you abort
```

The merge commit records the real `M` as its parent; the graft only changes how the conflicts are computed. While it is in
place, `git log` shows the false parent too.

`C` must already be in `future`'s history, and **everything in `C` must be something upstream was offered**. Git takes every
difference from `C` to `M` as a change that `main` made, and applies it to `future` **without a conflict** wherever `future`
still matches `C`. That includes removing whatever `main` never had.

- **An upstream PR (section 3):** `C` is the tip of your PR branch. It was cut from `upstream/main`, so it holds no fork-only
  work. A cherry-picked branch from section 5 is *not* in `future`'s history, so it can't be used this way.
- **A block of `future` history:** `C` is the `future` commit that upstream copied up to. To find candidates, list the
  `future` commits whose files are closest to `M` (slow, and only a heuristic: confirm against the commit subjects):

  ```
  for c in $(git rev-list M..future); do
    echo "$(git diff --numstat --no-renames $c M | awk '{n+=$1+$2} END {print n+0}') $(git log -1 --format='%h %s' $c)"
  done | sort -n | head -5
  ```

  This only works while `C` predates fork-only work, or all of that work went upstream too. `git cat-file -e C:FORK.md` should
  fail. A `C` that contains the fork's own files makes the merge delete them, and every other fork-only file that is unchanged
  since `C`. If no commit qualifies, don't graft: resolve by hand.

Checks before committing a grafted merge:

- `git diff --diff-filter=D --name-only --no-renames C M` lists the files `main` is taken to have deleted. Each one should be a
  real upstream deletion or rename.
- `git diff C M` is everything `main` is taken to have changed. Look for removed or reverted lines. If upstream dropped part of
  your PR in review, it shows up here, and the merge removes it from `future` too. Restore it if the fork wants to keep it.
- `git diff HEAD^1 --stat` (after committing, or `git diff --cached --stat HEAD` before) should only touch what you expect.

For scale, in a trial merge of `upstream/dev` on 2026-11-27 (not resolved or built), the plain merge had 331 conflicted files
and a graft of `f193daea`, which predates the fork's own files, had 23. With a recent `future` commit as `C` instead, a trial
merge of `upstream/main` would have deleted 675 files, including `FORK.md` and the publish workflow.

**Afterwards:**

- Where the fork needs more than upstream took, keep the extra parts as a small fork-only change.
- Remove the entry from "Changes not in upstream" in `FORK.md`.
- Once the merge is committed (until then you may want the branch name for `C`), delete the branch:
  `git branch -d EF-nnnn; git push origin --delete EF-nnnn`.

---

## 5. Extracting fork-only work for upstream (optional, and only if it can stand alone)

Only possible when upstream has what the change depends on: EF-322d has landed, or the change turns out to need nothing from it.

```
git fetch upstream
git switch -c EF-nnnn-upstream upstream/main
git cherry-pick <merge>^1..<merge>^2        # the feature's commits, found from its merge commit on future
```

Resolve, build, test, then open the PR as in 3.2. Once upstream has merged it, section 4.3 applies.

If EF-322d is split up, preparatory refactorings that don't change behaviour can go upstream first. That shrinks the gap even if the
core never lands.

If EF-322d itself lands upstream: sync (4.1–4.3), then take the pending fork-only changes through section 5 one at a time.

---

## 6. Shipping a package

1. Be on a tested `prolepsis` that is pushed: merge `future` into it, `/test-all`, then `git push origin prolepsis`.
2. Pick the base versions, i.e. upstream's latest release per EF line:
   ```
   gh release list --repo mongodb/mongo-efcore-provider --limit 10
   ```
   With upstream at `v10.0.5`, `v9.1.5` and `v8.4.5`, the first fork builds are `v10.0.5.1`, `v9.1.5.1` and `v8.4.5.1`. The next build
   on the same base is `.2`. When upstream releases a new base such as `v10.0.6`, restart at `v10.0.6.1`.
3. Tag and push one tag per EF line to ship (the first number selects `Release EF10|11`; `prolepsis` has no EF8 or EF9):
   ```
   git tag v10.0.5.1 prolepsis
   git push origin v10.0.5.1
   ```
4. Watch "Publish NuGet" in the fork's Actions tab. It builds, runs the unit and functional tests, packs, pushes to NuGet.org via trusted
   publishing, and creates a GitHub release with the packages.

Notes:
- Not usable yet: `prolepsis` builds Whippet from the `external/whippet` submodule. Publishing needs a published `Prolepsis.Whippet` and a switch back to a package reference;
  the workflow refuses to run until then.
- Published versions can be unlisted but never deleted. Don't use real version tags for experiments.
- Don't move a tag that has been published. Fix `future`, merge it into `prolepsis` and bump the revision.
- A `.0` revision publishes as the three-part version (`v10.0.5.0` → `10.0.5`). Start at `.1`.
- EF11 has no upstream release to base a version on. Use `11.0.0` as the base (e.g. `v11.0.0.1`). EF Core 11 is GA, so publish it as a
  stable version. If `Versions.props` ever points at a prerelease EF Core again, publish a prerelease too (`v11.0.0.1-rc.1`): a stable
  package that depends on a prerelease EF Core triggers NuGet's NU5104 warning and misleads consumers. The tag pattern and the
  first-number rule work with the suffix.
- The publish workflow lives on `prolepsis` only. Never put it on an upstream-bound branch.

### The Whippet submodule (`prolepsis` only)

- Get it with `git -c core.longpaths=true submodule update --init`, after cloning and whenever a pull or branch switch moves it. The `longpaths` setting is needed on Windows, because
  a submodule does not inherit it from the clone.
- To move the provider to a newer Whippet: `git -C external/whippet fetch origin`, then `git -C external/whippet checkout <commit>`, build, run `/test-all`, and commit `external/whippet`. The
  commit must already be pushed to `prolepsis-dotnet/whippet`.
- Code merged from `future` still says `MongoDB.Driver`. Rename it to `MongoDB.Whippet` in the merge.

---

## 7. Several checkouts at once

This fork is usually worked on from **more than one checkout at the same time**, each with its own Claude session (and sometimes an
IDE open on it): `D:\code\mongo-efcore-provider`, `D:\code\provider2`, and later `provider3`, and so on. They are independent full
clones of `origin`, not `git worktree`s, so they share nothing except GitHub, the machine, Docker and the NuGet cache. Each
checkout normally has a different branch and task. (A throwaway worktree such as `%TEMP%\ef479-benchefore` is a baseline
for benchmarking, not a place to work.)

Rules for an agent in any checkout:

1. **Stay in your own checkout.** Don't read, edit, build, test or run git in a sibling checkout unless the user asks. Another
   session may be in the middle of an edit or a test run there. Find your root with `git rev-parse --show-toplevel`.
2. **One branch per checkout.** Don't check out a branch that is checked out in another clone, and don't assume a branch you
   see on `origin` is yours: it may be another session's work. `git fetch origin` before you push; never force-push, and never
   rebase, reset or delete a branch you did not create in this session without asking.
3. **GitHub is the shared state.** Issue and PR numbers are global to the fork. `gh issue list` / `gh pr list` before filing, so
   two sessions don't open duplicates, and reference the existing one.
4. **Docker and ports.** Every test process starts its own container on a random port, so concurrent runs don't collide. Don't
   stop, remove or prune containers you did not start in this session: they may belong to a run in another checkout. If
   `MONGODB_URI` or `ATLAS_URI` points at a real server, all checkouts share it: run serially (`test-all --shared-db` does this; by default `test-all` ignores them and uses a container per test process).
5. **Expect load.** Two full test runs at once are slow and can cause timeouts that are not real failures; if a failure looks
   like a timeout or a Docker error, re-run it alone before concluding anything.
6. **Checkouts differ.** An older branch may lack files and conventions that exist elsewhere (this document included). Read the
   files in *your* checkout, not what you remember from another.
7. **Memory and scratch are per checkout.** Claude's project memory is keyed by directory, so it does not carry across clones.
   Anything another checkout needs to know goes in a tracked doc (or a GitHub issue), not only in memory. Use the session
   scratchpad for temporary files, never a shared path such as `/tmp`.

New checkout: `git clone https://github.com/prolepsis-dotnet/mongo-efcore-provider.git D:\code\providerN`, then
`git remote add upstream https://github.com/mongodb/mongo-efcore-provider.git` and `git config rerere.enabled true`. The user-level
`~/.claude/CLAUDE.md` already applies these rules to `D:\code\provider*`, including checkouts that predate this section.

---

## Quick reference

| I want to... | Do |
|---|---|
| Start a fork-only change | `git switch -c EF-nnnn future` |
| Start an upstream-bound change | `git fetch upstream; git switch -c EF-nnnn upstream/main` |
| Open an upstream PR | `gh pr create --repo mongodb/mongo-efcore-provider --base main --head prolepsis-dotnet:EF-nnnn` |
| Land a change in the fork | `git switch future; git merge --no-ff EF-nnnn`; update `FORK.md`; push |
| Sync with upstream | ff-only `main` from `upstream/main`; `git merge main` on `future` |
| Find a feature's commits | `git log --oneline <merge>^1..<merge>^2` |
| Ship | tag `prolepsis` as `v<base>.<rev>` and push the tag |
| Check upstream's latest versions | `gh release list --repo mongodb/mongo-efcore-provider` |
