"""Role roulette helpers: generation command, sample discovery, grid layout, and picking a sample."""
import json
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'commands'))
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import role_roulette as roulette


class RoleRouletteTests(unittest.TestCase):

    def test_kimodo_command_requests_standard_tpose_bvh_samples(self):
        command = roulette.kimodo_command('kimodo_gen', 'A girl walks forward.', 8.0, 2025, 9, 100,
                                          Path('/run/kimodo/take'), None)
        self.assertEqual(command[:2], ['kimodo_gen', 'A girl walks forward.'])
        for flag, value in (('--model', roulette.MODEL), ('--duration', '8'), ('--seed', '2025'),
                            ('--num_samples', '9'), ('--diffusion_steps', '100'), ('--output', '/run/kimodo/take')):
            self.assertEqual(command[command.index(flag) + 1], value)
        self.assertIn('--bvh', command)
        self.assertIn('--bvh_standard_tpose', command)
        self.assertNotIn('--constraints', command)
        constrained = roulette.kimodo_command('k', 'p', 4.5, 1, 1, 50, Path('o'), Path('c.json'))
        self.assertEqual(constrained[-2:], ['--constraints', 'c.json'])
        self.assertEqual(constrained[constrained.index('--duration') + 1], '4.5')

    def test_find_samples_returns_every_sample_in_order(self):
        with tempfile.TemporaryDirectory() as temp:
            take = Path(temp) / 'take'
            take.mkdir()
            for index in (2, 0, 1):
                (take / f'take_{index:02d}.bvh').write_text('')
            self.assertEqual([path.name for path in roulette.find_samples(take, 3)],
                             ['take_00.bvh', 'take_01.bvh', 'take_02.bvh'])
            with self.assertRaises(roulette.RouletteError):
                roulette.find_samples(take, 4)

    def test_find_samples_accepts_a_single_unsuffixed_take(self):
        with tempfile.TemporaryDirectory() as temp:
            take = Path(temp) / 'take'
            take.with_suffix('.bvh').write_text('')
            self.assertEqual(roulette.find_samples(take, 1), [take.with_suffix('.bvh')])

    def test_grid_is_at_most_three_columns_wide(self):
        self.assertEqual(roulette.grid_layout(1), (1, 1))
        self.assertEqual(roulette.grid_layout(4), (2, 2))
        self.assertEqual(roulette.grid_layout(9), (3, 3))
        self.assertEqual(roulette.grid_layout(10), (3, 4))
        with self.assertRaises(roulette.RouletteError):
            roulette.grid_layout(0)

    def test_grid_command_pads_unused_cells(self):
        videos = [Path(f'{index:02d}.mp4') for index in range(7)]
        command = roulette.grid_command(videos, Path('grid.mp4'))
        self.assertEqual(command.count('-i'), 7)
        graph = command[command.index('-filter_complex') + 1]
        self.assertEqual(graph.count('color=c=black'), 2)
        self.assertIn('xstack=inputs=9:', graph)
        self.assertIn('640_720', graph)
        self.assertEqual(command[-1], 'grid.mp4')

    def test_pick_copies_the_sample_and_embeds_its_recipe(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            run = root / 'run'
            (run / 'sources').mkdir(parents=True)
            (run / 'sources' / '01.blend').write_bytes(b'sample one')
            constraints = root / 'constraints.json'
            constraints.write_text(json.dumps([{'type': 'root2d'}]))
            recipe = {'schema': roulette.RECIPE_SCHEMA, 'prompt': 'p', 'seed': 7, 'samples': 2,
                      'constraints': str(constraints)}
            (run / 'roulette.json').write_text(json.dumps(recipe))
            destination = root / 'out' / 'locomotion_x_backward.blend'

            self.assertEqual(roulette.main(['pick', '--run', str(run), '--sample', '1',
                                            '--destination', str(destination)]), 0)
            self.assertEqual(destination.read_bytes(), b'sample one')
            sidecar = json.loads(destination.with_suffix('.roulette.json').read_text())
            self.assertEqual(sidecar['sample'], 1)
            self.assertEqual(sidecar['seed'], 7)
            self.assertEqual(sidecar['constraints'], [{'type': 'root2d'}])

            # An existing destination or an out-of-range sample is refused.
            self.assertEqual(roulette.main(['pick', '--run', str(run), '--sample', '1',
                                            '--destination', str(destination)]), 1)
            self.assertEqual(roulette.main(['pick', '--run', str(run), '--sample', '2',
                                            '--destination', str(root / 'other.blend')]), 1)


if __name__ == '__main__':
    unittest.main()
