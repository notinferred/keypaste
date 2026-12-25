#!/usr/bin/env python3
"""Exercises the GitHub release path with local files and an in-memory GitHub API."""

import hashlib
import http.client
import io
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import call, patch

import github_release
from github_release import GitHubUnavailable, Release, github, mirror, notes, public_release, publish, section, sha256, stable


class GitHub:
    """Keeps the draft and uploaded hashes even if the client loses a response."""

    def __init__(self, release):
        self.ref = {"ref": "refs/tags/" + release.tag, "object": {"type": "commit", "sha": release.commit}}
        self.releases = []
        self.assets = []
        self.uploads = 0
        self.annotated = {}
        self.writes = []

    def request(self, method, path, data=None):
        if method == "GET":
            if path == "git/ref/" + self.ref["ref"][5:]:
                return self.ref
            if path.startswith("git/tags/"):
                return self.annotated[path[9:]]
            endpoint, page = path.split("?per_page=100&page=")
            rows = {"releases": self.releases, "releases/42/assets": self.assets}[endpoint]
            end = int(page) * 100
            return rows[end - 100:end]
        self.writes.append((method, path))
        if method == "DELETE":
            left = [row for row in self.assets if path != f"releases/assets/{row['id']}"]
            if len(left) == len(self.assets):
                raise AssertionError(f"nothing to delete at {path}")
            self.assets = left
            return None
        if method == "POST" and path == "releases":
            # GitHub's answer to the workflow token once a workflow on main differs from the named commit's.
            if "target_commitish" in data:
                raise ValueError("GitHub POST releases returned 404")
            self.releases.append({"id": 42, **data})
            return self.releases[-1]
        if method == "POST" and path == "releases/42/assets?name=" + data.name:
            if any(row["name"] == data.name for row in self.assets):
                raise ValueError(f"GitHub POST {path} returned 422")
            self.uploads += 1
            self.assets.append({"id": self.uploads, "name": data.name, "state": "uploaded", "size": data.stat().st_size,
                                "digest": "sha256:" + sha256(data)})
            return self.assets[-1]
        if method == "PATCH" and path == "releases/42" and data == {"draft": False, "make_latest": "legacy"}:
            self.releases[-1].update(data)
            return self.releases[-1]
        raise AssertionError(f"unexpected write {method} {path}")


