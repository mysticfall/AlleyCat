# Character Minds: Models and Decisions

This page belongs to [Character Minds](index.md). It covers the conversational model client and the separate
typed decision client.

## Conversational Provider

The shipped `ClientProvider` builds one OpenAI-compatible chat client per character session, using either the
Responses or the Chat Completions protocol. Requests are stateless on both.

- **Settings** come from the `AI` configuration section and are fixed at client construction, so they cover every
  request, retry and continuation. Values are trimmed and case-insensitive. Unset or blank means the field is not
  sent; an invalid value fails locally, naming the key and the permitted values.
- **Reasoning effort** (`none` to `xhigh`) and **reasoning summary detail** (`auto`, `concise`, `detailed`) are
  emitted losslessly in each protocol's own field. A summary setting on Chat Completions fails before dispatch rather
  than being dropped. Neither setting controls answer length.
- **Chat client kind.** Responses is the default protocol, and the shipped configuration (a cloud model through
  OpenRouter) uses it. Chat Completions is for backends without the Responses API, such as a local llama.cpp
  server. The kind set in configuration overrides the provider resource's own kind, and is fixed for the session.
- **Images in tool results.** The Chat Completions adapter reduces tool results to text and drops any image in them,
  while both adapters carry images in user messages. Images therefore ride in user messages wherever a tool result
  would lose them, so the model sees them as images on both protocols:
  - An image a tool call produced goes in one user message straight after that exchange's tool results, with a short
    label per image. This applies on both protocols.
  - The automatic visual-context exchange carries its images inside the tool results on Responses. On Chat
    Completions each result is text only and ends with a notice that the image follows as a separate user message;
    one image-only user message per image then follows the exchange, before the current-scene message.
- **Slot pinning** is an opt-in switch per provider, off by default because strict providers reject unknown fields.
  When on, every request carries a top-level `id_slot` derived by a stable hash of the character's canonical ID, so
  each character keeps its own llama-server slot. Collisions are harmless.
- **Returned reasoning**, both summaries and reasoning text, is normalised at the provider boundary and kept in
  order, without duplicating identical text. It stays in the retained exchange and reaches transcripts. Reasoning is
  never fabricated from token counts or metadata.

## Decision Client

The decision client evaluates typed questions independently of the conversational client. A request supplies shared
evidence, as text or a JSON value, and an ordered set of uniquely named questions:

| Kind    | Question                                            | Answer                                   |
|---------|-----------------------------------------------------|------------------------------------------|
| Boolean | Instructions, optionally paired true/false criteria | Probability of true                      |
| Choice  | Distinct option values, each with criteria          | One supplied option value                |
| Score   | Two to ten ordered level criteria                   | Probability-weighted average level index |

Answers are keyed by question name and keep the caller's order. Refusals are typed, and missing metadata such as
confidence, distributions or cost stays absent. The whole response is validated before it is returned; output that is
malformed, mismatched or out of range is rejected, never clamped. Distribution sums get a lenient allowance meant only
to catch gross errors, since hosted providers round.

`APIKind` selects the dialect explicitly, never by hostname:

- **SystemOne**, the default: the local kev decision service, with no credential and OpenRouter's wire shapes.
- **OpenRouter** and **OpenAI**: hosted and bearer-authenticated.

The `Decision` configuration section is separate from `AI` and never falls back to it. Without it, the client uses
the local defaults; a hosted kind requires host, model, API key and timeout. `Host` is a base URL, and the client
appends one operation segment. Configuration is validated when a client is requested, never at startup, and nothing is
sent until a consumer asks. Calls honour cancellation and timeout and read bounded bodies, never retry, and report
configuration, input, transport, HTTP, invalid-output and refusal failures as distinct outcomes.
