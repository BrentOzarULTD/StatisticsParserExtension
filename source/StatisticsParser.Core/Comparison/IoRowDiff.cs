namespace StatisticsParser.Core.Comparison;

// Per-table IO diff. Base/New are carried alongside Delta/PercentChange so the rendering
// layer can drive tooltips or future Base/New columns without recomputing. Nullable when
// the row was only present on one side (see Presence).
public class IoRowDiff
{
    public string TableName { get; set; } = "";
    public DiffPresence Presence { get; set; } = DiffPresence.BothMatched;

    public int? BaseScan { get; set; }
    public int? NewScan { get; set; }
    public int? DeltaScan { get; set; }
    public double? PercentChangeScan { get; set; }

    public int? BaseLogical { get; set; }
    public int? NewLogical { get; set; }
    public int? DeltaLogical { get; set; }
    public double? PercentChangeLogical { get; set; }

    public int? BasePhysical { get; set; }
    public int? NewPhysical { get; set; }
    public int? DeltaPhysical { get; set; }
    public double? PercentChangePhysical { get; set; }

    public int? BasePageServer { get; set; }
    public int? NewPageServer { get; set; }
    public int? DeltaPageServer { get; set; }
    public double? PercentChangePageServer { get; set; }

    public int? BaseReadAhead { get; set; }
    public int? NewReadAhead { get; set; }
    public int? DeltaReadAhead { get; set; }
    public double? PercentChangeReadAhead { get; set; }

    public int? BasePageServerReadAhead { get; set; }
    public int? NewPageServerReadAhead { get; set; }
    public int? DeltaPageServerReadAhead { get; set; }
    public double? PercentChangePageServerReadAhead { get; set; }

    public int? BaseLobLogical { get; set; }
    public int? NewLobLogical { get; set; }
    public int? DeltaLobLogical { get; set; }
    public double? PercentChangeLobLogical { get; set; }

    public int? BaseLobPhysical { get; set; }
    public int? NewLobPhysical { get; set; }
    public int? DeltaLobPhysical { get; set; }
    public double? PercentChangeLobPhysical { get; set; }

    public int? BaseLobPageServer { get; set; }
    public int? NewLobPageServer { get; set; }
    public int? DeltaLobPageServer { get; set; }
    public double? PercentChangeLobPageServer { get; set; }

    public int? BaseLobReadAhead { get; set; }
    public int? NewLobReadAhead { get; set; }
    public int? DeltaLobReadAhead { get; set; }
    public double? PercentChangeLobReadAhead { get; set; }

    public int? BaseLobPageServerReadAhead { get; set; }
    public int? NewLobPageServerReadAhead { get; set; }
    public int? DeltaLobPageServerReadAhead { get; set; }
    public double? PercentChangeLobPageServerReadAhead { get; set; }

    public int? BaseSegmentReads { get; set; }
    public int? NewSegmentReads { get; set; }
    public int? DeltaSegmentReads { get; set; }
    public double? PercentChangeSegmentReads { get; set; }

    public int? BaseSegmentSkipped { get; set; }
    public int? NewSegmentSkipped { get; set; }
    public int? DeltaSegmentSkipped { get; set; }
    public double? PercentChangeSegmentSkipped { get; set; }

    public double? BasePercentRead { get; set; }
    public double? NewPercentRead { get; set; }
    public double? DeltaPercentRead { get; set; }
    public double? PercentChangePercentRead { get; set; }
}
