using Tatehama_Interlocking_Panel.PointTrials;
using Xunit;

/// <summary>てこなし総括をSVG上の架空の発点操作へ置き換えずに照合する。</summary>
public sealed class TrialCentralPairTests
{
    private static readonly IReadOnlyList<TrialCentralPair> Pairs = TrialCentralPairs.Parse("総括制御元\t総括制御先\nTH67_25LC\tTH67_21L\nTH67_25LD\tTH67_22L");

    /// <summary>新野崎の2組は25Lだけ操作し、21Lと22Lの元枠と進路名を保持する。</summary>
    [Theory]
    [InlineData("25LC", "21L", "CP", "14")]
    [InlineData("25LD", "22L", "DP", "13")]
    public void NoLeverTargetUsesSourceInSameRow(string source, string target, string button, string number)
    {
        var result = Resolve(source, target, button, number);
        Assert.Empty(result.Errors);
        var routes = Assert.Single(result.Source!.Rows).Routes;
        Assert.Equal(2, routes.Count);
        Assert.Null(routes[0].CentralSource);
        Assert.Equal("TH67_25", routes[0].Lever);
        Assert.Equal("TH67_" + source, routes[1].CentralSource);
        Assert.Equal("TH67_" + target, routes[1].Name);
        Assert.Equal(1, routes[1].SourcePosition);
        Assert.Empty(routes[1].Lever);
        Assert.Empty(routes[1].OriginLayer);
        Assert.Null(routes[1].Destination);
    }

    /// <summary>操作元の欠落またはSVG不一致を総括対応で回避しない。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnresolvedSourcePreventsTarget(bool absent)
    {
        var result = Resolve(absent ? "" : "25LC", "21L", "CP", "14", missingOrigin: !absent);
        Assert.Empty(result.Source!.Rows[0].Routes);
        Assert.Contains(result.Source.Rows[0].Skipped, r => r.Route == "TH67_21L");
    }

    /// <summary>制御先の進路確保状態が未受信なら実行対象に含めない。</summary>
    [Fact]
    public void TargetMustBeReceived()
    {
        var result = Resolve("25LC", "21L", "CP", "14", missingTarget: true);
        Assert.Contains(result.Source!.Rows[0].Skipped, r => r.Route == "TH67_21L");
    }

    /// <summary>重複、別駅、多段の総括対応を読み込み時に拒否する。</summary>
    [Theory]
    [InlineData("TH67_A\tTH67_B\nTH67_A\tTH67_C")]
    [InlineData("TH67_A\tTH67_B\nTH67_C\tTH67_B")]
    [InlineData("TH67_A\tTH67_B\nTH67_B\tTH67_C")]
    [InlineData("TH67_A\tTH68_B")]
    public void InvalidPairsAreRejected(string rows) => Assert.Throws<InvalidDataException>(() => TrialCentralPairs.Parse("総括制御元\t総括制御先\n" + rows));

    /// <summary>総括対応を持たない既存の配布先や検証用定義を維持する。</summary>
    [Fact]
    public async Task MissingFileHasNoPairs() => Assert.Empty(await TrialCentralPairs.LoadAsync(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".tsv"), CancellationToken.None));

    /// <summary>25L操作設備と21L/22L進路状態だけを持つ受信データで照合する。</summary>
    private static TrialResolution Resolve(string source, string target, string button, string number, bool missingOrigin = false, bool missingTarget = false)
    {
        var values = new Dictionary<TrialField, string>
        {
            [new("Routes", "TH67_" + source, "LeverName")] = "TH67_25",
            [new("Routes", "TH67_" + source, "LeverState")] = "0",
            [new("Routes", "TH67_" + source, "DestinationButtonName")] = "TH67_" + button,
            [new("Routes", "TH67_" + source, "IsRouteSecured")] = "0",
            [new("PhysicalLevers", "TH67_25", "State")] = "1",
            [new("PhysicalButtons", "TH67_" + button, "IsRaised")] = "0"
        };
        if (!missingTarget) values[new("Routes", "TH67_" + target, "IsRouteSecured")] = "0";
        var catalog = new TrialCatalog(missingOrigin ? Array.Empty<TrialOrigin>() : new[] { new TrialOrigin("TH67_25", "TH67_25", 0, null) },
            new[] { new TrialDestination("TH67_" + button, "TH67_" + button) });
        return TrialTableResolver.Resolve(PastedTrialTable.Parse($"TH67\t{number}\t{(source == "" ? "" : "TH67_" + source)}\tTH67_{target}\t"), "TH67",
            new(1, 1, true, true, true, values), catalog, centralPairs: Pairs);
    }
}