class MirrorTests(unittest.TestCase):
    def setUp(self):
        sleep = patch("github_release.time.sleep")
        self.sleep = sleep.start()
        self.addCleanup(sleep.stop)
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.directory = Path(temp.name)
        self.files = {"archive.tar.gz": b"\x00\xff\r\n", "archive.tar.gz.sha256": b"sum\n",
                      "SHA256SUMS": b"all\n", "manifest.json": b"{}", "bundle.sigstore.jsonl": b"{}\n"}
        for name, content in self.files.items():
            (self.directory / name).write_bytes(content)
        self.body = "### New\n\n- A \u2713 and `code`  \n  with a second line."
        self.changelog = f"## Unreleased\n\nFuture\n\n## 1.1.0\n\n{self.body}\n\n## 1.1.0-rc.1\n\nEarlier\n"
        self.release = self.read_release()
        self.api = GitHub(self.release)
        self.env = {"GITHUB_REPOSITORY": "notinferred/keypaste", "GITHUB_REF": "refs/tags/v1.1.0"}

    def read_release(self):
        return Release("1.1.0", "a" * 40, self.changelog, self.directory, list(self.files))

    def publish(self):
        publish(self.release, self.env, self.api.request)

    def test_exact_notes_and_bytes_and_no_write_on_retry(self):
        self.publish()
        item, = self.api.releases
        self.assertEqual((item["tag_name"], item["body"]), ("v1.1.0", self.body))
        self.assertFalse(item["prerelease"] or item["draft"] or item["generate_release_notes"])
        self.assertEqual({row["name"]: row["digest"] for row in self.api.assets},
                         {name: "sha256:" + hashlib.sha256(data).hexdigest() for name, data in self.files.items()})
        self.api.writes.clear()
        self.publish()
        self.assertEqual(self.api.writes, [])

    def test_notes_require_a_unique_nonempty_exact_section(self):
        for text in ("## 1.1.0-rc.1\nCandidate", "## 1.1.01\nOther", "## 1.1.0\n\n## Earlier\nPrior",
                     self.changelog + "\n## 1.1.0\nAgain"):
            with self.subTest(text=text), self.assertRaises(ValueError):
                notes("1.1.0", text)
        self.assertEqual(notes("1.1.0-rc.1", self.changelog), "Earlier")

    def test_only_a_finished_version_at_its_own_tag_in_this_repository(self):
        for version in ("1.0.99", "1.1.0-rc.1", "1.1.0-beta", "1.1.0+1", "1.1.00", "1.1", ""):
            with self.subTest(version=version), self.assertRaisesRegex(ValueError, "finished version"):
                self.release.version = version
                self.publish()
        self.assertTrue(stable("1.10.0") and stable("2.0.0"))
        self.release = self.read_release()
        for field, value in (("GITHUB_REPOSITORY", "fork/keypaste"), ("GITHUB_REF", "refs/heads/main"),
                             ("GITHUB_REF", "refs/tags/v1.1.1")):
            with self.subTest(field=field), self.assertRaises(ValueError):
                publish(self.release, {**self.env, field: value}, self.api.request)
        self.api.ref["object"]["sha"] = "b" * 40
        with self.assertRaisesRegex(ValueError, "does not name"):
            self.publish()
        self.api.ref["object"] = {"type": "tag", "sha": "c" * 40}
        self.api.annotated["c" * 40] = {"object": {"type": "commit", "sha": "b" * 40}}
        with self.assertRaisesRegex(ValueError, "does not name"):
            self.publish()
        self.assertEqual(self.api.writes, [])

    def test_an_annotated_tag_is_followed_to_its_commit(self):
        self.api.ref["object"] = {"type": "tag", "sha": "c" * 40}
        self.api.annotated["c" * 40] = {"object": {"type": "commit", "sha": self.release.commit}}
        self.publish()
        self.assertFalse(self.api.releases[0]["draft"])

    def test_a_tag_moved_or_a_draft_still_listed_after_publishing_is_not_reported_as_done(self):
        for fault in ("moved", "stale"):
            api = GitHub(self.release)

            def after(method, path, data=None):
                response = api.request(method, path, data)
                if method == "PATCH":
                    if fault == "moved":
                        api.ref["object"]["sha"] = "b" * 40
                    elif self.sleep.call_count == 0:
                        api.releases[0]["draft"] = True
                return response

            self.sleep.reset_mock()
            with self.subTest(fault=fault):
                if fault == "moved":
                    with self.assertRaisesRegex(ValueError, "does not name"):
                        publish(self.release, self.env, after)
                else:
                    publish(self.release, self.env, after)
                    self.sleep.assert_called_once_with(2)
                    self.assertFalse(api.releases[0]["draft"])

    def test_the_workflow_keeps_the_copy_apart_from_the_release(self):
        text = Path(".github/workflows/release.yml").read_text(encoding="utf-8")
        jobs = dict(zip(*[iter(re.split(r"(?m)^  ([a-z-]+):\n", text.split("\njobs:\n")[1])[1:])] * 2))
        self.assertIn("\npermissions:\n  contents: read\n\n", text.split("\njobs:\n")[0])
        live, rehearsal = jobs["mirror"], jobs["rehearse-mirror"]
        after_publish = "!cancelled() && needs.publish.result == 'success' && needs.guard.outputs.suffix "
        self.assertIn(f"if: ${{{{ {after_publish}== '' }}}}\n", live)
        self.assertIn(f"if: ${{{{ {after_publish}!= '' }}}}\n", rehearsal)
        self.assertIn("\n    continue-on-error: true\n", rehearsal)
        self.assertIn("    permissions:\n      contents: read\n    env:", rehearsal)
        self.assertIn("--rehearse", rehearsal)
        self.assertNotIn("--publish", rehearsal)
        self.assertEqual([name for name, body in jobs.items() if "contents: write" in body], ["mirror"])
        for name, body in jobs.items():
            self.assertNotRegex(body, r"needs:.*mirror", f"{name} waits for the copy")
        for body in (live, rehearsal):
            before, download, copy = body.split("      - name: ")
            self.assertNotIn("GH_TOKEN", before + download)
            self.assertIn("GH_TOKEN", copy)
            job, *steps = map(int, re.findall(r"timeout-minutes: (\d+)", body))
            self.assertEqual(len(steps), 2)
            self.assertLess(sum(steps), job)

    def test_the_directory_must_hold_exactly_the_listed_files(self):
        extra = self.directory / ".hidden"
        extra.touch()
        with self.assertRaisesRegex(ValueError, "file list"):
            self.read_release()
        extra.unlink()
        for name, data in self.files.items():
            path = self.directory / name
            path.unlink()
            with self.assertRaisesRegex(ValueError, "file list"):
                self.read_release()
            path.write_bytes(data)
        (self.directory / "SHA256SUMS").unlink()
        (self.directory / "SHA256SUMS").symlink_to("manifest.json")
        with self.assertRaisesRegex(ValueError, "unsafe"):
            self.read_release()

    def test_what_github_would_not_take_is_refused_before_any_write(self):
        for limit, value, reason in (("MAX_FILES", 4, "4 files"), ("MAX_FILE_BYTES", 3, "under 2 GiB")):
            with self.subTest(limit=limit), patch.object(github_release, limit, value), \
                    self.assertRaisesRegex(ValueError, reason):
                self.read_release()

    def test_relative_links_lead_to_the_tagged_files(self):
        text = ("## 1.1.0\n\n[a](docs/x.md#y) [b](SECURITY.md) [c](#new) [d](https://example.com/z) "
                "[e](mailto:a@example.com)")
        base = "https://github.com/notinferred/keypaste/blob/v1.1.0/"
        self.assertEqual(notes("1.1.0", text), f"[a]({base}docs/x.md#y) [b]({base}SECURITY.md) "
                         f"[c]({base}CHANGELOG.md#new) [d](https://example.com/z) [e](mailto:a@example.com)")

    def test_notes_too_long_for_github_keep_whole_entries_and_link_to_the_rest(self):
        entries = [f"- **Entry {i}:** {'x' * 200}\n  and more." for i in range(6)]
        text = "## 1.1.0\n\nIntro.\n\n### New\n\n" + "\n".join(entries[:3]) + "\n\n### Fixed\n\n" + "\n".join(entries[3:])
        whole = notes("1.1.0", text)
        with patch.object(github_release, "MAX_NOTES", len(whole)):
            self.assertEqual(notes("1.1.0", text), whole)
        pointer = "[Read the rest of these notes](https://github.com/notinferred/keypaste/blob/v1.1.0/CHANGELOG.md)"
        seen = set()
        for limit in range(200, len(whole)):
            with patch.object(github_release, "MAX_NOTES", limit):
                body = notes("1.1.0", text)
            self.assertLessEqual(len(body), limit)
            kept, _, rest = body.rpartition("\n\n")
            self.assertTrue(rest.startswith(pointer))
            self.assertTrue(whole.startswith(kept))
            self.assertTrue(kept == "Intro." or kept.endswith("and more."), kept[-40:])
            seen.add(kept.count("- **Entry"))
        self.assertEqual(seen, {0, 1, 2, 3, 4, 5})

    def test_an_upload_that_broke_off_is_cleared_from_the_draft_and_sent_again(self):
        broken = "releases/42/assets?name=archive.tar.gz"

        def interrupted(method, path, data=None):
            response = self.api.request(method, path, data)
            if path == broken and self.api.uploads == len(self.files):
                raise AssertionError("uploaded twice in one attempt")
            if path == broken and response["id"] and len(self.sleep.call_args_list) == 0:
                response.update(state="starter", size=0, digest=None)
                raise GitHubUnavailable("502")
            return response

        publish(self.release, self.env, interrupted)
        self.assertEqual([path for method, path in self.api.writes if method == "DELETE"], ["releases/assets/2"])
        self.assertEqual({row["name"]: row["digest"] for row in self.api.assets},
                         {name: digest for name, (_, digest) in self.release.assets.items()})
        self.assertFalse(self.api.releases[0]["draft"])

    def test_a_published_release_never_loses_a_file(self):
        self.publish()
        self.api.assets[0]["state"] = "starter"
        self.api.writes.clear()
        with self.assertRaisesRegex(ValueError, "differs"):
            self.publish()
        self.assertEqual(self.api.writes, [])

    def test_a_file_github_has_no_checksum_for_is_never_published(self):
        def unhashed(method, path, data=None):
            response = self.api.request(method, path, data)
            if self.api.assets:
                self.api.assets[0]["digest"] = None
            return response

        with self.assertRaisesRegex(GitHubUnavailable, "no checksum"):
            publish(self.release, self.env, unhashed)
        self.assertTrue(self.api.releases[0]["draft"])

    def test_line_endings_github_changes_are_not_a_conflict(self):
        self.publish()
        self.api.releases[0]["body"] = self.body.replace("\n", "\r\n") + "\r\n"
        self.api.writes.clear()
        self.publish()
        self.assertEqual(self.api.writes, [])

    def test_lost_write_responses_restart_from_observed_state(self):
        for write, error in ((("POST", "releases"), TimeoutError()),
                             (("POST", "releases/42/assets?name=archive.tar.gz"), GitHubUnavailable("502")),
                             (("PATCH", "releases/42"), http.client.IncompleteRead(b"partial"))):
            api = GitHub(self.release)
            calls = []
            self.sleep.reset_mock()

            def interrupted(method, path, data=None):
                calls.append((method, path))
                response = api.request(method, path, data)
                if (method, path) == write:
                    raise error
                return response

            with self.subTest(write=write):
                publish(self.release, self.env, interrupted)
                self.sleep.assert_called_once_with(2)
                start = calls.index(write) + 1
                self.assertEqual(calls[start:start + 3], [
                    ("GET", "git/ref/tags/v1.1.0"), ("GET", "releases?per_page=100&page=1"),
                    ("GET", "releases/42/assets?per_page=100&page=1")])
                self.assertEqual(api.writes.count(write), 1)
                self.assertEqual(len(api.writes), len(self.files) + 2)
                self.assertFalse(api.releases[0]["draft"])

    def test_lost_creation_reply_never_repeats_the_post_when_listings_are_stale(self):
        for stale_reads in (1, 2):
            api = GitHub(self.release)
            self.sleep.reset_mock()
            reads = 0

            def delayed(method, path, data=None):
                nonlocal reads
                response = api.request(method, path, data)
                if (method, path) == ("POST", "releases"):
                    raise TimeoutError()
                if api.releases and method == "GET" and path.startswith("releases?"):
                    reads += 1
                    if reads <= stale_reads:
                        return []
                return response

            with self.subTest(stale_reads=stale_reads):
                if stale_reads == 1:
                    publish(self.release, self.env, delayed)
                    self.assertFalse(api.releases[0]["draft"])
                    self.assertEqual(len(api.assets), len(self.files))
                else:
                    with self.assertRaisesRegex(GitHubUnavailable, "draft is still absent"):
                        publish(self.release, self.env, delayed)
                    self.assertEqual(reads, 2)
                    self.assertEqual(api.writes, [("POST", "releases")])
                    self.assertTrue(api.releases[0]["draft"])
                self.assertEqual(api.writes.count(("POST", "releases")), 1)
                self.assertEqual(self.sleep.call_args_list, [call(2), call(4)])

    def test_uncommitted_writes_resume_only_after_reading_the_draft_again(self):
        failures = {"releases/42/assets?name=archive.tar.gz", "releases/42"}
        calls = []

        def interrupted(method, path, data=None):
            if path in failures:
                failures.remove(path)
                calls.clear()
                raise ConnectionRefusedError()
            if method == "GET":
                calls.append(path)
            elif path in ("releases/42/assets?name=archive.tar.gz", "releases/42"):
                self.assertEqual(calls[:3], ["git/ref/tags/v1.1.0", "releases?per_page=100&page=1",
                                             "releases/42/assets?per_page=100&page=1"])
            return self.api.request(method, path, data)

        publish(self.release, self.env, interrupted)
        self.assertEqual(self.sleep.call_args_list, [call(2), call(4)])
        self.assertEqual(len(self.api.writes), len(self.files) + 2)
        self.assertFalse(self.api.releases[0]["draft"])

    def test_interrupted_upload_exhausts_retries_then_resumes_only_missing_assets(self):
        def interrupted(method, path, data=None):
            response = self.api.request(method, path, data)
            if len(self.api.assets) == 2:
                raise TimeoutError()
            return response

        with self.assertRaises(TimeoutError):
            publish(self.release, self.env, interrupted)
        self.assertEqual(self.sleep.call_args_list, [call(2), call(4)])
        self.assertTrue(self.api.releases[0]["draft"])
        self.publish()
        self.assertEqual(len(self.api.assets), len(self.files))
        self.assertEqual(len(self.api.releases), 1)

    def test_retry_refuses_a_changed_tag_or_a_replaced_draft(self):
        for fault in ("tag", "draft", "absent"):
            api = GitHub(self.release)
            self.sleep.reset_mock()

            def interrupted(method, path, data=None):
                result = api.request(method, path, data)
                if method == "POST" and api.assets:
                    if fault == "tag":
                        api.ref["object"]["sha"] = "b" * 40
                    elif fault == "draft":
                        api.releases[0]["id"] = 43
                    else:
                        api.releases.clear()
                    raise ConnectionResetError()
                return result

            with self.subTest(fault=fault):
                with self.assertRaises(ValueError):
                    publish(self.release, self.env, interrupted)
                self.sleep.assert_called_once_with(2)
                self.assertEqual(len(api.writes), 2)

    def test_http_retries_server_errors_only_and_stops_after_three_attempts(self):
        for status in (400, 401, 403, 409, 422, 500, 503):
            self.sleep.reset_mock()
            with self.subTest(status=status), patch("http.client.HTTPSConnection") as connect, \
                    patch.dict(os.environ, GH_TOKEN="fixture"):
                connect.return_value.getresponse.return_value.status = status
                with self.assertRaisesRegex(GitHubUnavailable if status >= 500 else ValueError, str(status)):
                    publish(self.release, self.env, github)
                self.assertEqual(connect.call_count, 3 if status >= 500 else 1)
                self.assertEqual(self.sleep.call_args_list, [call(2), call(4)] if status >= 500 else [])

    def test_permission_failure_is_permanent(self):
        def denied(*args):
            raise PermissionError()

        with self.assertRaises(PermissionError):
            publish(self.release, self.env, denied)
        self.sleep.assert_not_called()

    def test_corrupt_or_incomplete_draft_is_never_published(self):
        for fault in ("missing", "extra", "duplicate", "changed", "starter", "moved-tag", "notes"):
            self.sleep.reset_mock()
            self.api = GitHub(self.release)

            def damaged(method, path, data=None):
                result = self.api.request(method, path, data)
                if method == "POST" and len(self.api.assets) == len(self.files):
                    if fault == "missing":
                        self.api.assets.pop()
                    elif fault == "extra":
                        self.api.assets.append({"name": ".secret"})
                    elif fault == "duplicate":
                        self.api.assets.append(self.api.assets[0])
                    elif fault == "changed":
                        self.api.assets[0]["digest"] = "sha256:" + "0" * 64
                    elif fault == "starter":
                        self.api.assets[0]["state"] = "starter"
                    elif fault == "moved-tag":
                        self.api.ref["object"]["sha"] = "b" * 40
                    else:
                        self.api.releases[0]["body"] += "\nUnexpected"
                return result

            with self.subTest(fault=fault), self.assertRaises((ValueError, GitHubUnavailable)):
                publish(self.release, self.env, damaged)
            self.assertTrue(self.api.releases[0]["draft"])
            self.assertEqual(self.sleep.call_count, 2 if fault in ("missing", "starter") else 0)

    def test_no_write_to_conflicting_draft_or_published_release(self):
        self.publish()
        item = self.api.releases[0]
        self.api.writes.clear()
        for draft in (False, True):
            for change in ({"body": "Other"}, {"prerelease": True}, {"name": "Other"}):
                self.api.releases = [{**item, "draft": draft, **change}]
                with self.assertRaisesRegex(ValueError, "conflicting"):
                    self.publish()
        self.api.releases = [item, item]
        with self.assertRaisesRegex(ValueError, "multiple"):
            self.publish()
        self.api.releases = [item]
        self.api.assets.pop()
        with self.assertRaisesRegex(ValueError, "incomplete"):
            self.publish()
        self.assertFalse(self.api.writes)
        self.sleep.assert_not_called()

    def test_later_pages_cannot_hide_a_release_or_extra_asset(self):
        self.publish()
        self.api.writes.clear()
        self.api.releases[:0] = [{"tag_name": "unrelated"}] * 100
        self.publish()
        self.assertFalse(self.api.writes)
        for i in range(100):
            name = f"new-target-{i}"
            self.release.assets[name] = self.release.assets["SHA256SUMS"]
            self.api.assets.insert(0, {**self.api.assets[0], "name": name})
        self.api.assets.append({"name": "unexpected"})
        with self.assertRaisesRegex(ValueError, "unexpected"):
            mirror(self.release, self.api.request)

    def test_http_upload_is_raw_and_never_follows_a_redirect_with_the_token(self):
        name = "archive.tar.gz"
        path = "releases/42/assets?name=" + name
        with patch("http.client.HTTPSConnection") as connect, patch.dict(os.environ, GH_TOKEN="fixture"):
            connection = connect.return_value
            connection.request.side_effect = lambda method, url, stream, headers: self.assertEqual(
                (method, url, stream.read(), headers["Content-Type"], headers["Content-Length"]),
                ("POST", "/repos/notinferred/keypaste/" + path, self.files[name], "application/octet-stream", "4"))
            response = io.BytesIO(b"{}")
            response.status = 201
            connection.getresponse.return_value = response
            self.assertEqual(github("POST", path, self.directory / name), {})
            self.assertEqual(connect.call_args.args[0], "uploads.github.com")
            response.status = 302
            with self.assertRaisesRegex(ValueError, "302"):
                github("POST", path, self.directory / name)
            self.assertEqual(connect.call_count, 2)

    def test_every_public_file_of_every_component_comes_from_the_release_definition(self):
        root = self.directory / "checkout"
        (root / "scripts/lib").mkdir(parents=True)
        wrapper = "scripts/publish-github-release.sh"
        completion = "scripts/release-completion.sh"
        for name in (wrapper, completion, "scripts/verify-github-release.py", "scripts/github_release.py",
                     "scripts/lib/release-targets.jq", "scripts/lib/published-by.jq", "release-targets.json"):
            shutil.copy(name, root / name)
        (root / "CHANGELOG.md").write_text(self.changelog, encoding="utf-8")
        # Stands in for the download: it serves what release-completion.sh names, as verify-provenance.sh does.
        serve = root / "scripts/verify-provenance.sh"
        serve.write_text("""#!/usr/bin/env bash
set -euo pipefail
mkdir -p "$4"
[ -z "${UNATTESTED:-}" ] || exit 1
for field in names manifest-name bundle-name; do
  scripts/release-completion.sh --component "$2" "$field" "$3"
done | while read -r name; do printf '%s' "$name" > "$4/$name"; done
""")
        serve.chmod(0o755)
        env = {k: os.environ[k] for k in ("PATH", "TMPDIR", "HOME") if k in os.environ}
        env.update(COMPONENTS="cli app", GITHUB_SHA=self.release.commit)

        def run(*args, **more):
            return subprocess.run(args, cwd=root, text=True, env={**env, **more}, capture_output=True,
                                  stdin=subprocess.DEVNULL, timeout=30)

        definition = json.loads((root / "release-targets.json").read_text())
        rids = {target["rid"] for component in definition["components"].values()
                for target in component["targets"] if target.get("publish") != "none"}
        public = root / "public"
        self.assertEqual(run(wrapper, "--download", "1.1.0", public).returncode, 0)
        self.assertNotEqual(run(wrapper, "--download", "1.1.0", root / "refused", UNATTESTED="1").returncode, 0)
        served = {path.name for path in public.iterdir()}
        for rid in rids:
            self.assertTrue([name for name in served if f"-{rid}." in name], f"no file for {rid}")
        # The real wrapper lists the files. Its publisher is replaced by one that prints what it was given.
        (root / "scripts/github_release.py").write_text("import sys; sys.stdout.write(sys.stdin.read())")
        listed = run(wrapper, "--publish", "1.1.0", public)
        self.assertEqual((listed.returncode, set(listed.stdout.split())), (0, served))
        (root / "scripts/verify-github-release.py").write_text("print('rehearsed')")
        self.assertEqual(run(wrapper, "--rehearse", "1.1.0", public).stdout, "rehearsed\n")
        for broken in ({"COMPONENTS": ""}, {"COMPONENTS": "cli other"}):
            result = run(wrapper, "--publish", "1.1.0", public, **broken)
            self.assertNotEqual(result.returncode, 0)
            self.assertEqual(result.stdout, "", "a partial list reached the publisher")


def rehearse():
    """Copies the candidate to the in-memory GitHub. Only the tag is read from the real one."""
    release = public_release()
    fake = GitHub(release)
    mirror(release, lambda method, path, data=None:
           github(method, path) if path.startswith("git/") else fake.request(method, path, data))
    changelog = Path("CHANGELOG.md").read_text(encoding="utf-8")
    # A candidate's own section is short. The finished version's notes are still under one of these.
    for heading in (release.version.split("-")[0], "Unreleased"):
        if section(heading, changelog):
            body = notes(release.version, changelog, heading)
            state = "shortened, with a link to the rest" if "[Read the rest of these notes]" in body else "whole"
            print(f"Notes under ## {heading}: {len(body)} characters, {state}")
    print(f"Rehearsed {release.tag} with {len(release.assets)} files. Nothing was written to GitHub")


if __name__ == "__main__":
    if sys.argv[1:2] == ["--rehearse"]:
        rehearse()
    else:
        unittest.main()
