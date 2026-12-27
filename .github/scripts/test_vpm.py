import copy
import hashlib
import io
import json
from pathlib import Path
import unittest
import zipfile

import vpm


class DistributionTests(unittest.TestCase):
    def setUp(self):
        self.settings = dict(vpm.config(), distributionReady=True)
        self.manifest = json.loads((vpm.ROOT / "package.json").read_text(encoding="utf-8"))
        self.listing = {"packages": {}}
        self.name = f'{self.manifest["name"]}-{self.manifest["version"]}.zip'
        self.tag_prefix = self.settings["tagPrefix"]
        self.release = {
            "draft": False, "prerelease": bool(vpm.SEMVER.fullmatch(self.manifest["version"]).group(4)),
            "tag_name": self.tag_prefix + self.manifest["version"],
            "assets": [{"name": self.name, "browser_download_url":
                        f'https://github.com/{self.settings["repository"]}/releases/download/{self.tag_prefix}{self.manifest["version"]}/{self.name}'}]
        }
        self.release["assets"].append({
            "name": self.name[:-4] + "-source.zip",
            "browser_download_url": self.release["assets"][0]["browser_download_url"][:-4] + "-source.zip"
        })

    def archive(self, manifest=None):
        stream = io.BytesIO()
        with zipfile.ZipFile(stream, "w") as archive:
            archive.writestr("package.json", json.dumps(manifest or self.manifest))
        return stream.getvalue()

    def test_published_fork_records_actual_hash(self):
        data = self.archive()
        vpm.add_release(self.listing, self.release, self.settings, lambda _: data)
        manifest = self.listing["packages"][self.manifest["name"]]["versions"][self.manifest["version"]]
        self.assertEqual(manifest["zipSHA256"], hashlib.sha256(data).hexdigest())
        self.assertNotIn(vpm.UPSTREAM, manifest.get("legacyPackages", []))

    def test_independent_package_rejects_upstream_legacy_packages(self):
        for forbidden in (vpm.UPSTREAM, self.settings["legacyPackageId"]):
            with self.subTest(forbidden=forbidden):
                manifest = dict(self.manifest, legacyPackages=[forbidden])
                with self.assertRaisesRegex(ValueError, "legacyPackages"):
                    vpm.validate(manifest, self.settings)

    def test_legacy_fork_release_remains_in_vpm_listing_alongside_new_package(self):
        legacy_id = self.settings["legacyPackageId"]
        legacy_manifest = dict(self.manifest, name=legacy_id, version="1.3.8", legacyPackages=[vpm.UPSTREAM])
        legacy_name = f"{legacy_id}-1.3.8.zip"
        legacy_release = {
            "draft": False,
            "prerelease": False,
            "tag_name": "fork-v1.3.8",
            "assets": [
                {"name": legacy_name, "browser_download_url": f'https://github.com/{self.settings["repository"]}/releases/download/fork-v1.3.8/{legacy_name}'},
                {"name": f"{legacy_id}-1.3.8-source.zip", "browser_download_url": f'https://github.com/{self.settings["repository"]}/releases/download/fork-v1.3.8/{legacy_id}-1.3.8-source.zip'},
            ],
        }
        vpm.add_release(self.listing, legacy_release, self.settings, lambda _: self.archive(legacy_manifest))
        self.assertIn("1.3.8", self.listing["packages"][legacy_id]["versions"])

    def test_new_and_historical_tag_prefixes_are_handled_correctly(self):
        self.assertEqual(self.settings["tagPrefix"], "meshia-kai-v")
        # Historical fork-v prereleases of io.github.drcain1.meshia-kai (e.g. 1.4.0-beta.1/2) stay valid.
        historical_manifest = dict(self.manifest, version="1.4.0-beta.2")
        historical_name = f'{historical_manifest["name"]}-1.4.0-beta.2.zip'
        historical = {
            "draft": False,
            "prerelease": True,
            "tag_name": "fork-v1.4.0-beta.2",
            "assets": [
                {"name": historical_name, "browser_download_url": f'https://github.com/{self.settings["repository"]}/releases/download/fork-v1.4.0-beta.2/{historical_name}'},
                {"name": f'{historical_manifest["name"]}-1.4.0-beta.2-source.zip', "browser_download_url": f'https://github.com/{self.settings["repository"]}/releases/download/fork-v1.4.0-beta.2/{historical_manifest["name"]}-1.4.0-beta.2-source.zip'},
            ],
        }
        vpm.add_release(self.listing, historical, self.settings, lambda _: self.archive(historical_manifest))
        self.assertIn("1.4.0-beta.2", self.listing["packages"][self.manifest["name"]]["versions"])

        # New stable meshia-kai-v tag succeeds alongside the historical prerelease.
        stable_manifest = dict(self.manifest, version="1.4.0")
        stable_name = f'{stable_manifest["name"]}-1.4.0.zip'
        stable_release = {
            "draft": False,
            "prerelease": False,
            "tag_name": "meshia-kai-v1.4.0",
            "assets": [
                {"name": stable_name, "browser_download_url": f'https://github.com/{self.settings["repository"]}/releases/download/meshia-kai-v1.4.0/{stable_name}'},
                {"name": f'{stable_manifest["name"]}-1.4.0-source.zip', "browser_download_url": f'https://github.com/{self.settings["repository"]}/releases/download/meshia-kai-v1.4.0/{stable_manifest["name"]}-1.4.0-source.zip'},
            ],
        }
        vpm.add_release(self.listing, stable_release, self.settings, lambda _: self.archive(stable_manifest))
        self.assertIn("1.4.0", self.listing["packages"][self.manifest["name"]]["versions"])

        # Modern versions (>= 1.4.0-beta.3 / stable 1.4.0+) of io.github.drcain1.meshia-kai
        # must reject the historical fork-v prefix so an accidental fork-v tag cannot enter the feed.
        for bad_version, is_pre in (("1.4.0-beta.3", True), ("1.4.0", False), ("1.4.1", False)):
            bad_manifest = dict(self.manifest, version=bad_version)
            bad_name = f'{bad_manifest["name"]}-{bad_version}.zip'
            bad_release = {
                "draft": False,
                "prerelease": is_pre,
                "tag_name": f"fork-v{bad_version}",
                "assets": [
                    {"name": bad_name, "browser_download_url": f'https://github.com/{self.settings["repository"]}/releases/download/fork-v{bad_version}/{bad_name}'},
                    {"name": f'{bad_manifest["name"]}-{bad_version}-source.zip', "browser_download_url": f'https://github.com/{self.settings["repository"]}/releases/download/fork-v{bad_version}/{bad_manifest["name"]}-{bad_version}-source.zip'},
                ],
            }
            with self.assertRaisesRegex(ValueError, "Release tag"):
                vpm.add_release(self.listing, bad_release, self.settings, lambda _: self.archive(bad_manifest))

        # Legacy 1.3.x package ID must keep its legacy fork-v tag prefix.
        legacy_id = self.settings["legacyPackageId"]
        legacy_manifest = dict(self.manifest, name=legacy_id, version="1.3.9", legacyPackages=[vpm.UPSTREAM])
        legacy_name = f"{legacy_id}-1.3.9.zip"
        wrong_legacy_tag = {
            "draft": False,
            "prerelease": False,
            "tag_name": "meshia-kai-v1.3.9",
            "assets": [
                {"name": legacy_name, "browser_download_url": f'https://github.com/{self.settings["repository"]}/releases/download/meshia-kai-v1.3.9/{legacy_name}'},
                {"name": f"{legacy_id}-1.3.9-source.zip", "browser_download_url": f'https://github.com/{self.settings["repository"]}/releases/download/meshia-kai-v1.3.9/{legacy_id}-1.3.9-source.zip'},
            ],
        }
        with self.assertRaisesRegex(ValueError, "Release tag"):
            vpm.add_release(self.listing, wrong_legacy_tag, self.settings, lambda _: self.archive(legacy_manifest))

    def test_drafts_and_inherited_releases_never_download(self):
        def fail(_):
            self.fail("Excluded release was downloaded")
        vpm.add_release(self.listing, dict(self.release, draft=True), self.settings, fail)
        inherited = dict(self.release, assets=[{"name": vpm.UPSTREAM + "-3.2.0.zip"}])
        vpm.add_release(self.listing, inherited, self.settings, fail)
        self.assertEqual(self.listing, {"packages": {}})

    def test_release_gate_blocks_fork_publication(self):
        with self.assertRaisesRegex(ValueError, "Public distribution is disabled"):
            vpm.add_release(self.listing, self.release, dict(self.settings, distributionReady=False))

    def test_fork_named_zip_cannot_contain_upstream_manifest(self):
        manifest = dict(self.manifest, name=vpm.UPSTREAM)
        with self.assertRaisesRegex(ValueError, "identity"):
            vpm.add_release(self.listing, self.release, self.settings, lambda _: self.archive(manifest))

    def test_wrong_tag_or_prerelease_flag_fails(self):
        for release in (
            dict(self.release, tag_name="3.2.0"),
            dict(self.release, tag_name="v" + self.manifest["version"]),
            dict(self.release, tag_name="MeshiaKai-v" + self.manifest["version"]),
            dict(self.release, prerelease=not self.release["prerelease"]),
        ):
            with self.subTest(release=release), self.assertRaises(ValueError):
                vpm.add_release(self.listing, release, self.settings, lambda _: self.archive())

    def test_asset_outside_fork_is_rejected(self):
        release = copy.deepcopy(self.release)
        release["assets"][0]["browser_download_url"] = "https://github.com/RamType0/Meshia.MeshSimplification/releases/download/3.2.0/package.zip"
        with self.assertRaisesRegex(ValueError, "fork repository"):
            vpm.add_release(self.listing, release, self.settings)

    def test_duplicate_versions_fail(self):
        vpm.add_release(self.listing, self.release, self.settings, lambda _: self.archive())
        with self.assertRaisesRegex(ValueError, "Duplicate"):
            vpm.add_release(self.listing, self.release, self.settings, lambda _: self.archive())

    def test_missing_source_archive_blocks_listing(self):
        release = dict(self.release, assets=self.release["assets"][:1])
        with self.assertRaisesRegex(ValueError, "source archive"):
            vpm.add_release(self.listing, release, self.settings, lambda _: self.archive())

    def test_distribution_contains_notices_and_no_harnesses(self):
        paths = vpm.package_paths()
        for name in ("package.json", "README.md", "LICENSE.md", "BLENDER_PORT_NOTICE.md",
                     "Licenses/GPL-2.0.txt", "Licenses/UPSTREAM-MIT.txt", "Licenses/TOUMA-MIT.txt"):
            self.assertIn(name, paths)
        self.assertTrue(any(name.endswith(".cs") for name in paths))
        for name in paths:
            self.assertNotIn("Tests", Path(name).parts)
            self.assertNotIn("VisualRegression", Path(name).parts)
            self.assertNotEqual(Path(name).name, "Tests.meta")
            self.assertFalse(name.startswith((".github/", ".docfx/")))
            if name.startswith("docs/"):
                self.assertIn(name, ("docs/FORK_DISTRIBUTION.md", "docs/FORK_DISTRIBUTION.md.meta"))
            if name.endswith(".meta"):
                asset = name[:-5]
                self.assertTrue(asset in paths or any(path.startswith(asset + "/") for path in paths), name)

    def test_numeric_prerelease_identifiers_follow_semver(self):
        with self.assertRaises(ValueError):
            vpm.validate(dict(self.manifest, version="1.0.0-beta.01"), self.settings)

    def test_both_archives_have_no_compiled_dependency_payloads(self):
        for name in vpm.package_paths() + vpm.source_paths():
            self.assertNotIn(Path(name).suffix.lower(), {".dll", ".exe", ".so", ".dylib", ".a", ".lib"}, name)
            self.assertFalse(name.startswith(("Packages/", "Library/")), name)

    def test_private_fixtures_and_retired_features_cannot_reenter_archives(self):
        for name in ("Fixtures/avatar.fbx", "Fixtures/avatar.prefab.meta", ".env.local",
                     "key.pem", "Ndmf/Editor/FaQemBaking/Baker.cs",
                     "Runtime/FaQemAtlasCompression.cs", "docs/private-investigation.md"):
            with self.subTest(name=name), self.assertRaises(ValueError):
                vpm.validate_source_paths([name])
        vpm.validate_source_paths(vpm.package_paths() + vpm.source_paths())

    def test_manifest_url_is_forbidden_and_compiled_meta_files_are_rejected(self):
        with self.assertRaisesRegex(ValueError, "download URL"):
            vpm.validate(dict(self.manifest, url="https://example.com/pkg.zip"), self.settings)
        for name in ("Plugins/native.dll.meta", "Plugins/libfoo.so.meta"):
            with self.subTest(name=name), self.assertRaisesRegex(ValueError, "compiled artifacts"):
                vpm.validate_source_paths([name])

    def test_landing_page_links_title_to_github_and_translates_dependencies(self):
        import tempfile
        with tempfile.TemporaryDirectory() as tmp:
            out = Path(tmp)
            vpm.build_listing(out, empty=True)
            page = (out / "index.html").read_text(encoding="utf-8")
            repo_url = f'https://github.com/{self.settings["repository"]}'
            self.assertIn(f'<a class="brand" href="{repo_url}"', page)
            self.assertIn(f'<h1>{self.settings["name"]}</h1>', page)
            self.assertIn("ローカライズ用の依存パッケージとして", page)
            self.assertIn("nadena 氏のリポジトリ", page)
            self.assertIn("meshia-kai-logo-dark.png", page)
            self.assertTrue((out / "meshia-kai-logo-dark.png").is_file())
            self.assertIn('id="uninstall"', page)
            self.assertIn('href="#uninstall"', page)
            self.assertIn(self.manifest["name"], page)
            self.assertIn(vpm.UPSTREAM, page)
            self.assertIn("移行とアンインストール", page)
            self.assertIn("<svg", page)
        self.assertEqual(
            vpm._latest_stable_version({"packages": {"p": {"versions": {"1.2.2": {}, "1.3.0-beta.9": {}, "1.3.0": {}}}}}),
            "1.3.0",
        )


if __name__ == "__main__":
    unittest.main()
