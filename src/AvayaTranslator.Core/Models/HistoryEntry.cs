namespace AvayaTranslator.Core.Models;

public sealed class HistoryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
    public string ActionId { get; set; } = string.Empty;
    public string ActionName { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string InputText { get; set; } = string.Empty;
    public string OutputText { get; set; } = string.Empty;
    public string ReasoningText { get; set; } = string.Empty;
    public double ElapsedSeconds { get; set; }

    public HistoryEntry Clone()
    {
        return new HistoryEntry
        {
            Id = Id,
            TimestampUtc = TimestampUtc,
            ActionId = ActionId,
            ActionName = ActionName,
            Model = Model,
            InputText = InputText,
            OutputText = OutputText,
            ReasoningText = ReasoningText,
            ElapsedSeconds = ElapsedSeconds
        };
    }
}
