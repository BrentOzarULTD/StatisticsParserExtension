using System.Collections.Generic;
using StatisticsParser.Core.Models;

namespace StatisticsParser.Core.Comparison;

public class IoGroupDiff
{
    public string TableId { get; set; } = "";
    public List<IoColumn> Columns { get; set; } = new();
    public List<IoRowDiff> Data { get; set; } = new();
    public IoRowDiff Total { get; set; } = new();
    public bool Aligned { get; set; }
}
