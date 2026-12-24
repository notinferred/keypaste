#!/usr/bin/env python3
"""Copies a release's public files to a GitHub draft, publishes it once every file matches, and resumes its own draft."""

import errno
import hashlib
import http.client
import json
import os
from pathlib import Path
import re
import socket
import ssl
import sys
import time

REPOSITORY = "notinferred/keypaste"
MAX_FILES = 1000
MAX_FILE_BYTES = 2 * 1024 ** 3 - 1
# GitHub documents no limit. It has refused bodies over 125,000 characters, so this leaves a margin.
MAX_NOTES = 120_000


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def stable(version):
    part = r"(0|[1-9][0-9]*)"
    match = re.fullmatch(r"\.".join([part] * 3), version)
    return bool(match and tuple(map(int, match.groups())) >= (1, 1, 0))


def section(heading, changelog):
    """The Markdown under one heading, or None when the changelog has no such heading."""
    lines = changelog.split("\n")
    count = lines.count(f"## {heading}")
    require(count <= 1, f"expected one ## {heading} heading in CHANGELOG.md")
    if count == 0:
        return None
    start = lines.index(f"## {heading}") + 1
    end = next((i for i in range(start, len(lines)) if lines[i].startswith("## ")), len(lines))
    return "\n".join(lines[start:end]).strip()


def notes(version, changelog, heading=None):
    body = section(heading or version, changelog)
    require(body, f"no CHANGELOG notes under ## {heading or version}")
    base = f"https://github.com/{REPOSITORY}/blob/v{version}/"
    # A release page doesn't resolve the changelog's relative links.
    body = re.sub(r"\]\((?![a-z]+:)(#?)([^)\s]+)\)",
                  lambda link: f"]({base}{'CHANGELOG.md#' if link[1] else ''}{link[2]})", body)
    return shorten(body, f"[Read the rest of these notes]({base}CHANGELOG.md) in the changelog.")


def shorten(body, pointer):
    """Keeps whole entries from the top, and names where the rest is, when GitHub would refuse the length."""
    if len(body) <= MAX_NOTES:
        return body
    lines = body.split("\n")
    room = MAX_NOTES - len(pointer) - 2
    size = keep = 0
    for i, line in enumerate(lines):
        if size > room:
            break
        if line.startswith(("- ", "#")):
            keep = i
        size += len(line) + 1
    while keep and (not lines[keep - 1].strip() or lines[keep - 1].startswith("#")):
        keep -= 1
    return "\n".join([*lines[:keep], "", pointer]).strip()


def sha256(path):
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


class Release:
    def __init__(self, version, commit, changelog, directory, names):
        self.version = version
        self.tag = "v" + version
        self.commit = commit
        self.body = notes(version, changelog)
        self.directory = directory
        require(names and len(names) == len(set(names)), "missing or duplicate release names")
        actual = {path.name for path in directory.iterdir()}
        require(actual == set(names), f"release file list differs by {actual ^ set(names)}")
        require(len(names) <= MAX_FILES, f"GitHub takes {MAX_FILES} files and this release has {len(names)}")
        self.assets = {}
        for name in names:
            path = directory / name
            require(re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._-]*", name) and
                    path.is_file() and not path.is_symlink(), f"unsafe release file {name!r}")
            require(path.stat().st_size <= MAX_FILE_BYTES, f"GitHub takes files under 2 GiB and {name} is larger")
            self.assets[name] = (path.stat().st_size, "sha256:" + sha256(path))


def public_release():
    return Release(sys.argv[2], os.environ["GITHUB_SHA"], Path("CHANGELOG.md").read_text(encoding="utf-8"),
                   Path(sys.argv[3]), sys.stdin.read().splitlines())


class GitHubUnavailable(Exception):
    """A server error or an uncertain write requires another read from GitHub."""


def temporary_transport_failure(error):
    if isinstance(error, socket.gaierror):
        return error.errno == socket.EAI_AGAIN
    return (isinstance(error, (ConnectionError, TimeoutError, ssl.SSLEOFError)) or
            error.errno in (errno.ENETDOWN, errno.ENETUNREACH, errno.EHOSTUNREACH))


def github(method, endpoint, data=None):
    upload = isinstance(data, Path)
    host = "uploads.github.com" if upload else "api.github.com"
    headers = {
        "Authorization": "Bearer " + os.environ["GH_TOKEN"],
        "User-Agent": "keypaste-release",
        "Accept": "application/vnd.github+json",
        "X-GitHub-Api-Version": "2026-03-10",
    }
    connection = http.client.HTTPSConnection(host, timeout=180)
    path = f"/repos/{REPOSITORY}/{endpoint}"
    try:
        if upload:
            headers["Content-Type"] = "application/octet-stream"
            headers["Content-Length"] = str(data.stat().st_size)
            with data.open("rb") as stream:
                connection.request(method, path, stream, headers)
        else:
            headers["Content-Type"] = "application/json"
            connection.request(method, path, json.dumps(data).encode() if data else None, headers)
        response = connection.getresponse()
        if 500 <= response.status < 600:
            raise GitHubUnavailable(f"GitHub {method} {endpoint} returned {response.status}")
        require(response.status == {"POST": 201, "DELETE": 204}.get(method, 200),
                f"GitHub {method} {endpoint} returned {response.status}")
        return None if method == "DELETE" else json.load(response)
    finally:
        connection.close()


