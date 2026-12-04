# Version checks and repository details

## Source release evidence

- Inspect the workflows **at the chosen tag**. The runtime repository currently uses `tags_docker.yml` and `tags_nuget.yml` after publication. Do not confuse these with prerelease or manual builds. Record the expected package IDs and versioned image names from those workflows and the actual projects being packed.
- Check the exact published version on NuGet.org and the container registries. Read the manifests and config for the declared platform matrix and check the add-on image's `io.hass.version` label. Compare Docker Hub and GHCR digests when the workflow publishes identical artifacts there. An image's `latest` tag and a workflow success badge cannot prove the intended version is available.
- Keep the Git tag, the public NuGet package version, and the actual Docker image tag distinguishable. Account for an optional Git tag prefix only when the actual published artifacts confirm the mapping. If a release workflow selected the wrong tag, stop rather than adapting downstream files to an unrelated build.

## Use the local helper

Run [`bump_versions.py`](../scripts/bump_versions.py) from the skill folder, using separately authorized local checkouts. Pass the values you already verified in the registries. The examples below are illustrative.

```bash
python3 scripts/bump_versions.py addon --checkout /path/to/homeassistant-addon \
  --image ghcr.io/net-daemon/netdaemon_addon7 --version 26.48.0

python3 scripts/bump_versions.py cli --checkout /path/to/dotnetcli-template \
  --version 26.48.0
```

Default mode prints a unified diff without writing. Add `--apply` to make the changes locally, then rerun the same command with `--check` to require that no version changes remain. The helper uses numeric stable versions and supports the current JSON add-on and inline MSBuild package references. If the file layout or format differs, inspect and edit it explicitly. It leaves the template package's own release version alone. It never clones, commits, pushes, or starts workflows.

Use the same established release conventions: separate checkouts, `release-VERSION` branches, add-on first, and the CLI PR label included by Release Drafter. No files or tools from `nd_admin` are needed.

## Apply the downstream bumps

**[homeassistant-addon](https://github.com/net-daemon/homeassistant-addon):** Find the stable `config.json` or `config.yaml` that consumes the published add-on image repository. Confirm the generation instead of assuming a directory number. For a standard release update its `version` and any required release notes only. Preserve the slug, image name, supported architectures, app folder, and older and alpha configurations. Home Assistant combines the untagged `image` setting and `version`, so resolve the resulting reference against GHCR before review. Verify the same value after merge.

**[dotnetcli-template](https://github.com/net-daemon/dotnetcli-template):** Inspect both `nd-project` and `nd-src-project`. Update `NetDaemon.*` package references, local `NetDaemon.HassModel.CodeGen` manifests, and any pinned code generator version in their Dev Container Dockerfiles. Inspect template package metadata separately from these runtime pins. The release workflow packs with a tag-derived `PackageVersion`; verify the resulting version against the intended CLI release tag, rather than confusing it with the embedded runtime version. Keep unrelated packages, frameworks, and Docker bases unchanged.

For version-only changes, pack locally, install the package in an isolated template hive, generate both projects, restore their local tools, and build them. Check the resolved NetDaemon versions and the manifest in both generated projects. If the Dev Container tool pin changed, verify it matches and check the affected Docker build when available. Report unavailable checks. Use the repository's existing release label, currently `pr: enhancement`, and confirm it is included by Release Drafter.

## CLI draft, publish job, and NuGet completion

1. A merge to `main` triggers `.github/workflows/release_drafter.yml`. Confirm that the draft includes the CLI PR and shows the intended tag and target. An auto-generated version is a proposal, not proof it matches the runtime release. For example, CLI package `26.48.1` was released with NetDaemon runtime pins at `26.48.0`.
2. The maintainer publishes the reviewed GitHub draft. That release event triggers `.github/workflows/tags_nuget.yml` automatically. Find the run for that release, not Release Drafter or a run for a different version. If it is pending environment approval, hand that step back. There is no separate manual dispatch for this event unless the workflow has since added one.
3. If login fails, distinguish a missing `NUGET_USER` from a NuGet policy mismatch. Compare the CLI repository, exact workflow filename, environment and user's NuGet profile against the Trusted Publishing policy. If the push failed, check NuGet for the exact CLI package version before retrying. Do not create a replacement tag or retry a successful push by default.
4. Confirm the workflow completed successfully and that public NuGet can serve `NetDaemon.Templates.Project` at the intended CLI version. Inspect the package or generate both projects from it to confirm the embedded package and codegen versions match the source runtime release. If GitHub is green but NuGet cannot serve the version yet, report propagation as pending, not complete.
