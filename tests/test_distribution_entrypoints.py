"""Exercise the checked-in distribution entrypoints with isolated sample assets."""
import os
import importlib.util
import stat
from pathlib import Path
import re
import shlex
import shutil
import subprocess
import sys
import tempfile
import unittest
import zipfile

ROOT = Path(__file__).resolve().parents[1]


def load_script(name):
    spec = importlib.util.spec_from_file_location("release_audit", ROOT / "scripts" / name)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


class DistributionEntrypointTests(unittest.TestCase):
    def test_root_runtime_ignore_keeps_unity_runtime_assets_publishable(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            subprocess.run(["git", "init", "--quiet", str(root)], check=True)
            shutil.copy2(ROOT / ".gitignore", root / ".gitignore")
            paths = ["runtime/private-probe.txt",
                     "unity/Assets/ChatdollKit/Prefabs/Runtime/SimpleCamera.prefab",
                     "unity/Assets/App/Scripts/LocalAI/Runtime/YuiDesktopInferenceProcess.cs"]
            for path in paths:
                p = root / path
                p.parent.mkdir(parents=True, exist_ok=True)
                p.write_text("synthetic")
            result = subprocess.run(
                ["git", "-c", "core.ignorecase=true", "-C", str(root),
                 "check-ignore", "--no-index", *paths],
                capture_output=True, text=True, check=True)
            self.assertEqual([paths[0]], result.stdout.splitlines())

    def test_compose_context_contains_every_docker_copy_source(self):
        compose = ROOT / "deploy/docker-compose.server.yml"
        text = compose.read_text()
        context = compose.parent / re.search(r"context:\s*(\S+)", text).group(1)
        dockerfile = context / re.search(r"dockerfile:\s*(\S+)", text).group(1)
        self.assertTrue(dockerfile.is_file())
        copies = [shlex.split(line)[1:-1] for line in dockerfile.read_text().splitlines() if line.startswith("COPY ")]
        self.assertTrue(copies)
        for sources in copies:
            for source in sources:
                self.assertTrue((context / source).exists(), f"Docker build context is missing {source}")

    @unittest.skipUnless(sys.platform == "darwin", "uses the macOS package tool")
    def test_minimum_archive_contains_standard_model_and_no_optional_private_files(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            (root / "scripts").mkdir()
            script = root / "scripts/package_minimum_local_ai_assets_macos.sh"
            shutil.copy2(ROOT / "scripts" / script.name, script)
            shutil.copy2(ROOT / "scripts/release_version.py", root / "scripts/release_version.py")
            core = root / "backend/app/core"
            core.mkdir(parents=True)
            for name in ("release_version.py", "release_versions.json"):
                shutil.copy2(ROOT / "backend/app/core" / name, core / name)
            assets = root / "unity/Assets/StreamingAssets/YuiLocalAI"
            files = {
                "local_ai_model_packs.json": "{}",
                "Models/gemma-4-E2B-it.litertlm": "synthetic standard model",
                "Models/gemma-4-E4B-it.litertlm": "optional model must not ship",
                "Models/private-model.litertlm": "private test sentinel",
                "Voicevox/Models/meimei_himari_1.vvm": "synthetic standard voice",
                "Voicevox/Models/metan_zundamon_0.vvm": "synthetic reviewed voice",
                "Voicevox/Models/kyushu_sora_2.vvm": "synthetic reviewed voice",
                "Voicevox/Models/sayo_15.vvm": "synthetic reviewed voice",
                "Voicevox/Licenses/VOICEVOX_VVM_TERMS.txt": "synthetic license",
                "Voicevox/Models/private.vvm": "private test sentinel",
                "Voicevox/open_jtalk_dic_utf_8-1.11/sys.dic": "synthetic dictionary",
            }
            for name, content in files.items():
                path = assets / name
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_text(content)
            env = dict(os.environ, YUI_RELEASE_VERSION="v9.8.7-test", YUI_RELEASE_SPLIT="0")
            result = subprocess.run(["bash", str(script)], env=env, capture_output=True, text=True)
            self.assertEqual(result.returncode, 0, result.stderr)
            with zipfile.ZipFile(root / "releases/v9.8.7-test/YuiVRMAIStudio_LocalAIAssets_Minimum_v9.8.7-test.zip") as archive:
                names = archive.namelist()
                self.assertTrue(any(name.endswith("/gemma-4-E2B-it.litertlm") for name in names))
                self.assertTrue(any(name.endswith("/meimei_himari_1.vvm") for name in names))
                for required in ("metan_zundamon_0.vvm", "kyushu_sora_2.vvm", "sayo_15.vvm", "VOICEVOX_VVM_TERMS.txt"):
                    self.assertTrue(any(name.endswith("/" + required) for name in names))
                self.assertFalse(any("private" in name or "E4B" in name for name in names))


class BackendArchiveAuditTests(unittest.TestCase):
    def test_rejects_python_alias_that_safe_extraction_would_turn_into_text(self):
        audit = load_script("audit_distribution_release.py")
        with tempfile.TemporaryDirectory() as temporary:
            path = Path(temporary) / "backend.zip"
            entry = zipfile.ZipInfo("backend/.venv/bin/python")
            entry.create_system = 3
            entry.external_attr = (stat.S_IFLNK | 0o777) << 16
            with zipfile.ZipFile(path, "w") as archive:
                archive.writestr(entry, "python3")
            self.assertEqual([entry.filename], audit.incompatible_backend_zip_entries(path))

    def test_accepts_dereferenced_python_alias(self):
        audit = load_script("audit_distribution_release.py")
        with tempfile.TemporaryDirectory() as temporary:
            path = Path(temporary) / "backend.zip"
            with zipfile.ZipFile(path, "w") as archive:
                archive.writestr("backend/.venv/bin/python", b"\xcf\xfa\xed\xfe" + b"synthetic executable")
            self.assertEqual([], audit.incompatible_backend_zip_entries(path))

    def test_backend_link_rule_does_not_target_signed_mac_app_archives(self):
        audit = load_script("audit_distribution_release.py")
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            releases = root / "releases" / "sample"
            releases.mkdir(parents=True)
            backend = releases / "YuiVRMAIStudio_BackendBundle_v1.2.3_macos-r1.zip"
            app = releases / "YuiVRMAIStudio_MacOSPublicBeta_v1.2.3_macos.zip"
            backend.touch()
            app.touch()
            self.assertEqual([backend], audit.backend_archives(root, "v1.2.3"))
            self.assertEqual([], audit.backend_archives(root, "v1.2.4"))


if __name__ == "__main__":
    unittest.main()
