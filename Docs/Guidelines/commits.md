# Commits

Rules for the content and the messages of the commits in the CKli stack. They apply to people and to coding agents
alike. Where a commit lands is in [the branching guidelines](branching.md).

## What a commit contains

- **A commit touches `StandardPlugins/` or everything else, never both.** A change that spans both is split: the core
  commit first (the plugins depend on `CKli.Plugins.Core`). An intermediate commit that doesn't compile is accepted.
- **The test changes of `Plugins.Tests` are a separate commit** in `.PublicStack` (see
  [the branching guidelines](branching.md#branch-details)).
- **The encoding of the files is set by `.editorconfig` and `.gitattributes`** (UTF-8 without a BOM, with the line
  endings of the platform): never override them.
- **A split commit is a real state:** each intermediate tree builds and passes the specific tests of its change before
  it is committed, so that `git bisect` lands on something that existed. The whole `Plugins.Tests` suite runs once for
  the change set, before anything is pushed (see
  [a change set: the long runs once](building-and-testing.md#a-change-set-the-long-runs-once)): an intermediate commit
  may then break a test that only that run finds, and its fix is a later commit of the same change set.

## The messages are parsed for the next version

The version change of a build is the maximum found in the messages of the commits since the last version
(`TagCommitTree.GetVersionChange` in `CKli.VersionTag.Plugin`, the only commit message parser of the stack):

| In the message | Version change |
|---|---|
| `BREAKING CHANGE` or `BREAKING-CHANGE` anywhere (case-sensitive) | Major |
| a header `type(scope)!:` (the `!`) | Major |
| a header `feat:` or `feat(scope):` | Minor |
| any other header type, or no header | Patch |

- **The breaking marker fires on a mere mention:** never write it in a message that is not breaking.
- **Rewriting history keeps every marker**, on the commit that contains the breaking change. Squashing keeps the
  strongest one. Adding a marker can only raise the version: ask before marking a range that is already released.

## What a message says

- **The subject names the change** ("Version tags carry a `building/` or `local/` prefix"), not the activity ("Huge
  refactoring"). Imperative mood.
- **The body gives the WHY**, which otherwise lives nowhere but in the diff.
- **A dependency transition is recorded** (`CK.SVersion 0.2.2 -> 0.2.3`).
