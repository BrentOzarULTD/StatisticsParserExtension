using StatisticsParser.Core.Models;

namespace StatisticsParser.Core.Comparison;

public class TimeRowDiff
{
    public RowType RowType { get; set; } = RowType.ExecutionTime;

    public int? BaseCpuMs { get; set; }
    public int? NewCpuMs { get; set; }
    public int? DeltaCpuMs { get; set; }
    public double? PercentChangeCpuMs { get; set; }

    public int? BaseElapsedMs { get; set; }
    public int? NewElapsedMs { get; set; }
    public int? DeltaElapsedMs { get; set; }
    public double? PercentChangeElapsedMs { get; set; }

    public DiffPresence Presence { get; set; } = DiffPresence.BothMatched;
}
