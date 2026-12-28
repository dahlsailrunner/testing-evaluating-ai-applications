using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text;

namespace CarvedRock.Agent;

public class Agent(IChatClient chatClient,
            IMcpClientProvider mcpClientProvider,
            IActionAuthorizer actionAuthorizer,
            ILogger<Agent> logger,
            IHttpContextAccessor httpCtxAccessor)
{
    /// <summary>Streaming run used by the web app's chat. Yields text only.</summary>
    public async IAsyncEnumerable<string> GetAgentResponse(string message,
        List<ChatTurn>? history,
        [EnumeratorCancellation] CancellationToken cxl)
    {
        logger.LogInformation("Got into the Agent method.");

        var (agent, messages, _) = await PrepareAsync(message, history, cxl);

        await foreach (var update in
                    agent.RunStreamingAsync(messages, cancellationToken: cxl))
        {
            yield return update.ToString();
        }
    }

    /// <summary>
    /// Non-streaming run that returns everything about the run (tool calls, usage,
    /// timing, prompt version) rather than just the text.
    /// </summary>
    public async Task<AgentRunResult> RunAsync(string message,
        List<ChatTurn>? history,
        CancellationToken cxl)
    {
        logger.LogInformation("Got into the Agent run method.");

        var (agent, messages, promptVersion) = await PrepareAsync(message, history, cxl);

        var stopwatch = Stopwatch.StartNew();
        var response = await agent.RunAsync(messages, cancellationToken: cxl);
        stopwatch.Stop();

        return new AgentRunResult(response.Text, messages, [.. response.Messages],
            response.Usage, stopwatch.Elapsed, promptVersion,
            chatClient.GetService<ChatClientMetadata>()?.DefaultModelId);
    }

    // Shared by both run paths so they always use the same tools, prompt, 
    // and history handling.
    private async Task<(AIAgent Agent, List<ChatMessage> Messages, string PromptVersion)> PrepareAsync(
        string message, List<ChatTurn>? history, CancellationToken cxl)
    {
        var mcpClient = await mcpClientProvider.GetClientAsync(cxl);

        var tools = await mcpClient.ListToolsAsync(cancellationToken: cxl);

        var (prompt, promptVersion) = await GetPromptAsync(message, history, mcpClient,
            httpCtxAccessor.HttpContext?.User, cxl);
        Activity.Current?.SetTag("carvedrock.prompt.version", promptVersion);

        // the agent/MCP server are stateless, so the caller (WebApp) 
        // re-sends prior turns on every request - this is what lets 
        // a follow-up like "yes, add it to cart" resolve against what 
        // was actually recommended earlier in the conversation.
        var messages = (history ?? [])
            .Select(turn => new ChatMessage(
                turn.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase) ?
                                        ChatRole.Assistant : ChatRole.User,
                turn.Content))
            .Append(new ChatMessage(ChatRole.User, message))
            .ToList();

        // The action check: the state-changing tools are wrapped so each is checked against the RAW
        // conversation above (never tool results, never a summary) before it runs. See ActionCheck.cs.
        var describer = new ActionDescriber(async (tool, args, ct) =>
        {
            var result = await mcpClient.CallToolAsync(tool, args, cancellationToken: ct);
            return result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text;
        });
        var guardedTools = ActionCheck.Guard(tools, messages, actionAuthorizer, describer, logger);

        var agent = chatClient.AsAIAgent(
            instructions: prompt,
            name: "CarvedRock Assistant",
            tools: [.. guardedTools]);

        return (agent, messages, promptVersion);
    }

    /// <summary>
    /// Admin mode is entered by starting a message with <c>/admin</c> (admins 
    /// only) and stays on for the rest of the conversation: the history 
    /// is checked too, because a destructive action takes two turns (request, 
    /// then confirmation) and the confirmation reply won't repeat the prefix.
    /// </summary>
    public static bool IsAdminModeRequested(string message,
                    IEnumerable<ChatTurn>? history,
                    ClaimsPrincipal? user)
    {
        if (!(user?.IsInRole("admin") ?? false)) return false;

        return StartsWithAdmin(message) ||
               (history?.Any(t => t.Role.Equals("user", StringComparison.OrdinalIgnoreCase) &&
                                  StartsWithAdmin(t.Content)) ?? false);

        static bool StartsWithAdmin(string text) =>
            text.StartsWith("/admin", StringComparison.InvariantCultureIgnoreCase);
    }

    private static async Task<(string Prompt, string Version)>
            GetPromptAsync(string message, List<ChatTurn>? history,
                    McpClient mcpClient, ClaimsPrincipal? user, CancellationToken cxl)
    {
        if (IsAdminModeRequested(message, history, user))
        {
            var prompt = await mcpClient.GetPromptAsync("admin_prompt", cancellationToken: cxl);
            var adminPrompt = new StringBuilder();
            foreach (var msg in prompt.Messages)
            {
                adminPrompt.AppendLine((msg.Content as TextContentBlock)!.Text);
            }
            return (adminPrompt.ToString(), AgentPrompts.AdminVersion);
        }

        // weaker: GetCustomerPrompt("customer-3-weak")
        var customerPrompt = PromptCatalog.GetCustomerPrompt();
        return (customerPrompt.Text, customerPrompt.Id);
    }
}
