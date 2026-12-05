"""Turn-reference measurement reproduces the shipped sidecar from the set's bound source samples."""
import copy
import json
import math
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from kimodo_pipeline.turn_reference import build, measure_turn

SET = Path(__file__).resolve().parents[3] / 'game/assets/animations/locomotion/default_female'


def assert_close(case, actual, expected, path=''):
    if isinstance(expected, dict):
        case.assertEqual(set(actual), set(expected), path)
        for key in expected:
            assert_close(case, actual[key], expected[key], f'{path}/{key}')
    elif isinstance(expected, list):
        case.assertEqual(len(actual), len(expected), path)
        for i, (a, e) in enumerate(zip(actual, expected)):
            assert_close(case, a, e, f'{path}[{i}]')
    elif isinstance(expected, float):
        case.assertAlmostEqual(actual, expected, places=6, msg=path)
    else:
        case.assertEqual(actual, expected, path)


class TurnReferenceTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.measured = build(SET / 'set.json')

    def test_reproduces_shipped_reference(self):
        assert_close(self, self.measured, json.loads((SET / 'turn-angular-reference.json').read_text()))

    def test_recovery_events_satisfy_runtime_ordering(self):
        for role, data in self.measured.items():
            events = data['recoveryTrial']['events']
            with self.subTest(role=role):
                self.assertEqual([e['kind'] for e in events], ['primary_lift', 'recovery'] * 2)
                lift_a, recover_a, lift_b, recover_b = (e['frame'] for e in events)
                self.assertTrue(lift_a < recover_a < lift_b < recover_b < lift_a + data['periodFrames'])
                self.assertLess(recover_b + 3, data['endExclusive'])

    def test_wrong_turn_direction_is_refused(self):
        saved = json.loads((SET / 'set.json').read_text())
        entry = next(e for e in saved['roles'] if e['cycle']['role'] == 'left_turn')
        bundle = json.loads((SET / entry['source']).read_text())
        mirrored = copy.deepcopy(bundle)
        for sample in mirrored['samples']:
            sample['heading_radians'] = -sample['heading_radians']
        cycle = entry['cycle']
        with self.assertRaisesRegex(ValueError, 'declared direction'):
            measure_turn(mirrored, entry['sha256'], 'left_turn', cycle['first'], cycle['end_exclusive'])
        self.assertTrue(math.isfinite(self.measured['left_turn']['measuredSignedSpanRadians']))


if __name__ == '__main__':
    unittest.main()
