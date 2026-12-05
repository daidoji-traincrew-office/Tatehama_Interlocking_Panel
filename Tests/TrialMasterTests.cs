using Tatehama_Interlocking_Panel.PointTrials;
using Xunit;

/// <summary>受信進路と通常盤の照合、および旧マスターの独立した読込を確認する。</summary>
public class TrialMasterTests
{
    private const string RouteCsv = "進路名,進路鎖錠するべき軌道回路リスト\nTH999_1R,TH999_T1\nTH999_2R,TH999_T2\nTH999_3RZ,TH999_T3";
    private const string Table = "名称,from,dash,to,進路,番号,着点,鎖錠\n出発信号機,,,,,1R,(A),\n同上,,,,,2R,(B),(21)\n誘導信号機,,,,,3RZ,(C),";
    /// <summary>旧マスターの信号CSVを作る。</summary>
    private static string Signals(params (string Signal, string Routes)[] rows) => "DB名," + string.Join(',', Enumerable.Range(1, 11).Select(i => "対応進路名" + i)) + "\n"
        + string.Join('\n', rows.Select(r => r.Signal + "," + r.Routes));
    private static TrialMaster Master => TrialMaster.Parse(RouteCsv, Signals(("S1", "TH999_1R"), ("S2", "TH999_2R")), new Dictionary<string, string> { ["TH999"] = Table });
    private static TrialCatalog Catalog => new(new[] { new TrialOrigin("O1", "L1", 2, null, "操作盤"), new TrialOrigin("O2", "L2", 2, null) },
        new[] { new TrialDestination("D1", "TH999_A", "表示盤") }) { PhysicalStation = "TH998" };
    private static TrialFrame Frame
    {
        get
        {
            var values = new Dictionary<TrialField, string>();
            foreach (int n in new[] { 1, 2 })
            {
                values[new("Routes", $"TH999_{n}R", "LeverName")] = $"L{n}";
                values[new("Routes", $"TH999_{n}R", "LeverState")] = "2";
                values[new("Routes", $"TH999_{n}R", "DestinationButtonName")] = "";
                values[new("Routes", $"TH999_{n}R", "IsRouteSecured")] = "0";
                values[new("PhysicalLevers", $"L{n}", "State")] = "1";
            }
            values[new("PhysicalButtons", "TH999_A", "IsRaised")] = "0";
            return new(1, 1, true, true, true, values);
        }
    }

    /// <summary>旧マスター単独の種別継承を保つ。</summary>
    [Fact]
    public void FormalKindIsInheritedByIndependentMasterParser()
    {
        Assert.Equal("出発信号機", Master.Routes[1].Kind);
        Assert.True(Master.Routes[2].IsGuidance);
    }

    /// <summary>旧CSVの空白付き見出しを受け入れ、列ずれを拒否する。</summary>
    [Fact]
    public void SpacedRendoHeadersAreAcceptedButShiftedColumnsAreRejected()
    {
        var spaced = Table.Replace("名称", "名　　称").Replace("番号", "番　号");
        var master = TrialMaster.Parse(RouteCsv, Signals(("S1", "TH999_1R")), new Dictionary<string, string> { ["TH999"] = spaced });
        Assert.Equal(3, master.Routes.Count);
        Assert.Equal("TH999_1R", master.Routes[0].Name);
        Assert.Throws<InvalidDataException>(() => TrialMaster.Parse(RouteCsv, Signals(("S1", "TH999_1R")),
            new Dictionary<string, string> { ["TH999"] = spaced.Replace("番　号", "別列") }));
    }

    /// <summary>旧信号CSVは共有信号から個別進路を推測しない。</summary>
    [Fact]
    public void GuidingSignalNeverFallsBackToTheOrdinarySignal()
    {
        Assert.Empty(Master.Routes.Single(r => r.Name == "TH999_3RZ").Signals);
        var master = TrialMaster.Parse(RouteCsv, Signals(("Shared", "TH999_1R,TH999_2R")), new Dictionary<string, string> { ["TH999"] = Table });
        Assert.All(master.Routes, r => Assert.Empty(r.Signals));
    }

    /// <summary>旧マスターの複雑な転てつ器条件を単純化しない。</summary>
    [Fact]
    public void ComplexPointExpressionIsNotFlattened()
    {
        var master = TrialMaster.Parse(RouteCsv, Signals(("S1", "TH999_1R")), new Dictionary<string, string> { ["TH999"] = Table.Replace("1R,(A),", "1R,(A),21 又は (22)") });
        Assert.Contains("条件式", master.Routes[0].Error);
    }

