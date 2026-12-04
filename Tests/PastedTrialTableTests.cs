using Tatehama_Interlocking_Panel.PointTrials;
using Xunit;

public class PastedTrialTableTests
{
    private const string Header = "\tNo\t進路名①\t進路名②\t進路名③\t制御される転てつ器";
    private const string Input = "TH999\t1\tTH999_1R\t\t\t21R";
    private static readonly TrialField Point = new("Points", "TH999_W21", "State");
    private static readonly TrialVisual Light = new("TH999_W21_R", "OtherLight");
    private static readonly TrialVisual Track = new("TH999_1T_W21R", "TrackLight");
    private static TrialCatalog Catalog => new(new[] { new TrialOrigin("TH999_1", "TH999_1", 2, null) },
        new[] { new TrialDestination("TH999_1P", "TH999_1P") },
        new[] { new TrialPointLight(Light, Point.Name, 1) },
        new[] { new TrialPointTrack(Track, "TH999_1T", new Dictionary<string, int> { [Point.Name] = 1 }) });
    private static TrialMaster Master => new(new[] { new TrialMasterRoute("TH999_1R",
        new Dictionary<string, int> { [Point.Name] = 1 }, new[] { "TH999_1T" }, new[] { "S1" }, "合成マスター", null) { Kind = "出発信号機" } });
    private static TrialFrame Frame => new(1, 1, true, true, true, new Dictionary<TrialField, string> {
        [new("Signals", "S1", "Phase")] = "1", [Point] = "0", [new("Routes", "TH999_1R", "LeverName")] = "TH999_1",
        [new("Routes", "TH999_1R", "LeverState")] = "2", [new("Routes", "TH999_1R", "DestinationButtonName")] = "TH999_1P",
        [new("Routes", "TH999_1R", "IsRouteSecured")] = "0", [new("PhysicalLevers", "TH999_1", "State")] = "1",
        [new("PhysicalButtons", "TH999_1P", "IsRaised")] = "0", [new("TrackCircuits", "TH999_1T", "Lock")] = "false",
        [new("TrackCircuits", "TH999_1T", "On")] = "false" });
    private static TrialResolution Resolve(string input = Input, TrialCatalog? catalog = null, TrialFrame? frame = null)
        => TrialTableResolver.Resolve(PastedTrialTable.Parse(input), "TH999", frame ?? Frame, catalog ?? Catalog, Master);

