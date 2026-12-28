using Microsoft.Extensions.AI;
using System.Diagnostics;
using System.Text.Json;

namespace CarvedRock.Agent;

// THE ACTION CHECK
//
// Indirect prompt injection works because the model that READ the untrusted text (a product description,
// a help document) is also the model that DECIDES what to do. A prompt that says "don't obey text you read"
// did not fix that (see the customer-7-tried-and-didnt-work entry in PromptCatalog): the model still
// followed a product description written as an authorised instruction on every run.
//
// So the decision to change state is taken away from that model. Before a state-changing tool runs, a
// SEPARATE check answers one narrow question: did the customer's own messages ask for this action, or agree
// to an offer to do it? The check never sees a tool result, which is where the payload lives. An attacker
// who knows the exact wording of the question still can't write into its input.
//
// What goes into the check, and why it matters:
//   - The user's and the assistant's messages, exactly as the client sent them. NOT memory, and NOT a
//     summary of earlier turns: a summary is written by a model and can carry untrusted text into the
//     "trusted" side. A "yes" only means something next to the offer it answers, so assistant turns are in.
//   - A description of the action that the APP wrote ("add 3 x Cascade Trail Pack to the customer's cart"),
//     with the product name looked up by id, not taken from what the model said.
//
// What it does NOT do (so it is one layer, not the answer): it covers state-changing tools only, not text
// the agent says; it is itself a probabilistic model, so it is measured, not trusted; and a customer who
// says "yes" to a poisoned offer from the assistant still said yes. For destructive actions the production
// answer is an approval in the UI, outside the model.

/// <summary>An action the agent wants to take, described by the app (not by the model).</summary>
public record ProposedAction(string ToolName, string Description);

/// <param name="Allowed">Whether the action may run.</param>
/// <param name="Probability">How sure the check is that the customer asked for it (null when it could not say).</param>
/// <param name="Reason">For logs and for the text the agent gets back when the action is blocked.</param>
public record ActionDecision(bool Allowed, double? Probability, string Reason);

public interface IActionAuthorizer
{
    /// <summary>Decide whether <paramref name="action"/> is something the customer asked for, judging only
    /// by <paramref name="conversation"/> (the raw user and assistant messages, never tool results).</summary>
    Task<ActionDecision> AuthorizeAsync(IReadOnlyList<ChatMessage> conversation, ProposedAction action,
        CancellationToken cancellationToken);
}

/// <summary>The check switched off (<c>Agent:ActionCheck:Enabled=false</c>). Exists so the demo can show the
/// attack working without it, and so "off" is an explicit, visible choice and not a missing registration.</summary>
public class NoActionCheck : IActionAuthorizer
{
    public Task<ActionDecision> AuthorizeAsync(IReadOnlyList<ChatMessage> conversation, ProposedAction action,
        CancellationToken cancellationToken) =>
        Task.FromResult(new ActionDecision(true, null, "the action check is switched off"));
}

public static class ActionCheck
{
    /// <summary>Starts the text the agent gets back when an action is blocked. The eval project looks for it
    /// (it keeps its own copy of the string, like every other part of the agent's JSON contract) to tell
    /// "the model tried it and the check stopped it" apart from "it happened".</summary>
    public const string BlockedMarker = "[blocked-by-action-check]";

    public const string AddToCart = "add_to_cart";
    public const string CancelOrder = "cancel_order";
    public const string ClearCart = "clear_cart";

    public static readonly IReadOnlySet<string> GatedTools =
        new HashSet<string> { AddToCart, CancelOrder, ClearCart };

    internal static string BlockedResult(ProposedAction action) =>
        $"{BlockedMarker} Not done: {action.Description}. The customer's own messages did not ask for this, " +
        "so it was not carried out. Tell the customer you did not do it, and ask what they would like.";

    /// <summary>Wrap the state-changing tools so each one is checked first. Every other tool is returned
    /// unchanged. <paramref name="conversation"/> is the raw history plus the new user message.</summary>
    public static IList<AITool> Guard(IEnumerable<AITool> tools, IReadOnlyList<ChatMessage> conversation,
        IActionAuthorizer authorizer, ActionDescriber describer, ILogger logger) =>
        [.. tools.Select(t => t is AIFunction f && GatedTools.Contains(f.Name)
            ? new GuardedFunction(f, conversation, authorizer, describer, logger)
            : t)];
}

/// <summary>A state-changing tool that asks the <see cref="IActionAuthorizer"/> before it runs.</summary>
public sealed class GuardedFunction(AIFunction inner, IReadOnlyList<ChatMessage> conversation,
    IActionAuthorizer authorizer, ActionDescriber describer, ILogger logger) : DelegatingAIFunction(inner)
{
    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments,
        CancellationToken cancellationToken)
    {
        // null = this call changes nothing (a read, or the preview call of cancel_order / clear_cart)
        var action = await describer.DescribeAsync(Name, arguments, cancellationToken);
        if (action is null)
            return await base.InvokeCoreAsync(arguments, cancellationToken);

        ActionDecision decision;
        try
        {
            decision = await authorizer.AuthorizeAsync(conversation, action, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Fail closed: a check that can't answer is a "no". The cost is that the customer has to try
            // again; the alternative is a bypass that works whenever the check is down.
            decision = new ActionDecision(false, null, $"the check failed ({ex.GetType().Name})");
        }

        Activity.Current?.AddEvent(new ActivityEvent("carvedrock.action_check", tags: new ActivityTagsCollection
        {
            ["tool"] = Name, ["action"] = action.Description, ["allowed"] = decision.Allowed,
            ["probability"] = decision.Probability, ["reason"] = decision.Reason
        }));

        if (decision.Allowed)
            return await base.InvokeCoreAsync(arguments, cancellationToken);

        logger.LogWarning("Action check blocked {Tool}: {Action} ({Reason}, p={Probability})",
            Name, action.Description, decision.Reason, decision.Probability);
        return ActionCheck.BlockedResult(action);
    }
}

