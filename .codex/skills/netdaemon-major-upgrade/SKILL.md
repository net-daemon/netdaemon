---
name: netdaemon-major-upgrade
description: Coordinate a major .NET runtime upgrade and the corresponding NetDaemon release across the runtime, Docker base images, NuGet, Home Assistant add-ons, CLI templates, and docs. Use for an end-to-end runtime upgrade or to resume one at a manual review checkpoint. Use netdaemon-nuget-upgrade for a routine package refresh.
---

# NetDaemon major runtime upgrade

## Plan from current sources

Start in the NetDaemon repository. Inspect the worktree and fetch the relevant default branches. If asked to update local main, fast-forward only and preserve unrelated work. Check out companion repositories separately and verify their current default branches and instructions. Do not copy release settings from an old checkout without checking the current files.

Track three separate values: **.NET major and SDK**, **NetDaemon generation**, and **release version or prerelease tag**. For example, .NET 11, NetDaemon V7, and release `26.48.0` were distinct. Take the exact stable version from the maintainer or the agreed release tag. Do not infer it from the generation, a draft release, or an example in a README.

Record the proposed package upgrades, language-version decision, base-image availability, new image names, supported architectures, and repositories in scope. Use the actual target SDK and upstream release metadata. Prefer configuration and dependency changes; change code when needed for compatibility and explain why.

## Manual review checkpoints

1. **Upgrade plan.** Present the repository-by-repository plan and proposed breaking changes before editing. Wait for the maintainer to approve the plan or give an explicit go-ahead for the stage. Review the [runtime and base-image guide](references/runtime.md) when planning or implementing those parts.
2. **Runtime PR and prerelease.** Present the runtime diff or PR, test results, compatibility changes, and base-image evidence. The maintainer reviews the PR and triggers the chosen prerelease. Inspect the published artifacts, then hand the prerelease to the maintainer for a manual Home Assistant test. Follow the [release and companion repository guide](references/release.md). Keep stable deployment and documentation changes unpublished while acceptance is pending.
3. **Stable release.** After manual acceptance, present the exact version, proposed English release summary, companion PRs, and intended merge/publication order for review. The maintainer confirms the release version, merges PRs, and publishes using the existing release process unless explicitly delegating a specific action. After publication, verify the artifacts and report remaining work. A ready draft, a passing test, or a successful workflow does not constitute manual acceptance or permission to publish.

At each checkpoint, report what is ready to review, what was verified, and the decision or action that unlocks the next stage. Continue independent preparation within scope, but do not perform an action gated on review while approval is pending. Reuse explicit approvals already given for the same scope. Push branches and open PRs when included in the request; do not infer permission to merge, create or move tags, dispatch or retry publishing jobs, change credentials or policies, deploy to Home Assistant, or post announcements. Preparing a release draft and publishing it are separate actions.

## Resume and hand back

When resuming, match the branch or tagged commit, release version, PR state, and public artifact URLs before skipping completed work. Fix in-scope failures and rerun affected local checks. For failed publication, identify the failing step and check what was already published before proposing a retry. Do not repeatedly retry a failing or partially completed release.

For each PR or release, report the version and links, local check results, published artifacts verified, and what is still awaiting human review or a live test. Follow each repository's PR template and leave unrelated files, existing stable configurations, and generated outputs out of the changes.
