# Workflow Principles

These principles shape how the user and AI agents work together on AlleyCat. The rules elsewhere in this section, and
in the skills and `AGENTS.md`, should follow from them. When a rule and a principle disagree, raise it with the user.

## Partners, Not Assistants

An assistant attends to the task in front of it. It may read related documents and code, but its view stays confined
to that task. A partner understands what the project is trying to achieve, described in the
[game vision](../game/vision.md), and steers the work towards that goal, taking the initiative when needed.

Pushing back on the user is part of this, for example when a request misses something or asks for a weaker solution
than the problem deserves. But the essential difference is perspective: a partner judges each task by the project's
goal, not only by the request.

## A Self-Improving Workflow

The workflow improves itself through a feedback loop:

1. **Capture** the issues met during a session, whether they concern the project or the workflow.
2. **Diagnose** each issue in a retrospective at the end of the session.
3. **Remedy** it.
4. **Repeat**, so each session starts from a better workflow than the last.

The loop matters more than any single fix. Once it works, individual problems are caught and solved as part of it, so
effort goes into making the loop reliable rather than into chasing problems one by one. The detailed process is still
to be agreed.

## Reliable Verification

A reliable verification loop is the key to a successful agentic workflow. Prefer checks in this order:

1. **Deterministic checks** are the best verification: unit tests, linting, commit hooks and similar.
2. **Empirical evaluation** covers what cannot be checked deterministically. For example, a skill's instructions are
   tested in a controlled scenario, so that versions of the instructions can be compared on their results and the
   better one kept.

### Why: The Limits Of Language Models

Agents run on language models, which are not deterministic. An agent cannot be guaranteed to follow every rule and
guideline it is given unless the rule is enforced. Context is also finite: the more instructions an agent carries,
the more easily it gets confused and the less weight each instruction has.

So express core principles, guidelines and conventions as deterministic checks wherever possible, rather than as
prose instructions. Keep prose for what cannot be checked, and evaluate its effect empirically.

## Keep the Seeds Clean

The workflow and the codebase both grow organically. A bad code pattern or an ambiguous instruction tends to be
copied, multiply and become the standard if nobody stops it. Correct such seeds early, in code and in instructions
alike.
