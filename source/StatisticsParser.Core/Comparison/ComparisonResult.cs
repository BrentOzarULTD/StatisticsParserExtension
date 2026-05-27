using System;
using System.Collections.Generic;
using StatisticsParser.Core.Parsing;

namespace StatisticsParser.Core.Comparison;

public class ComparisonResult
{
    public bool StatementsAligned { get; set; }
    public List<StatementDiff> Statements { get; set; } = new();
    public IoGrandTotalDiff IoGrandTotalDiff { get; set; } = new();
    public TimeRowDiff CompileGrandTotal { get; set; } = new();
    public TimeRowDiff ExecutionGrandTotal { get; set; } = new();
    public RowsAffectedDiff RowsAffectedGrandTotal { get; set; } = new();
    public ParserLanguage Language { get; set; } = ParserLanguage.English;
    public DateTime BaseCapturedAt { get; set; }
}
