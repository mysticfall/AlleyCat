"""Idle category: one seamless loop per body type."""
from __future__ import annotations

from .categories import IDLE_LOOP, Category, Recipe, Role, register

LOOP = "loop"

IDLE = register(Category(
    name="idle",
    label="Idle",
    roles=(Role(LOOP, "Loop", IDLE_LOOP, loops=True),),
    recipes={LOOP: Recipe(prompt="A person stands still, breathing calmly.", duration=10.0)},
))
