"""Measure stationary-turn landmarks from a reviewed set's bound source samples.

The result is the `turn-angular-reference.json` sidecar read by `AlleyCat.Motion.StationaryTurnReference`. Every
value is measured from the canonical samples of the bundle the set binds; nothing is authored by hand and no source
pose is changed.
"""
import json
import math
from pathlib import Path

from kimodo_pipeline.reviewed_source import require, sha

TURN_ROLES = ('left_turn', 'right_turn')
FEET = ('LeftFoot', 'RightFoot')
FPS = 30
# Seam-free original window the runtime needs after a recovery landmark.
RECOVERY_WINDOW = 4
LIFT_MEASUREMENT = 'canonical FK foot/toe joint origin +Y, including source root; not sole clearance/contact'
FACING_CONVENTION = ('atan2(evaluated canonical Hips Basis.Z.x, Basis.Z.z); +Y up, canonical forward +Z; '
                     'left positive; apply existing ModelToWorld conversion')
ANGULAR_PROGRESSION = ('Bound full source samples[].heading_radians; unwrap in source order, including '
                       'holds/reversals. No inverse yaw clock.')
RECOVERY_CRITERION = ('Offline source choice: lowest maximum pelvis-relative foot joint origin after lowering the '
                      'preceding lift and before the incoming peak; four original poses stay before the unqualified '
                      'raw seam. Not contact/support; no runtime search.')


def _multiply(a, b):
    ax, ay, az, aw = a
    bx, by, bz, bw = b
    return (aw * bx + ax * bw + ay * bz - az * by, aw * by - ax * bz + ay * bw + az * bx,
            aw * bz + ax * by - ay * bx + az * bw, aw * bw - ax * bx - ay * by - az * bz)


def _rotate(q, v):
    x, y, z, w = q
    t = (2 * (y * v[2] - z * v[1]), 2 * (z * v[0] - x * v[2]), 2 * (x * v[1] - y * v[0]))
    return (v[0] + w * t[0] + y * t[2] - z * t[1], v[1] + w * t[1] + z * t[0] - x * t[2],
            v[2] + w * t[2] + x * t[1] - y * t[0])


def joint_heights(bundle, frame, joints):
    """Canonical FK joint origin +Y, including the source root, for the named joints at one source frame."""
    names, parents = bundle['names'], bundle['parents']
    pose = bundle['samples'][frame - bundle['samples'][0]['frame']]['pose']
    positions, rotations = [None] * len(names), [None] * len(names)
    for i, local in enumerate(pose):
        parent = parents[i]
        if parent < 0:
            positions[i], rotations[i] = tuple(local[:3]), tuple(local[3:])
        else:
            offset = _rotate(rotations[parent], local[:3])
            positions[i] = tuple(p + o for p, o in zip(positions[parent], offset))
            rotations[i] = _multiply(rotations[parent], local[3:])
    return {joint: positions[names.index(joint)][1] for joint in joints}


def _progression(bundle, first, end):
    """Unwrapped signed heading change from `first`, in source order, for frames first..end inclusive."""
    offset = bundle['samples'][0]['frame']
    headings = [bundle['samples'][f - offset]['heading_radians'] for f in range(first, end + 1)]
    progress, total = [0.0], 0.0
    for previous, current in zip(headings, headings[1:]):
        total += math.remainder(current - previous, math.tau)
        progress.append(total)
    return progress


