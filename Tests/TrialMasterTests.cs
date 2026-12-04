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
    public void FormalKindIsInheritedAndGuidanceIsSkippedEvenWithoutLiveData()
    {
        var master = Master;
        Assert.Equal("出発信号機", master.Routes[1].Kind);
        Assert.True(master.Routes[2].IsGuidance);
        var result = TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t1\tTH999_3RZ\t\t"), "TH999",
            Frame with { Connected = false, Fresh = false, CableClear = false, Values = new Dictionary<TrialField, string>() }, Catalog, master);
        Assert.Empty(result.Errors);
        var skip = Assert.Single(result.Source!.Rows.Single().Skipped);
        Assert.Equal("Skip", skip.Outcome);
        Assert.Contains("未実施・サーバー側対応待ち", skip.Reason);
        Assert.Empty(result.Source.Rows.Single().Routes);
    }
    [Fact]
    public void GuidanceWithoutZNeverAutoEnablesFromReceivedKeysAndNormalSiblingRemains()
    {
        // Fully valid equipment and no Z suffix: only the formal type sets the policy.
        var master = Master with { Routes = Master.Routes.Select(r => r.Name == "TH999_1R" ? r with { Kind = "誘導信号機", Error = "鎖錠の根拠不足" } : r).ToArray() };
        var result = TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t1\tTH999_1R\t\tTH999_2R\t21R"), "TH999", Frame, Catalog, master);
        Assert.Empty(result.Errors);
        Assert.Equal("TH999_2R", Assert.Single(result.Source!.Rows.Single().Routes).Name);
        Assert.Equal("Skip", Assert.Single(result.Source.Rows.Single().Skipped).Outcome);
    }
    [Fact]
    public void ZSuffixAloneDoesNotMakeGuidance()
    {
        var master = Master with { Routes = Master.Routes.Select(r => r.Name == "TH999_1R" ? r with { Name = "TH999_1RZ" } : r).ToArray() };
        var frame = Frame with { Values = Frame.Values.ToDictionary(p => p.Key.Name == "TH999_1R" ? p.Key with { Name = "TH999_1RZ" } : p.Key, p => p.Value) };
        var result = TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t1\tTH999_1RZ\t\t"), "TH999", frame, Catalog, master);
        Assert.Empty(result.Errors);
        Assert.Single(result.Source!.Rows.Single().Routes);
        Assert.Empty(result.Source.Rows.Single().Skipped);
    }
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void InseparableGuidanceBlocksBothDirectionsEvenWhenSiblingSlotIsAbsent(bool sourceGuidance, bool bothSlots)
    {
        var master = Master with {
            CentralPairs = new[] { new TrialCentralPair("TH999_1R", "TH999_2R") },
            Routes = Master.Routes.Select(r => r.Name == (sourceGuidance ? "TH999_1R" : "TH999_2R") ? r with { Kind = "誘導信号機" } : r).ToArray()
        };
        string cells = bothSlots ? "TH999_1R\tTH999_2R\t" : (sourceGuidance ? "TH999_2R" : "TH999_1R") + "\t\t";
        var result = TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t1\t" + cells), "TH999", Frame, Catalog, master);
        Assert.Empty(result.Errors);
        Assert.Empty(result.Source!.Rows.Single().Routes);
        Assert.Equal(bothSlots ? 2 : 1, result.Source.Rows.Single().Skipped.Count);
        Assert.All(result.Source.Rows.Single().Skipped, s => Assert.Equal("Skip", s.Outcome));
        Assert.Contains(result.Source.Rows.Single().Skipped, s => s.Reason.Contains("不可分"));
    }
    [Fact]
    public void MissingOrUnknownFormalKindCannotUseSinglePointFallback()
    {
        var table = PastedTrialTable.Parse("TH999\t1\tTH999_2R\t\t\t21R");
        var noMaster = TrialTableResolver.Resolve(table, "TH999", Frame, Catalog);
        Assert.Empty(noMaster.Source!.Rows.Single().Routes);
        Assert.Equal("未実行", Assert.Single(noMaster.Source.Rows.Single().Skipped).Outcome);
        Assert.Contains(noMaster.Errors, e => e.Reason.Contains("正式進路種別"));
        var unknown = Master with { Routes = Master.Routes.Select(r => r with { Kind = "" }).ToArray() };
        Assert.Empty(TrialTableResolver.Resolve(table, "TH999", Frame, Catalog, unknown).Source!.Rows.Single().Routes);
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
    public void MultipleRoutesKeepSparseOrderAndRowWideExpectedPoints()
    {
        var result = TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t7\tTH999_2R\tなし\tTH999_1R\t21R"), "TH999", Frame, Catalog, Master);
        Assert.Empty(result.Errors);
        var routes = result.Source!.Rows.Single().Routes;
        Assert.Equal(new[] {"TH999_2R","TH999_1R"}, routes.Select(r=>r.Name));
        Assert.Equal(new[] {0,2}, routes.Select(r=>r.SourcePosition));
        Assert.Contains(new TrialField("Points","TH999_W21","State"), routes[0].RequiredStates.Keys);
        Assert.Contains(new TrialField("Points","TH999_W21","State"), routes[1].RequiredStates.Keys);
        Assert.Empty(routes[1].RequiredLights);
    }
    [Fact]
    public void MissingProcedureNamesEveryRouteSlotRatherThanGuessingAssignments()
    {
        var result = TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t7\tTH999_1R\t\tTH999_2R\t21R"), "TH999", Frame, Catalog);
        Assert.Empty(result.Source!.Rows.SelectMany(r => r.Routes));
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
    public void ConflictingPointRouteIsSkippedWhileIndependentSiblingRemains()
    {
        var result = TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t7\tTH999_1R\tTH999_2R\t\t21N"), "TH999", Frame, Catalog, Master);
        Assert.Equal("TH999_1R", Assert.Single(result.Source!.Rows.Single().Routes).Name);
        Assert.Equal("TH999_2R", Assert.Single(result.Source.Rows.Single().Skipped).Route);
        Assert.Contains(result.Errors,e=>e.Column==4 && e.Reason.Contains("全操作後"));
    }
    [Fact]
    public void SharedTrackDoesNotReplaceExclusiveSignalEvidence()
    {
        var master = Master with { Routes = Master.Routes.Select(r=>r with { Tracks=new[]{"TH999_T1"}, Points=new Dictionary<string,int>() }).ToArray() };
        var result = TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t7\tTH999_1R\tTH999_2R\t\t"), "TH999", Frame, Catalog, master);
        Assert.Empty(result.Errors);
        Assert.All(result.Source!.Rows.Single().Routes,r=>Assert.All(r.Evidence,e=>Assert.Equal("Signals", e.Field.Collection)));
        var shared = master with { Routes=master.Routes.Select(r=>r with { Signals=new[]{"S1"} }).ToArray() };
        Assert.Empty(TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t7\tTH999_1R\tTH999_2R\t\t"),"TH999",Frame,Catalog,shared).Source!.Rows.SelectMany(r => r.Routes));
    }
    [Fact]
    public void ComplexPointExpressionIsNotFlattenedAndDuplicateMasterRoutesAreNotChosen()
    {
        var complex = TrialMaster.Parse(RouteCsv,Signals(("S1","TH999_1R")),new Dictionary<string,string>{["TH999"]=Table.Replace("1R,(A),", "1R,(A),21 又は (22)")});
        Assert.Contains("条件式",complex.Routes[0].Error);
        var duplicate = Master with {Routes=Master.Routes.Concat(Master.Routes).ToArray()};
        Assert.Empty(TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t1\tTH999_1R\t\t\t"),"TH999",Frame,Catalog,duplicate).Source!.Rows.SelectMany(r => r.Routes));
    }
    [Fact]
    public void NoLeverTargetUsesExplicitPrecedingSourceWithoutInventingRoutesReceipt()
    {
        const string pairs = "総括制御元,総括制御先,てこ条件(方向の場合),総括種類\nTH999_1R,TH999_2R,,てこナシ";
        var master = TrialMaster.Parse(RouteCsv, Signals(("S1","TH999_1R"),("S2","TH999_2R")), new Dictionary<string,string>{["TH999"]=Table}, pairs);
        var values = Frame.Values.Where(p => p.Key.Collection != "Routes" || p.Key.Name != "TH999_2R").ToDictionary();
        var result = TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t7\tTH999_1R\tTH999_2R\t\t21R"),"TH999",Frame with { Values=values },Catalog,master);
        Assert.Empty(result.Errors);
        var routes=result.Source!.Rows.Single().Routes;
        Assert.Equal(2,routes.Count);
        Assert.All(routes,r=>Assert.Equal("TH999_1R",r.OperationRoute));
        Assert.All(routes,r=>Assert.Equal("L1",r.Lever));
        var reversed=TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t7\tTH999_2R\tTH999_1R\t\t21R"),"TH999",Frame with {Values=values},Catalog,master);
        Assert.Contains(reversed.Source!.Rows.Single().Skipped,s=>s.Route=="TH999_2R" && s.Reason.Contains("先行枠"));
    }
    [Fact]
    public void InseparableGroupIncludesChildPointEvenWhenItsDisplayIsUnavailable()
    {
        var master = Master with { CentralPairs = new[] { new TrialCentralPair("TH999_1R", "TH999_2R") } };
        var catalog = Catalog with { Lights = Array.Empty<TrialPointLight>() };
        var result = TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t7\tTH999_1R\tTH999_2R\t\t"), "TH999", Frame, catalog, master);
        var route = Assert.Single(result.Source!.Rows.Single().Routes);
        Assert.Equal("TH999_1R", route.Name);
        Assert.Equal("1", route.RequiredStates[new("Points", "TH999_W21", "State")]);
        Assert.Single(result.Source.Rows.Single().Skipped);
        var conflict = TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t7\tTH999_1R\tTH999_2R\t\t21N"), "TH999", Frame, catalog, master);
        Assert.Empty(conflict.Source!.Rows.Single().Routes);
    }

    [Fact]
    public void SharedSourceSignalRequiresFormalPairAndExclusiveTargetSignal()
    {
        const string pairs = "総括制御元,総括制御先,てこ条件(方向の場合),総括種類\nTH999_1R,TH999_2R,,てこナシ";
        var master = TrialMaster.Parse(RouteCsv,Signals(("S1","TH999_1R,TH999_OTHER"),("S2","TH999_2R")),new Dictionary<string,string>{["TH999"]=Table},pairs);
        var result=TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t7\tTH999_1R\tTH999_2R\t\t21R"),"TH999",Frame,Catalog,master);
        Assert.Empty(result.Errors);
        var source=result.Source!.Rows.Single().Routes[0];
        Assert.Equal("S1",source.Evidence.Single().Field.Name);
        Assert.Equal("S2",source.Corroboration.Single().Field.Name);
        var noPair=master with {CentralPairs=Array.Empty<TrialCentralPair>()};
        Assert.Contains(TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t7\tTH999_1R\tTH999_2R\t\t21R"),"TH999",Frame,Catalog,noPair).Source!.Rows.Single().Skipped,s=>s.Route=="TH999_1R");
    }
    [Fact]
    public void RemoteStationUsesFormalOperationBindingAndMissingStationIsExcluded()
    {
        var table=PastedTrialTable.Parse("TH999\t1\tTH999_1R\t\t\t");
        var remote=Catalog with {PhysicalStation="TH998"};
        Assert.Single(TrialTableResolver.Resolve(table,"TH999",Frame,remote,Master).Source!.Rows.Single().Routes);
        var absent=remote with {Origins=Array.Empty<TrialOrigin>()};
        Assert.Equal("対象外",TrialTableResolver.Resolve(table,"TH999",Frame,absent,Master).Source!.Rows.Single().Skipped.Single().Outcome);
    }

    [Fact]
    public void UnlistedMasterPointIsAdditionalObservationNotAnInventedCommand()
    {
        var result=TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t1\tTH999_2R\t\t\t"),"TH999",Frame,Catalog,Master);
        Assert.Empty(result.Errors);
        var route=Assert.Single(result.Source!.Rows.Single().Routes);
        Assert.Equal("1",route.RequiredStates[new("Points","TH999_W21","State")]);
        Assert.Equal("L2",route.Lever);
        Assert.Single(route.RequiredLights);
    }

    [Fact]
    public void PointRouteUsesItsPointLampWithFormalSignalDataWithoutRequiringAnotherLamp()
    {
        var catalog=Catalog with { Signals=Array.Empty<TrialSignalLight>() };
        var result=TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t1\tTH999_2R\t\t\t21R"),"TH999",Frame,catalog,Master);
        Assert.Empty(result.Errors);
        var route=Assert.Single(result.Source!.Rows.Single().Routes);
        Assert.Equal("S2",route.Evidence.Single().Field.Name);
        Assert.Equal("W21R",route.Lights.Single().Layer);
        var noPoint=TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t1\tTH999_1R\t\t\t"),"TH999",Frame,catalog,Master);
        Assert.Empty(noPoint.Source!.Rows.Single().Routes);
    }

}
