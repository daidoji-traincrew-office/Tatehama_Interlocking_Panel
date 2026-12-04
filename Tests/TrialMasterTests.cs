using Tatehama_Interlocking_Panel.PointTrials;
using Xunit;

public class TrialMasterTests
{
    private const string RouteCsv = "進路名,進路鎖錠するべき軌道回路リスト\nTH999_1R,TH999_T1\nTH999_2R,TH999_T2\nTH999_3RZ,TH999_T3";
    private static string Signals(params (string Signal, string Routes)[] rows) => "DB名," + string.Join(',', Enumerable.Range(1, 11).Select(i => "対応進路名" + i)) + "\n"
        + string.Join('\n', rows.Select(r => r.Signal + "," + r.Routes));
    private const string Table = "名称,from,dash,to,進路,番号,着点,鎖錠\n出発信号機,,,,,1R,(A),\n同上,,,,,2R,(B),(21)\n誘導信号機,,,,,3RZ,(C),";
    private static TrialMaster Master => TrialMaster.Parse(RouteCsv, Signals(("S1", "TH999_1R"), ("S2", "TH999_2R")), new Dictionary<string,string> { ["TH999"] = Table });
    private static TrialCatalog Catalog => new(new[] { new TrialOrigin("O1", "L1", 2, null), new TrialOrigin("O2", "L2", 2, null) },
        Array.Empty<TrialDestination>(), new[] { new TrialPointLight(new("W21R", "OtherLight"), "TH999_W21", 1) },
        new[] { new TrialPointTrack(new("T1", "TrackLight"), "TH999_T1", new Dictionary<string,int>()),
            new TrialPointTrack(new("T2", "TrackLight"), "TH999_T2", new Dictionary<string,int> { ["TH999_W21"] = 1 }) })
        { Signals = new[] { new TrialSignalLight(new("S1", "OtherLight"), "S1"), new TrialSignalLight(new("S2", "OtherLight"), "S2") } };
    private static TrialFrame Frame
    {
        get
        {
            var values = new Dictionary<TrialField,string> { [new("Points","TH999_W21","State")]="0" };
            foreach (int n in new[] {1,2})
            {
                values[new("Routes",$"TH999_{n}R","LeverName")]=$"L{n}";
                values[new("Routes",$"TH999_{n}R","LeverState")]="2";
                values[new("Routes",$"TH999_{n}R","DestinationButtonName")]="";
                values[new("Routes",$"TH999_{n}R","IsRouteSecured")]="0";
                values[new("PhysicalLevers",$"L{n}","State")]="1";
                values[new("Signals",$"S{n}","Phase")]="1";
                values[new("TrackCircuits",$"TH999_T{n}","On")]="false";
                values[new("TrackCircuits",$"TH999_T{n}","Lock")]="false";
            }
            return new(1,1,true,true,true,values);
        }
    }
    [Fact]
    public void SpacedRendoHeadersAreAcceptedButShiftedColumnsAreRejected()
    {
        var spaced = Table.Replace("名称", "名　　称").Replace("番号", "番　号");
        var master = TrialMaster.Parse(RouteCsv, Signals(("S1", "TH999_1R")), new Dictionary<string,string> { ["TH999"] = spaced });
        Assert.Equal(3, master.Routes.Count);
        Assert.Equal("TH999_1R", master.Routes[0].Name);
        Assert.Throws<InvalidDataException>(() => TrialMaster.Parse(RouteCsv, Signals(("S1", "TH999_1R")),
            new Dictionary<string,string> { ["TH999"] = spaced.Replace("番　号", "別列") }));
    }
    [Fact]
    public void BlankPointsUseExactSignalAndPlainTrackWithoutInventingSwitches()
    {
        var result = TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t1\tTH999_1R\t\t\t"), "TH999", Frame, Catalog, Master);
        Assert.Empty(result.Errors);
        var route = result.Source!.Rows.Single().Routes.Single();
        Assert.Equal(new TrialVisual("S1","OtherLight"), route.Lights.Single());
        Assert.Equal(new TrialVisual("T1","TrackLight"), route.Tracks.Single());
        Assert.Equal(new TrialField("Signals","S1","Phase"), route.Evidence.Single().Field);
        Assert.True(route.Evidence.Single().Matches("5")); Assert.False(route.Evidence.Single().Matches("6"));
        Assert.DoesNotContain(route.RequiredStates.Keys, f => f.Collection == "Points");
        Assert.Equal("1", route.RestoreStates[new("Signals","S1","Phase")]);
    }
    [Fact]
    public void MultipleRoutesKeepSparseOrderAndOnlyTheirOwnPointAndSignalAssignments()
    {
        var result = TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t7\tTH999_2R\tなし\tTH999_1R\t21R"), "TH999", Frame, Catalog, Master);
        Assert.Empty(result.Errors);
        var routes = result.Source!.Rows.Single().Routes;
        Assert.Equal(new[] {"TH999_2R","TH999_1R"}, routes.Select(r=>r.Name));
        Assert.Equal(new[] {0,2}, routes.Select(r=>r.SourcePosition));
        Assert.Contains(new TrialField("Points","TH999_W21","State"), routes[0].RequiredStates.Keys);
        Assert.DoesNotContain(new TrialField("Points","TH999_W21","State"), routes[1].RequiredStates.Keys);
    }
    [Fact]
    public void MissingProcedureNamesEveryRouteSlotRatherThanGuessingAssignments()
    {
        var result = TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t7\tTH999_1R\t\tTH999_2R\t21R"), "TH999", Frame, Catalog);
        Assert.Null(result.Source);
        Assert.Contains(result.Errors,e=>e.Column==3 && e.Reason.Contains("TH999_1R"));
        Assert.Contains(result.Errors,e=>e.Column==5 && e.Reason.Contains("TH999_2R"));
    }
    [Fact]
    public void GuidingSignalNeverFallsBackToTheOrdinarySignal()
    {
        var route = Master.Routes.Single(r=>r.Name=="TH999_3RZ");
        Assert.Empty(route.Signals);
        var master = TrialMaster.Parse(RouteCsv, Signals(("Shared", "TH999_1R,TH999_2R")), new Dictionary<string,string> { ["TH999"]=Table });
        Assert.All(master.Routes,r=>Assert.Empty(r.Signals));
    }
    [Fact]
    public void ConflictingStagePointsBlockTheWholeRowWithoutChangingOrderOrDroppingSiblings()
    {
        var result = TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t7\tTH999_1R\tTH999_2R\t\t21N"), "TH999", Frame, Catalog, Master);
        Assert.Null(result.Source);
        Assert.Contains(result.Errors,e=>e.Column==4 && e.Reason.Contains("時点別"));
    }
    [Fact]
    public void SharedTrackDoesNotReplaceExclusiveSignalEvidence()
    {
        var master = Master with { Routes = Master.Routes.Select(r=>r with { Tracks=new[]{"TH999_T1"}, Points=new Dictionary<string,int>() }).ToArray() };
        var result = TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t7\tTH999_1R\tTH999_2R\t\t"), "TH999", Frame, Catalog, master);
        Assert.Empty(result.Errors);
        Assert.All(result.Source!.Rows.Single().Routes,r=>Assert.All(r.Evidence,e=>Assert.Equal("Signals", e.Field.Collection)));
        var shared = master with { Routes=master.Routes.Select(r=>r with { Signals=new[]{"S1"} }).ToArray() };
        Assert.Null(TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t7\tTH999_1R\tTH999_2R\t\t"),"TH999",Frame,Catalog,shared).Source);
    }
    [Fact]
    public void ComplexPointExpressionIsNotFlattenedAndDuplicateMasterRoutesAreNotChosen()
    {
        var complex = TrialMaster.Parse(RouteCsv,Signals(("S1","TH999_1R")),new Dictionary<string,string>{["TH999"]=Table.Replace("1R,(A),", "1R,(A),21 又は (22)")});
        Assert.Contains("条件式",complex.Routes[0].Error);
        var duplicate = Master with {Routes=Master.Routes.Concat(Master.Routes).ToArray()};
        Assert.Null(TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t1\tTH999_1R\t\t\t"),"TH999",Frame,Catalog,duplicate).Source);
    }
}
