using Godot;
using Microsoft.Extensions.AI;

namespace AlleyCat.Mind.AI.Provider;

/// <summary>
/// Replaceable backend factory for agent chat clients: it supplies only the chat client — the session owner owns
/// any run-message bootstrap.
/// </summary>
[GlobalClass]
public abstract partial class ClientProvider : Resource
{
    /// <summary>
    /// The effective chat client kind of the client this provider constructs, or null when the
    /// provider declares no endpoint kind — the OpenAI Responses default applies then.
    /// </summary>
    /// <remarks>
    /// The value is resolved at client construction and stays in force for that client's lifetime. Session
    /// composition reads it exactly once after <see cref="CreateChatClient" /> to select the visual-context
    /// transport path; it never changes which adapter construction itself selected.
    /// </remarks>
    public virtual OpenAIChatClientKind? EffectiveChatClientKind => null;

    /// <summary>
    /// Creates a valid chat client for tool-only agent session execution on behalf of the subject character.
    /// </summary>
    /// <param name="subjectFullId">
    /// Canonical identity (<c>FullId</c>) of the subject character whose session this client serves: providers resolve
    /// per-character request properties — such as the llama-server slot pin — from it
    /// once at construction, never per call.
    /// </param>
    /// <returns>A chat client ready for tool-only agent session execution.</returns>
    public abstract IChatClient CreateChatClient(string subjectFullId);
}