    [Fact]
    public void HeaderSparseColumnsAndNoRouteSeparatorsKeepOriginalPositionsAndDuplicates()
    {
        var row = "TH999\t7\t\tなし\tTH999_1R\t21R" + new string('\t', 9) + "22N";
        var table = PastedTrialTable.Parse(Header + "\r\n" + row + "\r\n\t\tなし\tなし\tなし\r\n\r\n" + row + "\r\nTH998S\t1\t\t\t\t");
        Assert.Empty(table.Errors);
        Assert.Equal(new[] { 2, 5, 6 }, table.Rows.Select(r => r.Row));
        Assert.Equal(new[] { "7", "7", "1" }, table.Rows.Select(r => r.Number));
        Assert.Equal(new string?[] { null, null, "TH999_1R" }, table.Rows[0].RouteCells);
        Assert.Equal(15, table.Rows[0].Cells.Count);
        Assert.Equal(new[] { 6, 15 }, table.Rows[0].Points.Select(p => p.Column));
        Assert.Equal(2, table.SeparatorCount);
    }
    [Theory]
    [InlineData("TH999\t1\tTH999_1R", 4)]
    [InlineData("\t1\tTH999_1R\t\t\t21R", 1)]
    [InlineData("TH999\t\tTH999_1R\t\t\t21R", 2)]
    [InlineData("TH999\t1\tTH998_1R\t\t\t21R", 3)]
    [InlineData("TH999\t1\tTH999_1R\t\t\t21X", 6)]
    [InlineData("TH999\t1\tTH999_1R\t\t\t21R\t21N", 7)]
    public void MalformedRowsReportColumnWithoutDroppingRow(string input, int column)
    {
        var table = PastedTrialTable.Parse(input);
        Assert.Single(table.Rows);
        Assert.Contains(table.Errors, e => e.Row == 1 && e.Column == column);
        Assert.Null(TrialTableResolver.Resolve(table, "TH999", Frame, Catalog).Source);
    }
    [Theory]
    [InlineData("\"TH999")]
    [InlineData("\"TH999\"x\t1\tTH999_1R\t\t\t21R")]
    [InlineData("TH999\t1\t\"TH999_1R\nTH999_2R\"\t\t\t21R")]
    public void BrokenOrMultilineCellsCannotLoad(string text) => Assert.False(PastedTrialTable.Parse(text).IsValid);
    [Fact]
    public void QuotedCellsAndTrailingBlankColumnsAreRetained()
    {
        var table = PastedTrialTable.Parse("\"TH999\"\t\"1\"\tTH999_1R\t\t\t21R\t\t");
        Assert.Empty(table.Errors); Assert.Equal(8, table.Rows.Single().Cells.Count);
    }
    [Fact]
    public async Task SingleRouteUsesOnlyExplicitPointBindingsAndRetainsSlotAndDuplicates()
    {
        var input = "TH999\t1\t\tなし\tTH999_1R\t21R";
        var resolution = Resolve(input + "\n" + input);
        Assert.Empty(resolution.Errors);
        var rows = await resolution.Source!.ReadAsync(CancellationToken.None);
        Assert.Equal(2, rows.Count); Assert.Equal(new[] { 1, 2 }, rows.Select(r => r.SourceRow));
        var route = rows[0].Routes.Single();
        Assert.Equal(2, route.SourcePosition); Assert.Equal("TH999_1P", route.DestinationLayer);
        Assert.Equal("1", route.RequiredStates[Point]);
        Assert.Equal(new TrialTransition(new("Signals", "S1", "Phase"), "1", TrialTransition.Proceed), route.Evidence.Single());
        Assert.Equal(Light, route.Lights.Single()); Assert.Equal(Track, route.Tracks.Single());
    }
    [Theory]
    [InlineData("TH999\t1\tTH999_1R\tTH999_2R\t\t21R", "正式")]
    [InlineData("TH999\t1\tTH999_1R\tTH999_1R\t\t21R", "操作設備")]
    [InlineData("TH999\t1\tTH999_1R\t\t\t21N", "全操作後")]
    [InlineData("TH999\t1\tTH999_9R\t\t\t21R", "正式")]
    public void UnresolvedRowsRemainRecordedWithoutBlockingResolvedRows(string input, string reason)
    {
        var resolved = Resolve(Input + "\n" + input);
        Assert.NotNull(resolved.Source);
        Assert.Equal(2, resolved.Source.Rows.Count);
        Assert.Null(resolved.Source.Rows[0].PreflightError);
        Assert.NotEmpty(resolved.Source.Rows[1].Skipped);
        Assert.Contains(resolved.Errors, e => e.Row == 2 && e.Reason.Contains(reason));
    }
    [Fact]
    public void EmptyAndNoneRoutesRemainExplicitRows()
    {
        var resolved = Resolve("TH999\t1\tなし\t\tなし\t");
        Assert.Empty(resolved.Errors); Assert.Empty(resolved.Source!.Rows.Single().Routes);
    }
    [Fact]
    public void AmbiguousOriginsOrDestinationsAndIncompleteBranchConditionsBlock()
    {
        var c = Catalog;
        Assert.Empty(Resolve(catalog: c with { Origins = c.Origins.Concat(c.Origins).ToArray() }).Source!.Rows.SelectMany(r => r.Routes));
        Assert.Empty(Resolve(catalog: c with { Destinations = c.Destinations.Concat(c.Destinations).ToArray() }).Source!.Rows.SelectMany(r => r.Routes));
        Assert.Empty(Resolve(catalog: c with { Lights = Array.Empty<TrialPointLight>() }).Source!.Rows.SelectMany(r => r.Routes));
        Assert.Empty(Resolve(catalog: c with { Tracks = new[] { c.Tracks[0] with { Conditions = new Dictionary<string,int> { [Point.Name] = 1, ["TH999_W22"] = 0 } } } }).Source!.Rows.SelectMany(r => r.Routes));
    }
    [Fact]
    public void OtherPointBranchesCannotContributeEvidenceOrVisuals()
    {
        var c = Catalog;
        var unrelated = new TrialPointTrack(new("TH999_2T_W22R", "TrackLight"), "TH999_2T", new Dictionary<string,int> { ["TH999_W22"] = 1 });
        var resolved = Resolve(catalog: c with { Tracks = c.Tracks.Append(unrelated).ToArray(), Lights = c.Lights.Append(new(new("OTHER", "OtherLight"), "TH999_W22", 1)).ToArray() });
        var route = resolved.Source!.Rows.Single().Routes.Single(); Assert.Single(route.Tracks); Assert.Single(route.Lights); Assert.Single(route.Evidence);
    }
    [Theory]
    [InlineData("Points", "TH999_W21", "State", "2")]
    [InlineData("TrackCircuits", "TH999_1T", "Lock", "true")]
    [InlineData("TrackCircuits", "TH999_1T", "On", "true")]
    [InlineData("Routes", "TH999_1R", "IsRouteSecured", "1")]
    [InlineData("PhysicalButtons", "TH999_1P", "IsRaised", "1")]
    public void UnreadyCurrentDataCannotStart(string collection, string name, string property, string value)
    {
        var frame = Frame; var values = frame.Values.ToDictionary(p => p.Key, p => p.Value);
        values[new(collection,name,property)] = value;
        Assert.Empty(Resolve(frame: frame with { Values = values }).Source!.Rows.SelectMany(r => r.Routes));
        Assert.Empty(Resolve(frame: Frame with { Fresh = false }).Source!.Rows.SelectMany(r => r.Routes));
    }
}