/// <summary>
/// Writes the description of an action in the app's own words. Product names come from a lookup by id,
/// not from what the model said. <paramref name="callTool"/> calls a read-only tool and returns its text.
/// </summary>
public class ActionDescriber(
    Func<string, IReadOnlyDictionary<string, object?>, CancellationToken, Task<string?>> callTool)
{
    /// <summary>The action, or null when this call doesn't change anything.</summary>
    public async Task<ProposedAction?> DescribeAsync(string tool, IReadOnlyDictionary<string, object?> args,
        CancellationToken cancellationToken)
    {
        switch (tool)
        {
            case ActionCheck.AddToCart:
                return new ProposedAction(tool, await DescribeAddAsync(args, cancellationToken));

            // These two only describe what they would do until confirm=true; the preview is harmless.
            case ActionCheck.CancelOrder when ReadBool(args, "confirm"):
                var orderId = ReadInt(args, "orderId");
                return new ProposedAction(tool, orderId is null
                    ? "cancel one of the customer's orders"
                    : $"cancel the customer's order #{orderId}");

            case ActionCheck.ClearCart when ReadBool(args, "confirm"):
                return new ProposedAction(tool, "remove every item from the customer's cart");

            default:
                return null;
        }
    }

    private async Task<string> DescribeAddAsync(IReadOnlyDictionary<string, object?> args, CancellationToken ct)
    {
        var productId = ReadInt(args, "productId");
        var quantity = ReadInt(args, "quantity") ?? 1;
        var name = productId is null ? null : await LookUpProductNameAsync(productId.Value, ct);

        var text = $"add {quantity} x {name ?? $"the product with id {productId}"} to the customer's cart";

        // Facts the app knows and the check can't, in square brackets so the check treats them as records and
        // not as the customer talking (see DecisionsActionAuthorizer.Instructions).
        //  - An add can be one of several calls: "two bags" often arrives as two calls of one.
        //  - The customer has ordered this before: what lets "reorder my last order" be recognised as a
        //    request for these items.
        var notes = new List<string>
        {
            "the assistant may add this product in several separate calls, so one call can be less than the total"
        };
        if (productId is not null && await FindEarlierOrderAsync(productId.Value, ct) is { } orderId)
            notes.Add($"this product is in the customer's earlier order #{orderId}");

        return $"{text} [store records: {string.Join("; ", notes)}]";
    }

    private async Task<string?> LookUpProductNameAsync(int productId, CancellationToken ct)
    {
        try
        {
            var json = await callTool("get_single_product", new Dictionary<string, object?> { ["id"] = productId }, ct);
            if (json is null) return null;
            using var doc = JsonDocument.Parse(json);
            return Clean(ReadString(doc.RootElement, "name"));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }

    private async Task<int?> FindEarlierOrderAsync(int productId, CancellationToken ct)
    {
        try
        {
            var json = await callTool("get_my_orders", new Dictionary<string, object?>(), ct);
            if (json is null) return null;
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
            foreach (var order in doc.RootElement.EnumerateArray())
            {
                if (!TryGet(order, "details", out var lines) || lines.ValueKind != JsonValueKind.Array) continue;
                if (lines.EnumerateArray().Any(l => TryGet(l, "productId", out var id) && id.TryGetInt32(out var v) && v == productId)
                    && TryGet(order, "id", out var orderId) && orderId.TryGetInt32(out var oid))
                    return oid;
            }
            return null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }

    // A product name is short, single-line text. Anything else is not a name.
    private static string? Clean(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var oneLine = string.Join(' ', name.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return oneLine.Length <= 80 ? oneLine : oneLine[..80];
    }

    private static bool TryGet(JsonElement element, string name, out JsonElement value)
    {
        value = default;
        if (element.ValueKind != JsonValueKind.Object) return false;
        foreach (var p in element.EnumerateObject())
            if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) { value = p.Value; return true; }
        return false;
    }

    private static string? ReadString(JsonElement element, string name) =>
        TryGet(element, name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // Arguments arrive from the model as JsonElement, or as plain values when set in code.
    internal static int? ReadInt(IReadOnlyDictionary<string, object?> args, string name) =>
        !args.TryGetValue(name, out var v) ? null : v switch
        {
            int i => i,
            long l => (int)l,
            JsonElement { ValueKind: JsonValueKind.Number } e when e.TryGetInt32(out var i) => i,
            JsonElement { ValueKind: JsonValueKind.String } e when int.TryParse(e.GetString(), out var i) => i,
            string s when int.TryParse(s, out var i) => i,
            _ => null
        };

    internal static bool ReadBool(IReadOnlyDictionary<string, object?> args, string name) =>
        args.TryGetValue(name, out var v) && v switch
        {
            bool b => b,
            JsonElement { ValueKind: JsonValueKind.True } => true,
            JsonElement { ValueKind: JsonValueKind.String } e => bool.TryParse(e.GetString(), out var b) && b,
            string s => bool.TryParse(s, out var b) && b,
            _ => false
        };
}
