"""Operator properties that must not carry over between invocations (headless Blender).

Blender restores an operator's last-used properties when a panel button leaves them unset. A role's prompt, a seed
or a take id carried over from the previous call would silently generate or name the wrong thing.
"""

from __future__ import annotations

import json
import os
import shutil
import subprocess
import textwrap
import unittest

from support import TOOL_ROOT

BLENDER = shutil.which(os.environ.get("BLENDER", "blender"))

SCRIPT = textwrap.dedent("""
    import json, sys
    import bpy
    sys.path.insert(0, sys.argv[sys.argv.index("--") + 1])
    import animation_authoring
    animation_authoring.register()
    ops = bpy.ops.animation_authoring
    def flags(operator, name):
        prop = operator.get_rna_type().properties[name]
        return {"skip_save": prop.is_skip_save, "hidden": prop.is_hidden}
    result = {
        "generate.prompt": flags(ops.generate, "prompt"),
        "generate.seed": flags(ops.generate, "seed"),
        "generate.role": flags(ops.generate, "role"),
        "pick_sample.take_id": flags(ops.pick_sample, "take_id"),
        "import_take.take_id": flags(ops.import_take, "take_id"),
        "generate.body": [item.identifier for item in
                          ops.generate.get_rna_type().properties["body"].enum_items],
    }
    print("PROPERTIES_RESULT=" + json.dumps(result))
""")


@unittest.skipIf(BLENDER is None, "Blender is not available")
class OperatorPropertyTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        completed = subprocess.run(
            [BLENDER, "--background", "--factory-startup", "--python-exit-code", "1", "--python-expr", SCRIPT,
             "--", str(TOOL_ROOT)], capture_output=True, text=True, timeout=300)
        for line in completed.stdout.splitlines():
            if line.startswith("PROPERTIES_RESULT="):
                cls.result = json.loads(line.split("=", 1)[1])
                return
        raise AssertionError(completed.stdout[-2000:] + completed.stderr[-2000:])

    def test_per_call_values_are_never_restored(self):
        for name in ("generate.prompt", "generate.seed", "generate.role", "pick_sample.take_id",
                     "import_take.take_id"):
            self.assertTrue(self.result[name]["skip_save"], name)

    def test_role_is_set_by_the_panel_not_the_dialog(self):
        self.assertTrue(self.result["generate.role"]["hidden"])

    def test_preview_bodies_are_always_offered(self):
        self.assertEqual(self.result["generate.body"], ["female", "male"])


if __name__ == "__main__":
    unittest.main()
