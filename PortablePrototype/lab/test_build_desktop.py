"""Check isolated build names without compiling or launching the client."""
from datetime import datetime
from pathlib import Path
import tempfile
import unittest

from build_desktop import build, desktop_version, isolated_folder


class BuildFolders(unittest.TestCase):
    def test_p3_requires_isolation(self):
        for options in (dict(profiles=True, feedback=True), dict(profiles=True, isolated=True),
                        dict(profiles=True, feedback=True, isolated=True, vm=True)):
            with self.assertRaises(ValueError):
                build(shared=True, **options)
            with self.assertRaises(ValueError):
                build(pilot=True, **options)
            with self.assertRaises(ValueError):
                build(shared_store=True, **options)
            with self.assertRaises(ValueError):
                build(local216=True, **options)
            with self.assertRaises(ValueError):
                build(vm216=True, **options)
            with self.assertRaises(ValueError):
                build(api=True, **options)
            with self.assertRaises(ValueError):
                build(api_vm216=True, **options)
        for key in ("local216", "vm216", "vm"):
            with self.assertRaises(ValueError):
                build(api=True, profiles=True, feedback=True, isolated=True, **{key: True})
            with self.assertRaises(ValueError):
                build(api_vm216=True, profiles=True, feedback=True, isolated=True, **{key: True})

    def test_shared_store_source(self):
        for key in ("api","api_vm216","vm","local216","vm216"):
            with self.assertRaises(ValueError):
                build(shared_store=True,profiles=True,feedback=True,isolated=True,**{key: True})

    def test_names(self):
        with tempfile.TemporaryDirectory(prefix="Сборки SR ") as tmp:
            base = Path(tmp).resolve()
            now = datetime(2026, 12, 19, 8, 5, 7)
            prefix = f"SR v{desktop_version()} - 2026-12-19 08-05-07 - "
            first = isolated_folder(base, "Desktop", now)
            self.assertEqual(first.name, prefix + "Desktop")
            self.assertEqual(isolated_folder(base, "Store", now).name, prefix + "Store")
            previous = first / "SmartReserve.exe"
            previous.write_bytes(b"original")
            second = isolated_folder(base, "Desktop", now)
            self.assertEqual(second.name, first.name + " (002)")
            self.assertEqual(previous.read_bytes(), b"original")
            self.assertFalse(list(second.iterdir()))
            self.assertEqual(isolated_folder(base, "VM", now).name, prefix + "VM")
            self.assertEqual(isolated_folder(base, "P3", now).name, prefix + "P3")
            self.assertEqual(isolated_folder(base, "Pilot", now).name, prefix + "Pilot")
            self.assertEqual(isolated_folder(base, "PilotUpdate216", now).name, prefix + "PilotUpdate216")
            later = isolated_folder(base, "Desktop", now.replace(hour=10))
            self.assertLess(second.name, later.name)
            with self.assertRaises(ValueError):
                isolated_folder(base, "../other", now)


if __name__ == "__main__":
    unittest.main()
