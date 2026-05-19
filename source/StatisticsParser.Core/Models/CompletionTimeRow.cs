using System;

namespace StatisticsParser.Core.Models;

public class CompletionTimeRow : IResultRow
{
    public RowType RowType => RowType.CompletionTime;
    public DateTimeOffset Timestamp { get; set; }

    /// <summary>
    /// The label that preceded the timestamp in the message (e.g. "Completion time: ",
    /// "Hora de finalización: "). Taken verbatim from the output, so it is already in
    /// whatever language SSMS emitted, and the rendering layer echoes it back unchanged.
    /// </summary>
    public string Label { get; set; } = "";
}
