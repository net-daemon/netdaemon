# Runtime and base-image upgrade

## Establish the image chain

- Inspect [net-daemon/docker](https://github.com/net-daemon/docker) for the target .NET major. Follow the existing version-specific base and add-on base Dockerfiles and build workflows if a new pair is needed. The add-on base consumes the matching NetDaemon base; preserve that dependency and publish the base first.
- The runtime Dockerfiles normally consume `ghcr.io/net-daemon/netdaemon_base:<dotnet-major>` and `ghcr.io/net-daemon/netdaemon_addonbase:<dotnet-major>`. Base-image tags track .NET, not the NetDaemon generation. Existing suitable base images do not need to be renamed or rebuilt for a new generation. Verify both consumed tags in GHCR and their platforms before relying on them.
- Inspect the current runtime workflows for the supported platform matrix. Align runtime image manifests with the Home Assistant configuration (`linux/arm64` is `aarch64` in the add-on). Check inherited Home Assistant image labels separately; the manifest is the evidence for platforms the registry actually serves.

## Upgrade the runtime repository

- Inventory `global.json`, `Directory.Build.props`, target-framework overrides, the dev container, Docker build stages, CI SDK setup, and standalone benchmark and debug projects. Update the target SDK and framework consistently. Check what supports the current language version before increasing it. V7 retained C# 14 on .NET 11, so a change of .NET major does not automatically require a C# upgrade.
- Inventory relevant NuGet updates with `dotnet outdated` or the repository's current dependency tooling. Include the solution and relevant projects outside it. Prefer current stable versions compatible with the new SDK. Call out incompatible upgrades or unchanged pins. Remove dependencies provided by the shared framework only when restore or upstream documentation demonstrates that they are redundant. Avoid unrelated production changes.
- Confirm compatibility for source deployment through its Roslyn compilation path, compiled app loading, and `nd-codegen`. Review upstream runtime, hosting and analyzer changes to distinguish required compatibility fixes from cleanup.
- Review every runtime image producer and consumer, including `tags_docker.yml`, `push_docker_prerelease.yml`, manual runtime and add-on builds, test builds, and startup scripts. Stable and prerelease builds for a new NetDaemon generation must use the corresponding image family. Leave previous generations' images available under their existing names. Check version stamping in both the runtime and `io.hass.version` for the add-on. Compare the stable and manual prerelease workflows; align relevant behavior without changing release triggers or turning manual prereleases into automatic ones.
- Inspect `.github/workflows/tags_nuget.yml` and `.github/workflows/push_nuget_prerelease.yml` for SDK, package version, and Trusted Publishing. Treat repository, workflow filename, and environment as separate policy inputs. A policy for the stable workflow does not automatically cover a different prerelease filename.

## Validate before review

Run the Release build and the full `NetDaemon.sln` test suite, including the Docker-backed Home Assistant integration tests when Docker is available. Use the repository's current CI options and report actual test counts. Build affected standalone projects and run a local pack if applicable. Check the resulting dependency list, version stamps, workflow syntax, and the diff.

If Docker prevents a local integration run, run the available unit tests and report the gap. A mock workflow check, a local pack, or a successful release build does not prove a live publication. Leave manual Home Assistant testing for the maintainer's prerelease review.
