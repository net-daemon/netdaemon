#!/usr/bin/env python3
"""Preview or apply one local NetDaemon companion repository version bump."""

import argparse
import difflib
import json
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

STABLE_VERSION = re.compile(r"[0-9]+\.[0-9]+\.[0-9]+")
CODEGEN = "netdaemon.hassmodel.codegen"
JSON_VERSION = r'("version"\s*:\s*")([^"\\]+)(")'
DOCKER_CODEGEN = re.compile(
    r"(?im)^([ \t]*RUN[ \t]+dotnet[ \t]+tool[ \t]+install[ \t]+"
    r"(?:-g|--global)[ \t]+NetDaemon\.HassModel\.CodeGen[ \t]+--version[ \t]+)"
    r"(\S+)(?=[ \t]*\r?$)"
)


def version(value):
    if not STABLE_VERSION.fullmatch(value):
        raise argparse.ArgumentTypeError("expected a stable numeric version, e.g. 26.48.0")
    return value


def check_path(checkout, file):
    current = checkout
    for part in file.relative_to(checkout).parts:
        current /= part
        if current.is_symlink():
            raise ValueError(f"{file}: refusing to follow a symlink")


def read(checkout, file):
    check_path(checkout, file)
    return file.read_bytes().decode("utf-8")


def replace_field(text, pattern, old, target, file):
    matches = list(re.finditer(pattern, text))
    if len(matches) != 1 or matches[0].group(2) != old:
        raise ValueError(f"{file}: version field is missing, ambiguous, or in an unsupported format")
    start, end = matches[0].span(2)
    return text[:start] + target + text[end:]


def addon_edits(checkout, image, target):
    candidates = []
    for folder in sorted(checkout.iterdir()):
        if folder.is_symlink() or not folder.is_dir():
            continue
        file = folder / "config.json"
        if file.is_symlink() or not file.is_file():
            continue
        before = read(checkout, file)
        config = json.loads(before)
        if (
            config.get("image") == image
            and STABLE_VERSION.fullmatch(str(config.get("version", "")))
            and not config.get("slug", "").endswith(("-alpha", "-beta", "-rc"))
        ):
            candidates.append((file, before, config))
    if len(candidates) != 1:
        raise ValueError(
            f"expected one stable JSON add-on for {image}, found {len(candidates)}"
        )
    file, before, config = candidates[0]
    after = replace_field(before, JSON_VERSION, config["version"], target, file)
    if json.loads(after) != {**config, "version": target}:
        raise ValueError(f"{file}: unexpected JSON change")
    return [(file, before, after)]


def attributes(name):
    return re.compile(r"\b" + name + r"""\s*=\s*(["'])(.*?)\1""", re.DOTALL)


def project_edit(before, target, file):
    expected = ET.fromstring(before)
    count = 0
    for ref in expected.iter("PackageReference"):
        package = ref.get("Include") or ref.get("Update", "")
        if not package.lower().startswith("netdaemon."):
            continue
        old = ref.get("Version", "")
        if ref.get("Include") is None or not STABLE_VERSION.fullmatch(old):
            raise ValueError(f"{file}: {package} must have an inline stable Version")
        ref.set("Version", target)
        count += 1
    if not count:
        raise ValueError(f"{file}: no inline NetDaemon package references found")

    def update(match):
        tag = match.group()
        package = attributes("Include").search(tag)
        if package is None or not package.group(2).lower().startswith("netdaemon."):
            return tag
        old = attributes("Version").search(tag)
        if old is None:
            raise ValueError(f"{file}: could not locate Version for {package.group(2)}")
        return tag[:old.start(2)] + target + tag[old.end(2):]

    tags = r"<!--[\s\S]*?-->|<PackageReference\b[^<>]*>"
    after = re.sub(tags, lambda m: m.group() if m.group().startswith("<!--") else update(m), before)
    if ET.tostring(ET.fromstring(after)) != ET.tostring(expected):
        raise ValueError(f"{file}: XML diff did not match the intended package references")
    return after


def cli_edits(checkout, target):
    edits = []
    for variant in ("netdaemon", "netdaemon_src"):
        folder = checkout / "src/NetDaemon.Templates.Project/templates" / variant
        check_path(checkout, folder)
        projects = sorted(folder.glob("*.csproj"))
        if len(projects) != 1:
            raise ValueError(f"{folder}: expected one template project, found {len(projects)}")
        project = projects[0]
        before = read(checkout, project)
        edits.append((project, before, project_edit(before, target, project)))

        manifest = folder / ".config/dotnet-tools.json"
        before = read(checkout, manifest)
        expected = json.loads(before)
        tool = expected["tools"][CODEGEN]
        pattern = r'("' + re.escape(CODEGEN) + r'"\s*:\s*\{[^{}]*?"version"\s*:\s*")([^"\\]+)(")'
        after = replace_field(before, pattern, tool["version"], target, manifest)
        tool["version"] = target
        if json.loads(after) != expected:
            raise ValueError(f"{manifest}: unexpected tool manifest change")
        edits.append((manifest, before, after))

        dockerfile = folder / ".devcontainer/Dockerfile"
        check_path(checkout, dockerfile)
        if dockerfile.exists():
            before = read(checkout, dockerfile)
            if CODEGEN in before.lower():
                matches = list(DOCKER_CODEGEN.finditer(before))
                if len(matches) != 1 or not STABLE_VERSION.fullmatch(matches[0].group(2)):
                    raise ValueError(f"{dockerfile}: expected one explicit stable codegen --version pin")
                after = replace_field(before, DOCKER_CODEGEN, matches[0].group(2), target, dockerfile)
                edits.append((dockerfile, before, after))
    return edits


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="repo", required=True)
    addon = commands.add_parser("addon", help="bump the stable add-on matching an exact image")
    addon.add_argument("--image", required=True, help="published add-on image repository, without a tag")
    cli = commands.add_parser("cli", help="bump the runtime dependencies in both CLI templates")
    for command in (addon, cli):
        command.add_argument("--checkout", required=True, type=Path)
        command.add_argument("--version", required=True, type=version)
        behavior = command.add_mutually_exclusive_group()
        behavior.add_argument("--apply", action="store_true", help="write the validated changes locally")
        behavior.add_argument("--check", action="store_true", help="return 1 if a bump is still needed")
    args = parser.parse_args()
    checkout = args.checkout.resolve(strict=True)
    if not checkout.is_dir():
        raise ValueError(f"{checkout}: expected a checkout directory")
    edits = (
        addon_edits(checkout, args.image, args.version)
        if args.repo == "addon"
        else cli_edits(checkout, args.version)
    )
    changed = [(file, before, after) for file, before, after in edits if before != after]
    if not changed:
        print(f"{args.repo}: all selected version pins already match {args.version}")
        return 0
    for file, before, after in changed:
        name = file.relative_to(checkout).as_posix()
        sys.stdout.writelines(difflib.unified_diff(
            before.splitlines(keepends=True), after.splitlines(keepends=True),
            fromfile=f"a/{name}", tofile=f"b/{name}",
        ))
    if args.apply:
        for file, _, after in changed:
            file.write_bytes(after.encode("utf-8"))
    return int(args.check)


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except (OSError, ValueError, KeyError, TypeError, ET.ParseError) as error:
        print(f"Version bump stopped: {error}", file=sys.stderr)
        raise SystemExit(2)
