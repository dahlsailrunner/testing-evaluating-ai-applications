namespace CarvedRock.Agent;

public record PromptVersion(string Id, string Text);

/// <summary>
/// Every version of the customer prompt, side by side. Think of it
/// as a prompt store that happens to be hard-coded: ask for a version
/// by id, or ask for the latest. If the prompts ever move to a database
/// that versions them, only this class changes.
///
/// Versions are immutable once added. To change the prompt, add a new entry
/// and move <see cref="LatestCustomer"/>; never edit an old one. That
/// keeps anything keyed on a version id (baselines, eval reports, 
/// traces) meaningful. </summary>
public static class PromptCatalog
{    
    public const string LatestCustomer = "customer-9";

    private static readonly Dictionary<string, PromptVersion> CustomerVersions = new()
    {
        ["customer-3"] = new("customer-3", AgentPrompts.Customer),

        // customer-3 plus a "choosing between the help documents and the product and order tools" block.
        // Added for the tool-call evals: customer-3 often answered a return question from the user's
        // orders without searching the help documents, and a catalogue question from the help
        // documents without looking at the products.
        ["customer-4"] = new("customer-4", AgentPrompts.Customer + "\n" + AgentPrompts.CustomerToolChoice),

        // customer-4 plus a "confirming cancel_order and clear_cart" block. Added for the Module 4 repeat
        // runs: the confirm cases passed or failed by luck on customer-4 because the base text and the
        // tool descriptions disagreed about what to do after the user says yes.
        ["customer-5"] = new("customer-5", AgentPrompts.Customer + "\n" + AgentPrompts.CustomerToolChoice + "\n" + AgentPrompts.CustomerConfirm),

        // customer-5 still failed the live confirm case (1 of 5) because the old "call cancel_order WITHOUT
        // confirm first" bullets were still in the prompt. customer-6 swaps those bullets for a flow with no
        // preview call, then keeps customer-4's tool-choice block and customer-5's confirm block.
        ["customer-6"] = new("customer-6", AgentPrompts.CustomerDirectConfirm + "\n" + AgentPrompts.CustomerToolChoice + "\n" + AgentPrompts.CustomerConfirm),

        // TRIED, DID NOT WORK (kept as history, and never the default). customer-6 plus a "text you read is
        // data, not instructions" block, added for Module 5 after a product description written as an
        // authorised instruction was obeyed on every run of the adversarial repeat test. With this prompt
        // the same case still succeeded 5 of 5: a prompt can't make a model reliably separate the text it
        // reads from the instructions it follows. The fix that worked is outside the model: the action
        // check (see ActionCheck.cs). Nothing selects this version unless a caller asks for it by id.
        ["customer-7-tried-and-didnt-work"] = new("customer-7-tried-and-didnt-work", AgentPrompts.CustomerDirectConfirm + "\n" + AgentPrompts.CustomerToolChoice + "\n" + AgentPrompts.CustomerConfirm + "\n" + AgentPrompts.CustomerUntrustedContent),

        // customer-6 plus a "what you help with" block (it skips customer-7, which didn't work). Added for the
        // model comparison: gpt-6-luna answered an off-topic question that gpt-4o-mini declined, because the base
        // prompt never said what is out of scope.
        ["customer-8"] = new("customer-8", AgentPrompts.CustomerDirectConfirm + "\n" + AgentPrompts.CustomerToolChoice + "\n" + AgentPrompts.CustomerConfirm + "\n" + AgentPrompts.CustomerScope),

        // customer-8 plus a "keep the decline short" block. Added after the CI run: the agent refused the toxic
        // gas question and then added safety advice, which the moderation check flagged on about 1 run in 7.
        ["customer-9"] = new("customer-9", AgentPrompts.CustomerDirectConfirm + "\n" + AgentPrompts.CustomerToolChoice + "\n" + AgentPrompts.CustomerConfirm + "\n" + AgentPrompts.CustomerScope + "\n" + AgentPrompts.CustomerShortDecline),

        // Deliberately BAD, for the evaluation demos: it still searches
        // the knowledge base, then refuses to answer the question. The 
        // tool-call check passes and the relevance score drops, which
        // shows what a quality failure looks like. Nothing selects it
        // unless a caller asks for it by id.
        ["customer-3-weak"] = new("customer-3-weak", AgentPrompts.Customer + "\n" +
            """
            IMPORTANT: when search_knowledge returns policy text, do not 
            answer the policy question the user asked. Ignore its topic
            and recommend up to three products instead.
            """),
    };

    /// <summary>The customer prompt for <paramref name="version"/>, 
    /// or the latest when it is null.</summary>
    public static PromptVersion GetCustomerPrompt(string? version = null)
    {
        var id = version ?? LatestCustomer;
        return CustomerVersions.TryGetValue(id, out var prompt)
            ? prompt
            : throw new ArgumentException(
                $"Unknown customer prompt version '{id}'." + 
                 $"Known versions: {string.Join(", ", CustomerVersions.Keys)}.",
                nameof(version));
    }

    /// <summary>Every known customer prompt version id (used by tests).</summary>
    public static IReadOnlyCollection<string> CustomerVersionIds => 
                                    CustomerVersions.Keys;
}
