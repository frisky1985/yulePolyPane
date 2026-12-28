namespace PolyPane.Core.Traceability;

/// <summary>
/// In-memory chat history for one project session. It is never written to disk and is
/// trimmed so a long conversation cannot grow the request without bound.
/// </summary>
public sealed class AiConversation
{
    public const int MaxRetainedMessages = 12;

    private readonly List<AiChatMessage> _messages = [];

    public IReadOnlyList<AiChatMessage> Messages => _messages;

    public void AddUser(string content) => Add("user", content);

    public void AddAssistant(string content) => Add("assistant", content);

    public void Clear() => _messages.Clear();

    /// <summary>Retained history followed by the new question.</summary>
    public IReadOnlyList<AiChatMessage> Build(string question)
    {
        var messages = new List<AiChatMessage>(_messages.Count + 1);
        messages.AddRange(_messages.Where(message => !string.IsNullOrWhiteSpace(message.Content)));
        messages.Add(new AiChatMessage("user", question));
        return messages;
    }

    private void Add(string role, string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return;
        }

        _messages.Add(new AiChatMessage(role, content.Trim()));
        if (_messages.Count > MaxRetainedMessages)
        {
            _messages.RemoveRange(0, _messages.Count - MaxRetainedMessages);
        }
    }
}
