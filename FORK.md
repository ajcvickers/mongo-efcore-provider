# Fork notes

This fork does not publish packages from `future` (packages are built from the `prolepsis` branch). It is an unofficial build of
[mongodb/mongo-efcore-provider](https://github.com/mongodb/mongo-efcore-provider) that includes changes not (yet) merged upstream,
and may stay well ahead of upstream. Assembly names and namespaces are unchanged.

Day-to-day steps are in [FORK-WORKFLOW.md](FORK-WORKFLOW.md).

## Branches

| Branch | Purpose |
|---|---|
| `future` | The trunk (named `release` until December 2026). `upstream/main` + all fork changes + fork-only files (these docs). Fork-only work is branched from and merged into it. Nothing is published from it. |
| `main` | Exact mirror of `upstream/main`. Fast-forward only; never commit here. |
| `EF-nnnn` (upstream-bound) | A change that does not depend on fork-only work. Cut from `upstream/main`; becomes an upstream PR. |
| `EF-nnnn` (fork-only) | A change that depends on fork-only work, such as EF-322d. Cut from `future`; PR'd and merged inside the fork. |

Every change lives on its own branch and reaches `future` by merge. Nothing is committed straight to `future`,
except the fork-only files and the occasional merge-conflict resolution. This is what makes it possible to extract a change for
upstream later.

## Publishing

`future` publishes nothing: it has no publish workflow (#157). Packages are built from the `prolepsis` branch, which carries its own
workflow. Upstream's `evergreen/*.sh` scripts are still here (they come from `main`) but this fork does not run them.

## Changes not in upstream

<!-- Keep current. Remove an entry when its change is merged upstream. -->

| Change | State |
|---|---|
| EF-322d | Foundation for most other fork work. Merged into `future` (PR #8). Not offered upstream. |
| EF11 GroupBy whole-entity projections (#16) | `GroupBy(k).Select(g => g.First()/FirstOrDefault()/OrderBy(..).First()/MinBy/MaxBy)` translate natively. In PR #30 into `future`; #16 stays open for the result-selector overload and the navigation/`Join` cases. Not offered upstream. |
| EF-524 (#230): an `Include` of a collection loads owned types and does not ignore filters | Merged into `future`. Upstream PR open: mongodb/mongo-efcore-provider #442. |
| EF-525 (#232): a selected collection of entities is loaded with its owned types | Merged into `future`. Branch `EF-525`, stacked on EF-524, for an upstream PR. |
| EF-526 (#238): a collection selected after its entity is loaded, and so is one beside a joined entity if its element type has an owned type (without one that query is still refused) | On `future`. Branch `EF-526`, stacked on EF-525, for an upstream PR. The fixes for an entity reached through two joins are only on `future`. |
| No `.github/workflows/publish-nuget.yml` (#157) | Removed on `future`; publishing lives on the `prolepsis` branch. Fork-only: `main` never had it. |
| No `.github/CODEOWNERS` (#150) | Deleted on `future` so PRs into the fork do not request anyone's review. Fork-only: keep it deleted when merging `main`. Not for `main`. |
