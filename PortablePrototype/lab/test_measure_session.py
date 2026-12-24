import unittest

from measure_session import check_session


class SessionReportTest(unittest.TestCase):
    def setUp(self):
        self.events = list(enumerate(("cold", "exit", "warm", "switch", "window",
                                      "responsive", "closing", "exit")))
        self.samples = [("exit", {"gms": 1} if s < 60 else {}, 7 + s * 1000)
                        for s in (0, 30, 120, 300)]

    def test_complete(self):
        check_session(self.events, self.samples, 1, 2, True)
        check_session(self.events[2:], self.samples[:1], 1, 1, False)

    def test_interrupted(self):
        for events in (self.events[:2], self.events[:-1], self.events[:5] + self.events[6:]):
            with self.subTest(events=events), self.assertRaises(ValueError):
                check_session(events, self.samples, 1, 2, True)

    def test_missing_checkpoint(self):
        for index in range(len(self.samples)):
            with self.subTest(index=index), self.assertRaises(ValueError):
                check_session(self.events, self.samples[:index] + self.samples[index+1:], 1, 2, True)

    def test_remaining_service(self):
        self.samples[-1][1]["gms"] = 1
        with self.assertRaisesRegex(ValueError, "gms"):
            check_session(self.events, self.samples, 1, 2, True)


if __name__ == "__main__":
    unittest.main()
