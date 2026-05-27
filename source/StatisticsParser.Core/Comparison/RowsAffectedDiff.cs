namespace StatisticsParser.Core.Comparison;

public class RowsAffectedDiff
{
    public int? BaseCount { get; set; }
    public int? NewCount { get; set; }
    public int? Delta { get; set; }
    public double? PercentChange { get; set; }
    public string Label { get; set; } = "";
    public DiffPresence Presence { get; set; } = DiffPresence.BothMatched;
}
