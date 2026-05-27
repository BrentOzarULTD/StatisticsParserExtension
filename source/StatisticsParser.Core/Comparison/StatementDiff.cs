using System.Collections.Generic;

namespace StatisticsParser.Core.Comparison;

public class StatementDiff
{
    public int StatementIndex { get; set; }
    public IoGroupDiff? IoDiff { get; set; }
    public List<TimeRowDiff> TimeDiffs { get; set; } = new();
    public RowsAffectedDiff? RowsAffected { get; set; }
    public CompletionTimeDiff? CompletionTime { get; set; }
}
