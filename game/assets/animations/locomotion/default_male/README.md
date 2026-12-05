# Shared Masculine Source Set

Normal CTRL/NAV source data; no activation switches are required.

`set.json` binds all eight roles to `locomotion_default_male.json`, a maintained Blender export of the complete
2160-frame, 30 Hz `source_default_male` action in slot `OBKimodo` on `Kimodo_Source`. The take, descriptor, review
and preview evidence are in the ignored `source/` directory beside this guide, with prefix `locomotion_default_male`.

The take was generated from the [locomotion take example][example]: each travel role is an 8-second segment and the
turns alternate left and right six times, so every selected cycle comes from the middle of a segment, away from the
transitions into and out of neighbouring segments.

## Selections

| Role | Inclusive Usable/Reference Range | Half-Open Repetition | Period |
| --- | --- | --- | --- |
| forward | 61–180 | [64,113) | 49 |
| backward | 301–420 | [329,379) | 50 |
| left_noncross | 541–660 | [555,581) | 26 |
| right_noncross | 781–900 | [796,824) | 28 |
| left_cross | 1021–1140 | [1087,1127) | 40 |
| right_cross | 1261–1380 | [1330,1377) | 47 |
| left_turn | 1691–1795 | [1691,1795) | 104 |
| right_turn | 1806–1890 | [1806,1890) | 84 |

`turn-angular-reference.json` is measured from the bundle by `measure_turn_reference.py`. Left:
1734→1742→1763→1786; right: 1860→1867→1872→1883.

## Publication

Use the [maintained ingestion and set publishers][ingestion], then regenerate the turn reference.

[example]: ../../../../../tools/animation-pipeline/examples/locomotion-take/README.md
[ingestion]: ../../../../../tools/animation-pipeline/README.md#reviewed-source-ingestion
