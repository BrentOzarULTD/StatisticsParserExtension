using System.Collections.Generic;
using StatisticsParser.Core.Models;

namespace StatisticsParser.Core.Comparison;

public class IoGrandTotalDiff
{
    public List<IoColumn> Columns { get; set; } = new();
    public List<IoRowDiff> Data { get; set; } = new();
    public IoRowDiff Total { get; set; } = new();
}