def pages(request, endpoint):
    page = 1
    while True:
        items = request("GET", f"{endpoint}?per_page=100&page={page}")
        require(isinstance(items, list), f"invalid GitHub listing for {endpoint}")
        yield from items
        if len(items) < 100:
            return
        page += 1


def same_text(actual, expected):
    return (actual or "").replace("\r\n", "\n").strip() == expected


def mirror(release, request):
    def check_tag():
        ref = request("GET", f"git/ref/tags/{release.tag}")
        named = ref["object"]
        if named["type"] == "tag":
            named = request("GET", f"git/tags/{named['sha']}")["object"]
        require(ref["ref"] == f"refs/tags/{release.tag}" and named["type"] == "commit" and
                named["sha"] == release.commit, f"{release.tag} does not name {release.commit}")

    def find():
        matches = [item for item in pages(request, "releases") if item["tag_name"] == release.tag]
        require(len(matches) <= 1, f"multiple releases for {release.tag}")
        return matches[0] if matches else None

    def check_metadata(item, draft):
        require(item and item["id"] == release_id and item["tag_name"] == release.tag and
                item["name"] == release.tag and same_text(item["body"], release.body) and
                item["draft"] is draft and item["prerelease"] is False,
                f"conflicting GitHub release for {release.tag}")

    def missing_assets(draft):
        missing = set(release.assets)
        for asset in pages(request, f"releases/{release_id}/assets"):
            name = asset["name"]
            require(name in missing, f"unexpected or duplicate GitHub asset {name!r}")
            if draft and asset["state"] != "uploaded":
                # What GitHub leaves of an upload that broke off. It holds the name, so it goes before the file can.
                request("DELETE", f"releases/assets/{asset['id']}")
                continue
            if asset["digest"] is None:
                raise GitHubUnavailable(f"GitHub has no checksum for {name} yet")
            require(asset["state"] == "uploaded" and (asset["size"], asset["digest"]) == release.assets[name],
                    f"GitHub asset {name} differs from dl.keypaste.com")
            missing.remove(name)
        return sorted(missing)

    release_id = None
    creation_attempted = False

    def synchronize():
        nonlocal release_id, creation_attempted
        check_tag()
        item = find()
        if item is None:
            require(release_id is None, f"GitHub release {release_id} disappeared")
            # A stale listing cannot prove that GitHub rejected the first create request.
            if creation_attempted:
                raise GitHubUnavailable(f"{release.tag} draft is still absent after an uncertain create")
            creation_attempted = True
            # No target_commitish: the tag exists, and naming its commit makes GitHub refuse this token with a 404
            # as soon as a workflow changes on main.
            item = request("POST", "releases", {
                "tag_name": release.tag, "name": release.tag,
                "body": release.body, "draft": True, "prerelease": False, "generate_release_notes": False,
            })
            require(item["draft"] is True, "GitHub did not create a draft")
        if release_id is None:
            release_id = item["id"]
            require(type(release_id) is int and release_id > 0, "invalid GitHub release ID")
        endpoint = f"releases/{release_id}"
        if item["draft"] is True:
            check_metadata(item, True)
            for name in missing_assets(draft=True):
                request("POST", f"{endpoint}/assets?name={name}", release.directory / name)
            check_metadata(find(), True)
            if missing_assets(draft=True):
                raise GitHubUnavailable("the GitHub draft is incomplete")
            check_tag()
            request("PATCH", endpoint, {"draft": False, "make_latest": "legacy"})
            item = find()
            if item and item["draft"] is True:
                raise GitHubUnavailable(f"{release.tag} still reads as a draft after publishing")
        check_metadata(item, False)
        require(not missing_assets(draft=False), "published GitHub release is incomplete")
        check_tag()

    # A lost response leaves the write uncertain. Read the tag, release and assets afresh before any further write.
    for delay in (2, 4, None):
        try:
            synchronize()
            return
        except (GitHubUnavailable, http.client.IncompleteRead, OSError) as error:
            if delay is None or (isinstance(error, OSError) and not temporary_transport_failure(error)):
                raise
            reason = str(error) or type(error).__name__
            print(f"GitHub mirror interrupted ({reason}). Rechecking in {delay}s.", file=sys.stderr)
            time.sleep(delay)


def publish(release, env, request):
    require(stable(release.version), "the mirror requires a finished version from 1.1.0")
    require(env.get("GITHUB_REPOSITORY") == REPOSITORY and env.get("GITHUB_REF") == f"refs/tags/{release.tag}" and
            re.fullmatch("[a-f0-9]{40}", release.commit), "the mirror requires the release's own tag")
    mirror(release, request)


if __name__ == "__main__":
    if len(sys.argv) != 4 or sys.argv[1] != "--publish":
        sys.exit("usage: publish-github-release.sh --publish <version> <dir>")
    if not stable(sys.argv[2]):
        sys.exit(print(f"{sys.argv[2]} is not copied: GitHub releases start with 1.1.0 and hold finished versions"))
    release = public_release()
    publish(release, os.environ, github)
    print(f"Verified https://github.com/{REPOSITORY}/releases/tag/{release.tag} ({len(release.assets)} files)")
