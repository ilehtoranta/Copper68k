"""Offline checks for the recorded workload evidence."""

import json
import unittest
from unittest.mock import patch

import engine_summary
import run
import summarize

DATA = summarize.HERE / "results" / "1.5.36"


class RecordedResults(unittest.TestCase):
    def test_engine_summary(self):
        actual = engine_summary.comparison(DATA)
        expected = json.loads((DATA / "engine-summary.json").read_text())
        self.assertEqual(expected, actual)

    def test_engine_evidence(self):
        for field, value, reason in [
            ("sha256", "0" * 64, "Incorrect time or output"),
            ("pass", "1", "Missing or duplicate"),
            ("startTic", "99", "Incorrect ticks"),
            ("target", "unknown", "Missing or duplicate"),
            ("seconds", "nan", "Incorrect time or output"),
        ]:
            with self.subTest(field=field):

                def corrupt(path, count, field=field, value=value):
                    rows = summarize.read(path, count)
                    if path.name == "engines.csv":
                        rows[0][field] = value
                    return rows

                with (
                    patch.object(engine_summary, "read", corrupt),
                    self.assertRaisesRegex(ValueError, reason),
                ):
                    engine_summary.comparison(DATA)

    def test_engine_coverage(self):
        info = json.loads((DATA / "engines.json").read_text())
        info["exceptions"][0]["pc"] = "0x0"
        with self.assertRaisesRegex(ValueError, "Unexpected Unicorn failure"):
            engine_summary.verify_info(info)
        info["images"]["m68000"]["doom"] = "0" * 64
        with self.assertRaisesRegex(ValueError, "Changed guest"):
            engine_summary.verify_info(info)

    def test_preflight_resets_on_load(self):
        ticks = [
            (0, 0),
            (95, 100),
            (190, 200),
            (278, 300),
            (374, 400),
            (472, 500),
            (567, 600),
        ]
        with (
            patch.object(run, "ticks", side_effect=ticks),
            patch.object(run.time, "sleep") as sleep,
        ):
            self.assertEqual(run.wait_idle(), (5.0, ticks[-1]))
            self.assertEqual(sleep.call_count, 6)

    def test_discard_busy_process(self):
        ok = {"preCpuPct": 5, "meanCpuPct": 25, "peakCpuPct": 45}
        attempts = [(["discard"], {**ok, k: v + 0.01}) for k, v in ok.items()]
        with (
            patch.object(run, "attempt", side_effect=[*attempts, (["valid"], ok)]),
            patch("builtins.print"),
        ):
            self.assertEqual(run.run([]), (["valid"], dict(ok, rejectedRuns=3)))

    def test_reject_high_load_evidence(self):
        for k in ("preCpuPct", "meanCpuPct", "peakCpuPct"):
            self.rejected("cpu.csv", k, "55", "Host load")

    def test_reject_contention_even_if_host_load_is_low(self):
        idle = {"preCpuPct": 2, "meanCpuPct": 14.73, "peakCpuPct": 38.09}
        self.assertTrue(run.acceptable(idle))  # archived format
        limits = {"peakSiblingPct": 50, "peakOtherCpuPct": 50, "peakOffCpuPct": 15}
        self.assertTrue(run.acceptable({**idle, **limits}))
        for key, limit in limits.items():
            self.assertFalse(run.acceptable({**idle, key: limit + 0.1}))

    def test_off_cpu_uses_worst_long_pass_and_ignores_short_intervals(self):
        lines = [
            "diagnostic",
            '{"seconds":0.1,"threadCpuSeconds":0.05}',
            '{"seconds":12,"processCpuSeconds":10.8}',
            '{"seconds":16,"threadCpuSeconds":8}',
        ]
        self.assertEqual(run.off_cpu_peak(lines[:2]), 0)
        self.assertEqual(run.off_cpu_peak(lines[:3]), 10)
        self.assertEqual(run.off_cpu_peak(lines), 50)

    def test_cpu_monitor_subtracts_child_load_and_keeps_sibling_peak(self):
        with (
            patch.object(run, "affinity_cpus", return_value=({8, 10}, {9, 11})),
            patch.object(run.time, "monotonic", side_effect=[0, 1, 2]),
            patch.object(
                run,
                "processor_ticks",
                side_effect=[
                    dict.fromkeys(range(8, 12), (0, 0)),
                    {8: (0, 100), 9: (5, 100), 10: (50, 100), 11: (100, 100)},
                    {8: (0, 200), 9: (105, 200), 10: (70, 200), 11: (200, 200)},
                ],
            ),
        ):
            monitor = run.CpuMonitor()
            monitor.sample(1.5)
            self.assertEqual(monitor.results()["peakOtherCpuPct"], 0)
            monitor.sample(2.5)
            self.assertEqual(monitor.results()["peakOtherCpuPct"], 80)
            self.assertEqual(monitor.results()["peakSiblingPct"], 95)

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
