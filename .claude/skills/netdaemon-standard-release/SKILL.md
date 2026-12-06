---
name: netdaemon-standard-release
description: Complete a normal NetDaemon release within the current runtime generation after the maintainer publishes it on GitHub. Verify NuGet and container versions, prepare and review the Home Assistant add-on and CLI template PRs one at a time, and confirm the CLI template package is published. Use netdaemon-major-upgrade for a new .NET major or NetDaemon generation.
---

# NetDaemon standard release

## 1. Pin and verify the source release

Use the exact published stable release in [net-daemon/netdaemon](https://github.com/net-daemon/netdaemon). Resolve its tag and commit once and carry them through the work. When no tag is supplied, use the latest published stable release and state the one selected. Do not select a draft, prerelease, or whichever Git tag a clone happened to fetch last.

Before creating downstream PRs, verify that the source release's NuGet and Docker jobs succeeded **for that tag and commit** and that their exact version is available in the public registries. Check the expected runtime packages, including the code generator, and the normal and add-on images on Docker Hub and GHCR for the advertised platforms. If publication is pending or incomplete, report the exact missing artifact and keep downstream publication blocked. Read [version checks and repository details](references/repositories.md).

## 2. Prepare and review one PR at a time

Use separate clean checkouts of the current default branches. Check for an existing PR, release branch, or already-applied version before writing anything. Use the existing PR when it matches the intended release. Never delete or overwrite a branch to make a retry work.

Use the bundled [version bump helper](scripts/bump_versions.py) for the current add-on and template file layouts. Preview the diff for one checkout, apply it explicitly, then verify the result with `--check`. The helper needs only Python 3 and the target checkout. It does not depend on `nd_admin` or perform Git or network operations. See [the command examples](references/repositories.md#use-the-local-helper).

1. **Home Assistant add-on.** Bump the current stable add-on to the exact published add-on image tag. Validate the effective `image:version`, architectures, and version diff. Open or surface the PR. **Stop for manual review** of this PR before opening the CLI PR or taking another external action in the release flow. The maintainer reviews and merges unless they delegate the merge.
2. **CLI templates.** Update both templates' NetDaemon package references and code generator pins to the verified runtime NuGet version. Pack and validate the generated projects as described in the reference. Open or surface the CLI PR. **Stop for manual review** again before proceeding toward publication. The maintainer reviews and merges unless they delegate the merge.

At each handoff, show the PR link, exact versions checked, changed files, validation results, and remaining gaps. Continue independent local preparation if useful, but do not treat an open PR, successful checks, or a previous release's approval as manual review. Resume with the maintainer's confirmation for that PR or evidence that the maintainer merged it. Verify the merged add-on configuration on its default branch.

## 3. Finish the CLI release

After the CLI merge, check the Release Drafter run and its draft. The maintainer reviews the tag and publishes the CLI release. Publishing triggers the separate NuGet workflow. Verify the run for the CLI release's tag and commit, including any required environment approval, then verify the exact public `NetDaemon.Templates.Project` package and its embedded runtime and tool versions. A draft, a published GitHub release, or a successful pack step alone does not finish delivery.

Keep the runtime release version and CLI package version distinct in the record. Use the same version by default when available. If Release Drafter proposes a different tag or that version is already taken, present the mapping for the maintainer to review. Never silently change which runtime the templates target.

Only push or open PRs within the request. Do not infer permission to merge, publish, retag, approve a release environment, retry a publishing job, or change credentials. If a run fails, identify the failing step and check what already exists before proposing a retry. Finish with links to the source release, both reviewed PRs, the CLI release and its successful publication run, plus any outstanding checks or approvals.
