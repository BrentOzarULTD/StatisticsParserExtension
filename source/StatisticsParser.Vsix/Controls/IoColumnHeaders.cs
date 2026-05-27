using System.Collections.Generic;
using StatisticsParser.Core.Models;
using StatisticsParser.Core.Parsing;

namespace StatisticsParser.Vsix.Controls
{
    // Per-column metadata used by the diff renderer: the language-aware header text, the
    // suffix used to build IoRowDiff property paths (DeltaXxx / PercentChangeXxx / etc.),
    // and the lower-is-better polarity flag consumed by DiffCellPolarityConverter.
    //
    // The base StatisticsViewBuilder uses its own column spec (mapping to IoRowDisplay paths);
    // this one mirrors IoRowDiff's property naming convention.
    internal static class IoColumnHeaders
    {
        public sealed class Spec
        {
            public string Header { get; }
            public string PropertySuffix { get; }
            public bool LowerIsBetter { get; }

            public Spec(string header, string propertySuffix, bool lowerIsBetter)
            {
                Header = header;
                PropertySuffix = propertySuffix;
                LowerIsBetter = lowerIsBetter;
            }
        }

        // SegmentSkipped is treated as lower-is-better in v1 (TODO follow-up: this is ambiguous —
        // some users want it higher-is-better as it represents pages pruned by segment elimination).
        public static IReadOnlyDictionary<IoColumn, Spec> BuildSpec(ParserLanguage lang)
            => new Dictionary<IoColumn, Spec>
            {
                { IoColumn.Scan,                   new Spec(lang.HeaderScan,                   nameof(IoRow.Scan),                   true) },
                { IoColumn.Logical,                new Spec(lang.HeaderLogical,                nameof(IoRow.Logical),                true) },
                { IoColumn.Physical,               new Spec(lang.HeaderPhysical,               nameof(IoRow.Physical),               true) },
                { IoColumn.PageServer,             new Spec(lang.HeaderPageServer,             nameof(IoRow.PageServer),             true) },
                { IoColumn.ReadAhead,              new Spec(lang.HeaderReadAhead,              nameof(IoRow.ReadAhead),              true) },
                { IoColumn.PageServerReadAhead,    new Spec(lang.HeaderPageServerReadAhead,    nameof(IoRow.PageServerReadAhead),    true) },
                { IoColumn.LobLogical,             new Spec(lang.HeaderLobLogical,             nameof(IoRow.LobLogical),             true) },
                { IoColumn.LobPhysical,            new Spec(lang.HeaderLobPhysical,            nameof(IoRow.LobPhysical),            true) },
                { IoColumn.LobPageServer,          new Spec(lang.HeaderLobPageServer,          nameof(IoRow.LobPageServer),          true) },
                { IoColumn.LobReadAhead,           new Spec(lang.HeaderLobReadAhead,           nameof(IoRow.LobReadAhead),           true) },
                { IoColumn.LobPageServerReadAhead, new Spec(lang.HeaderLobPageServerReadAhead, nameof(IoRow.LobPageServerReadAhead), true) },
                { IoColumn.SegmentReads,           new Spec(lang.HeaderSegmentReads,           nameof(IoRow.SegmentReads),           true) },
                { IoColumn.SegmentSkipped,         new Spec(lang.HeaderSegmentSkipped,         nameof(IoRow.SegmentSkipped),         true) },
                { IoColumn.PercentRead,            new Spec(lang.HeaderPercentRead,            nameof(IoRow.PercentRead),            true) },
            };
    }
}