    /// <summary>転てつ器列なしと従来形式をどちらも読み込む。</summary>
    [Fact]
    public void FiveColumnHeaderAndLegacyPointsAreAccepted()
    {
        var compact = PastedTrialTable.Parse("\tNo\t進路名①\t進路名②\t進路名③\nTH999\t1\tTH999_1R\tなし\tなし");
        Assert.True(compact.IsValid);
        Assert.Empty(compact.Rows[0].Points);
        var legacy = PastedTrialTable.Parse("駅コード\tNo\t進路名①\t進路名②\t進路名③\t制御される転てつ器\nTH999\t1\tTH999_1R\t\t\t21R");
        Assert.True(legacy.IsValid);
        Assert.Equal("TH999_W21", Assert.Single(legacy.Rows[0].Points).Name);
    }

    /// <summary>受信進路だけで解決し、古い転てつ器指定を実行条件へ加えない。</summary>
    [Fact]
    public void ReceivedMetadataResolvesWithoutMasterOrPointEvidence()
    {
        var result = TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t7\tTH999_1R\t\t\t21R"), "TH999", Frame, Catalog);
        Assert.Empty(result.Errors);
        var row = Assert.Single(result.Source!.Rows);
        var route = Assert.Single(row.Routes);
        Assert.Equal("TH999", row.Station);
        Assert.Equal("TH998", row.DisplayStation);
        Assert.Equal("L1", route.Lever);
        Assert.Equal("TH999_1R", route.Name);
        Assert.Equal("O1", route.OriginLayer);
    }

    /// <summary>重複進路、空き枠、行順をそのまま残す。</summary>
    [Fact]
    public void SparseSlotsDuplicatesAndRowsArePreserved()
    {
        var result = TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t7\tTH999_1R\tなし\tTH999_1R\nTH999\t8\tTH999_2R\t\t"), "TH999", Frame, Catalog);
        Assert.Empty(result.Errors);
        Assert.Equal(new[] { "7", "8" }, result.Source!.Rows.Select(r => r.Number));
        Assert.Equal(new[] { 0, 2 }, result.Source.Rows[0].Routes.Select(r => r.SourcePosition));
        Assert.All(result.Source.Rows[0].Routes, r => Assert.Equal("TH999_1R", r.Name));
    }

    /// <summary>未受信の各枠をNGとして残す。</summary>
    [Fact]
    public void MissingReceivedRoutesRemainAsNgInEverySlot()
    {
        var result = TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t7\tTH999_X\t\tTH999_Y"), "TH999", Frame, Catalog);
        Assert.Empty(result.Source!.Rows[0].Routes);
        Assert.Equal(new[] { 0, 2 }, result.Source.Rows[0].Skipped.Select(s => s.Position));
        Assert.Equal(new[] { "TH999_X", "TH999_Y" }, result.Source.Rows[0].Skipped.Select(s => s.Route));
        Assert.Equal(new[] { 3, 5 }, result.Errors.Select(e => e.Column));
    }

    /// <summary>受信メタデータがあればZ付き進路も同じ規則で扱う。</summary>
    [Fact]
    public void ZSuffixHasNoSpecialSkipPolicy()
    {
        var frame = Frame with { Values = Frame.Values.ToDictionary(p => p.Key.Name == "TH999_1R" ? p.Key with { Name = "TH999_1RZ" } : p.Key, p => p.Value) };
        var result = TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t1\tTH999_1RZ\t\t"), "TH999", frame, Catalog);
        Assert.Empty(result.Errors);
        Assert.Equal("TH999_1RZ", Assert.Single(result.Source!.Rows[0].Routes).Name);
    }

    /// <summary>実設備名を指定した着点対応と盤の表示元を引き継ぐ。</summary>
    [Fact]
    public void ExactDestinationOverrideUsesPhysicalButtonAndView()
    {
        var overrides = TrialDestinationOverrides.Parse("進路名\t着点名\nTH999_1R\tTH999_A");
        var result = TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t1\tTH999_1R\t\t"), "TH999", Frame, Catalog, overrides);
        Assert.Empty(result.Errors);
        var route = Assert.Single(result.Source!.Rows[0].Routes);
        Assert.Equal("TH999_A", route.Destination);
        Assert.Equal("D1", route.DestinationLayer);
        Assert.Equal("表示盤", route.DestinationView);
        Assert.Equal("操作盤", route.OriginView);
    }

