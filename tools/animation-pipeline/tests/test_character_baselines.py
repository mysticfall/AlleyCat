"""Per-character Gate 1 baseline approval contract."""
from __future__ import annotations

import pytest

from kimodo_pipeline.character_baselines import (
    APPROVED_CHARACTER_BASELINES,
    BASELINE_INPUT_KEYS,
    CharacterBaselineError,
    resolve_approved_character,
    validate_baseline_entries,
)


FEMALE = APPROVED_CHARACTER_BASELINES["female"]
FEMALE_INPUTS = {
    "canonical_source": "a6bb259d8765b2ef794b24b8bec45ebafa61567ed92cbac4696e3d4b8436bacf",
    "neutral_template": "e67259db06edcc9d08dcd8292eb43fbcd9bc9ecfd430f1e82ddaa3552f3f06a4",
    "character_setup": "ebaeedcfe126175b5a7fb1c9736175626d6ce55bac122d2f468d4a17697598c8",
}
MALE_INPUTS = dict(FEMALE_INPUTS, character_setup="e88522af9544192b2272127b24db0dc9d7239ac25b87d13c6fb84405d9b5ee37")


def test_reference_baselines_match_their_approved_gate_1_digests() -> None:
    assert APPROVED_CHARACTER_BASELINES == {"female": FEMALE_INPUTS, "male": MALE_INPUTS}


@pytest.mark.parametrize(("expected", "inputs"), [("female", FEMALE_INPUTS), ("male", MALE_INPUTS)])
def test_approved_input_hashes_resolve_their_own_character(expected: str, inputs: dict[str, str]) -> None:
    character, entry = resolve_approved_character(inputs)
    assert character == expected
    assert entry == inputs


def test_an_unrecognised_setup_hash_is_refused_with_an_actionable_error() -> None:
    unknown = dict(FEMALE_INPUTS, character_setup="f" * 64)
    with pytest.raises(CharacterBaselineError) as error:
        resolve_approved_character(unknown)
    message = str(error.value)
    assert "f" * 64 in message
    assert "female" in message
    assert "adding its own baseline entry" in message


def test_repository_fixed_inputs_do_not_admit_a_drifted_character_setup() -> None:
    drifted = dict(FEMALE_INPUTS, canonical_source="0" * 64)
    with pytest.raises(CharacterBaselineError):
        resolve_approved_character(drifted)


def test_onboarding_a_character_adds_an_entry_without_touching_existing_ones() -> None:
    third_setup = "a" * 64
    approved = {
        **APPROVED_CHARACTER_BASELINES,
        "third": dict(FEMALE_INPUTS, character_setup=third_setup),
    }
    assert resolve_approved_character(dict(FEMALE_INPUTS, character_setup=third_setup), approved)[0] == "third"
    assert resolve_approved_character(MALE_INPUTS, approved)[0] == "male"
    assert resolve_approved_character(FEMALE_INPUTS, approved)[0] == "female"
    assert APPROVED_CHARACTER_BASELINES == {"female": FEMALE_INPUTS, "male": MALE_INPUTS}


def test_malformed_baseline_mappings_are_refused_structurally() -> None:
    with pytest.raises(CharacterBaselineError):
        validate_baseline_entries({})
    with pytest.raises(CharacterBaselineError):
        validate_baseline_entries({"female": {key: FEMALE[key] for key in BASELINE_INPUT_KEYS[:2]}})
    with pytest.raises(CharacterBaselineError):
        validate_baseline_entries({"female": {**FEMALE, "extra": "0" * 64}})
    with pytest.raises(CharacterBaselineError):
        validate_baseline_entries({"female": {**FEMALE, "character_setup": "not-a-digest"}})
    with pytest.raises(CharacterBaselineError):
        resolve_approved_character({"canonical_source": "0" * 64})
