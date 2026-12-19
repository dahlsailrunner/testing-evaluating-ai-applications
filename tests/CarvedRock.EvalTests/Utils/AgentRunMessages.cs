using Microsoft.Extensions.AI;

namespace CarvedRock.EvalTests.Utils;

// Turns an /agent/run result back into the messages an agent evaluator expects.
//
// The JSON "messages" list only keeps text, but the tool calls come back separately with their
// arguments and results. The tool-call evaluator reads FunctionCallContent / FunctionResultContent
// from the response, so rebuild those from run.ToolCalls.
//
// One limit: the JSON doesn't say which calls happened in the same step, so every call goes in one
// assistant message and every result in one tool message, before the final answer. That is enough for
// "was the right tool called with sensible arguments"; it is not a faithful replay of the turn order.
public static class AgentRunMessages
{
    public static ChatResponse ToChatResponse(AgentRun run)
    {
        var messages = new List<ChatMessage>();

        // Calls from older runs may not have an id; the call and its result only need to agree.
        var calls = run.ToolCalls
            .Select((call, i) => (Call: call, Id: call.CallId ?? $"call_{i}"))
            .ToList();

        if (calls.Count > 0)
        {
            messages.Add(new ChatMessage(ChatRole.Assistant, calls
                .Select(c => (AIContent)new FunctionCallContent(c.Id, c.Call.Name,
                    c.Call.Arguments?.ToDictionary(a => a.Key, a => (object?)a.Value)))
                .ToList()));

            messages.Add(new ChatMessage(ChatRole.Tool, calls
                .Select(c => (AIContent)new FunctionResultContent(c.Id, c.Call.Result))
                .ToList()));
        }

        messages.Add(new ChatMessage(ChatRole.Assistant, run.Text));
        return new ChatResponse(messages);
    }
}