def measure_turn(bundle, bundle_hash, role, first, end):
    require(role in TURN_ROLES, f'Unsupported turn role {role}')
    period = end - first
    require(period > RECOVERY_WINDOW, f'{role} window is too short')
    joints = ('Hips', *FEET, *(foot.replace('Foot', 'ToeBase') for foot in FEET))
    heights = {f: joint_heights(bundle, f, joints) for f in range(first, end)}
    progress = _progression(bundle, first, end)
    span = progress[-1]
    require(abs(span) > 1e-6 and math.copysign(1, span) == (1 if role == 'left_turn' else -1),
            f'{role} source does not turn in its declared direction')
    window = range(first, end)
    feet = []
    for foot in FEET:
        toe = foot.replace('Foot', 'ToeBase')
        lift = max(window, key=lambda f: heights[f][foot])
        toe_peak = max(window, key=lambda f: heights[f][toe])
        feet.append({'foot': foot, 'frame': lift, 'phaseSeconds': (lift - first) / FPS,
                     'sourceAngularProgressRadians': progress[lift - first],
                     'jointOriginHeightMetres': heights[lift][foot], 'associatedToePeakFrame': toe_peak,
                     'associatedToeSourceAngularProgressRadians': progress[toe_peak - first],
                     'associatedToeOriginHeightMetres': heights[toe_peak][toe]})
    feet.sort(key=lambda e: e['frame'])
    require(feet[0]['frame'] < feet[1]['frame'], f'{role} feet peak on the same frame')

    def clearance(frame):
        h = heights[frame]
        return max(h[foot] for foot in FEET) - h['Hips']

    events = []
    for i, primary in enumerate(feet):
        lift = primary['frame']
        incoming = feet[1]['frame'] if i == 0 else feet[0]['frame'] + period
        candidates = range(lift + 1, min(incoming, end - RECOVERY_WINDOW + 1))
        require(len(candidates) > 0, f'{role} has no recovery frame after the {primary["foot"]} lift')
        recovery = min(candidates, key=clearance)
        events.append({'id': 'lift_' + primary['foot'], 'kind': 'primary_lift', 'foot': primary['foot'],
                       'frame': lift, 'phaseFrames': lift - first, 'phaseSeconds': (lift - first) / FPS,
                       'sourceAngularProgressRadians': progress[lift - first]})
        events.append({'id': 'recover_after_' + primary['foot'], 'kind': 'recovery',
                       'recoveringFoot': primary['foot'], 'frame': recovery, 'phaseFrames': recovery - first,
                       'phaseSeconds': (recovery - first) / FPS,
                       'sourceAngularProgressRadians': progress[recovery - first]})
    duration = period / FPS
    return {
        'recoveryTrial': {
            'schema': 'stationary_turn_recovery_trial_v1', 'status': 'EXPERIMENTAL_NOT_ADMITTED',
            'sourceBundleSHA256': bundle_hash, 'criterion': RECOVERY_CRITERION,
            'measurementConvention': LIFT_MEASUREMENT, 'primaryFootEventsRemainAuthoritative': True,
            'events': events},
        'schemaProposal': 'stationary_turn_angular_reference_v1', 'sourceBundleSHA256': bundle_hash,
        'first': first, 'endExclusive': end, 'periodFrames': period, 'sourceFPS': FPS,
        'measuredSignedSpanRadians': span, 'durationSeconds': duration,
        'representativeAngularRateRadiansPerSecond': span / duration,
        'facingConvention': FACING_CONVENTION, 'orderedAngularProgression': ANGULAR_PROGRESSION,
        'liftMeasurement': LIFT_MEASUREMENT, 'primaryFootEvents': feet,
        'toePeaksAreAnnotationsNotAdditionalEndpointPromises': True}


def build(set_path):
    """Measure both turn roles of a published reviewed set; bundles are read beside the set."""
    set_path = Path(set_path).resolve()
    data = json.loads(set_path.read_text())
    require(data.get('schema') == 'anim002_reviewed_set_v1', 'Unsupported reviewed set schema')
    bundles, result = {}, {}
    for role in TURN_ROLES:
        entry = next((e for e in data['roles'] if e['cycle']['role'] == role), None)
        require(entry is not None, f'Set has no {role} role')
        source = set_path.parent / entry['source']
        bundle_hash = sha(source)
        require(bundle_hash == entry['sha256'] == entry['cycle']['bundle_sha256'],
                f'{entry["source"]} differs from the bundle the set binds')
        if source not in bundles:
            bundle = json.loads(source.read_text())
            # The set's SHA-256 binding already pins the reviewed bytes; only check what measurement reads.
            require(bundle.get('schema') == 'anim002_reviewed_source_v1'
                    and len(bundle['names']) == len(bundle['parents'])
                    and all(len(s['pose']) == len(bundle['names']) for s in bundle['samples']),
                    f'{entry["source"]} is not a reviewed source bundle')
            bundles[source] = bundle
        cycle = entry['cycle']
        result[role] = measure_turn(bundles[source], bundle_hash, role, cycle['first'], cycle['end_exclusive'])
    return result