    /// <summary>着点なしを未指定と区別する。</summary>
    [Fact]
    public void ExplicitNoneOverridesReceivedDestination()
    {
        var values = Frame.Values.ToDictionary();
        values[new("Routes", "TH999_1R", "DestinationButtonName")] = "TH999_MISSING";
        var overrides = TrialDestinationOverrides.Parse("進路名\t着点名\nTH999_1R\tなし");
        Assert.True(overrides.ContainsKey("TH999_1R"));
        Assert.Null(overrides["TH999_1R"]);
        var result = TrialTableResolver.Resolve(PastedTrialTable.Parse("TH999\t1\tTH999_1R\t\t"), "TH999", Frame with { Values = values }, Catalog, overrides);
        Assert.Empty(result.Errors);
        Assert.Null(Assert.Single(result.Source!.Rows[0].Routes).Destination);
    }

    /// <summary>発着点がない場合と複数候補の場合をNGにする。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingOrAmbiguousSvgOriginAndDestinationAreNg(bool ambiguous)
    {
        var table = PastedTrialTable.Parse("TH999\t1\tTH999_1R\t\t");
        var originCatalog = Catalog with { Origins = ambiguous ? Catalog.Origins.Concat(Catalog.Origins).ToArray() : Array.Empty<TrialOrigin>() };
        Assert.Single(TrialTableResolver.Resolve(table, "TH999", Frame, originCatalog).Source!.Rows[0].Skipped);
        var destinationCatalog = Catalog with { Destinations = ambiguous ? Catalog.Destinations.Concat(Catalog.Destinations).ToArray() : Array.Empty<TrialDestination>() };
        var result = TrialTableResolver.Resolve(table, "TH999", Frame, destinationCatalog, new Dictionary<string, string?> { ["TH999_1R"] = "TH999_A" });
        Assert.Single(result.Source!.Rows[0].Skipped);
        Assert.Contains("着点", Assert.Single(result.Errors).Reason);
    }

    /// <summary>着点対応の欠落、誤記、重複を読み込み時に拒否する。</summary>
    [Theory]
    [InlineData("")]
    [InlineData("進路名\t着点\nTH999_1R\tTH999_A")]
    [InlineData("進路名\t着点名\nTH999_1R\tA")]
    [InlineData("進路名\t着点名\nTH999_1R\t")]
    [InlineData("進路名\t着点名\nTH999_1R\tなし\nTH999_1R\tTH999_A")]
    public void InvalidDestinationOverridesAreRejected(string text) => Assert.Throws<InvalidDataException>(() => TrialDestinationOverrides.Parse(text));

    /// <summary>同梱試験順序を転てつ器列なしで読み込む。</summary>
    [Fact]
    public async Task BundledPointTableUsesFiveColumns()
    {
        string path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../Data/PointTest.tsv"));
        var input = new LocalTsvInput();
        await input.LoadAsync(path, CancellationToken.None);
        Assert.True(input.Table!.IsValid);
        Assert.NotEmpty(input.Table.Rows);
        Assert.All(input.Table.Rows, row => Assert.Empty(row.Points));
    }

    /// <summary>全体照合では操作中の状態を許容し、直前確認を実行器へ任せる。</summary>
    [Fact]
    public void ActiveEquipmentStillMapsButMissingEquipmentIsNg()
    {
        var values = Frame.Values.ToDictionary();
        values[new("PhysicalLevers", "L1", "State")] = "2";
        values[new("Routes", "TH999_1R", "IsRouteSecured")] = "1";
        var table = PastedTrialTable.Parse("TH999\t1\tTH999_1R\t\t");
        Assert.Empty(TrialTableResolver.Resolve(table, "TH999", Frame with { Values = values }, Catalog).Errors);
        values.Remove(new("PhysicalLevers", "L1", "State"));
        var result = TrialTableResolver.Resolve(table, "TH999", Frame with { Values = values }, Catalog);
        Assert.Single(result.Source!.Rows[0].Skipped);
    }
    /// <summary>未作成の同梱対応表を空の辞書として扱う。</summary>
    [Fact]
    public async Task MissingBundledDestinationFileIsOptional()
    {
        var overrides = await TrialDestinationOverrides.LoadAsync(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".tsv"), CancellationToken.None);
        Assert.Empty(overrides);
    }
}
