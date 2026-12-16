"""Offline checks for the recorded workload evidence."""

import json
import unittest
from unittest.mock import patch

import summarize

DATA = summarize.HERE / "results" / "1.5.36"


class RecordedResults(unittest.TestCase):
    def test_published_summary(self):
        actual = summarize.summary(DATA)
        expected = json.loads((DATA / "summary.json").read_text())
        self.assertEqual(expected, actual)

    def rejected(self, name, key, value, reason):
        read = summarize.read

        def changed(path, count):
            rows = read(path, count)
            if path.name == name:
                rows[0][key] = value
            return rows

        with (
            patch.object(summarize, "read", changed),
            self.assertRaisesRegex(ValueError, reason),
        ):
            summarize.summary(DATA)

    def test_corrupt_output(self):
        self.rejected("cpu.csv", "sha256", "0" * 64, "application output")

    def test_changed_hardware(self):
        self.rejected("replays.csv", "hardware", "0", "Replay mismatch")

    def test_missing_field(self):
        self.rejected("fields.csv", "field", "0", "out-of-order fields")

    def test_edited_time(self):
        self.rejected("fields.csv", "ms", "500", "replay statistic")


if __name__ == "__main__":
    unittest.main()
