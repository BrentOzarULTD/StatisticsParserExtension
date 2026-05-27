using System;

namespace StatisticsParser.Core.Comparison;

public class CompletionTimeDiff
{
    public DateTimeOffset? BaseTimestamp { get; set; }
    public DateTimeOffset? NewTimestamp { get; set; }
    public TimeSpan? Delta { get; set; }
    public string Label { get; set; } = "";
    public DiffPresence Presence { get; set; } = DiffPresence.BothMatched;
}
