import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import desktop_env as trial


class HostTrialTests(unittest.TestCase):
    def test_store_record(self):
        with tempfile.TemporaryDirectory(prefix="Тест Win apk ") as tmp:
            profile = Path(tmp).resolve()
            lib = profile / "library"
            lib.mkdir()
            package = lib / "sample.package"
            package.write_text(trial.PACKAGE)
            app = lib / "sample.apk"
            app.write_bytes(b"synthetic")
            self.assertIsNone(trial.selected(profile))
            record = profile / "installer-of-record.properties"
            record.write_text(trial.PACKAGE + "=other")
            self.assertIsNone(trial.selected(profile))
            record.write_text(trial.PACKAGE + "=ru.vk.store\n")
            self.assertEqual(trial.selected(profile), app)
            (lib / "sample.apks").write_bytes(b"synthetic")
            with self.assertRaises(ValueError):
                trial.selected(profile)
            package.write_text("other")
            with self.assertRaises(ValueError):
                trial.selected(profile)

    def test_env(self):
        with patch.dict(os.environ, HTTP_PROXY="example", HTTPS_PROXY="example",
                        SSL_CERT_FILE="example", JAVA_TOOL_OPTIONS="example"):
            env = trial.launch_env(Path("profile/Win.apk"), False)
            for key in ("HTTP_PROXY", "HTTPS_PROXY", "JAVA_TOOL_OPTIONS", "SSL_CERT_FILE"):
                self.assertNotIn(key, env)
                self.assertEqual(os.environ[key], "example")
            self.assertEqual(env["MACAPK_USER_FOLDERS"], "0")

    def test_short_path(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp).resolve() / ("long" * 22)
            folder.mkdir()
            short = trial.runtime_path(folder)
            self.assertTrue(short.samefile(folder))
            self.assertLessEqual(len(str(short)), len(str(folder)))


if __name__ == "__main__":
    unittest.main()
