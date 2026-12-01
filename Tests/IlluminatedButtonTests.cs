using System.Text.Json;
using Tatehama_Interlocking_Panel.Communication;
using Xunit;

public class IlluminatedButtonTests
{
    private static JsonElement Json(string value) => JsonSerializer.Deserialize<JsonElement>(value);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void SplitLampsSurvivePressAndReleaseResponses(bool upper, bool lower)
    {
        var store = new ReceiveState();
        store.AcceptData(Json("""{"PhysicalButtons":[{"Name":"legacy","IsRaised":0}],"Lamps":{"existing":true},"IlluminatedButtons":[{"Name":"other","Kind":0,"IsPressed":false,"IsLit":true}]}"""));
        foreach (var pressed in new[] { true, false })
        {
            var operation = PanelOperation.IlluminatedButton("split", pressed);
            Assert.Equal("SetIlluminatedButtonState", operation.Method);
            Assert.Equal("IlluminatedButtons", operation.Collection);
            Assert.Equal(2, operation.Payload.EnumerateObject().Count());
            Assert.Equal(pressed, operation.Payload.GetProperty("IsPressed").GetBoolean());
            store.AcceptOperationResponse(operation, JsonSerializer.SerializeToElement(new
            { Name = "split", Kind = 1, IsPressed = pressed, UpperIsLit = upper, LowerIsLit = lower }));
            Assert.True(IlluminatedButtonState.TryRead(store.Snapshot, "split", out var result));
            Assert.Equal(pressed, result!.IsPressed);
            Assert.Equal(upper, result.UpperIsLit);
            Assert.Equal(lower, result.LowerIsLit);
            Assert.Null(result.IsLit);
            Assert.True(IlluminatedButtonState.TryRead(store.Snapshot, "other", out _));
            Assert.Single(store.Snapshot.Data.GetProperty("PhysicalButtons").EnumerateArray());
            Assert.True(store.Snapshot.Data.GetProperty("Lamps").GetProperty("existing").GetBoolean());
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void SingleLampIsIndependentOfPress(bool pressed, bool lit)
    {
        var store = new ReceiveState();
        store.AcceptData(JsonSerializer.SerializeToElement(new { illuminatedButtons = new[] { new { name = "single", kind = 0, isPressed = pressed, isLit = lit } } }));
        Assert.True(IlluminatedButtonState.TryRead(store.Snapshot, "single", out var result));
        Assert.Equal(pressed, result!.IsPressed);
        Assert.Equal(lit, result.IsLit);
        Assert.Null(result.UpperIsLit);
        Assert.Null(result.LowerIsLit);
    }

    [Fact]
    public void PartialUpdatesReplacementAndClearFollowExistingStoreRules()
    {
        var store = new ReceiveState();
        store.AcceptData(Json("""{"IlluminatedButtons":[{"Name":"single","Kind":0,"IsPressed":false,"IsLit":true}]}"""));
        var old = store.Snapshot;
        store.AcceptData(Json("""{"Lamps":{},"IlluminatedButtons":null}"""));
        Assert.True(IlluminatedButtonState.TryRead(store.Snapshot, "single", out _));
        store.AcceptOperationResponse(PanelOperation.IlluminatedButton("single", true), Json("""{"Name":"wrong","Kind":0,"IsPressed":true,"IsLit":false}"""));
        Assert.True(IlluminatedButtonState.TryRead(store.Snapshot, "single", out var result));
        Assert.False(result!.IsPressed);
        store.AcceptData(Json("""{"IlluminatedButtons":[]}"""));
        Assert.False(IlluminatedButtonState.TryRead(store.Snapshot, "single", out _));
        Assert.True(IlluminatedButtonState.TryRead(old, "single", out _));
        store.Clear();
        Assert.False(IlluminatedButtonState.TryRead(store.Snapshot, "single", out _));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"Name\":\"test\",\"Kind\":0,\"IsLit\":true}")]
    [InlineData("{\"Name\":\"test\",\"Kind\":\"bad\",\"IsPressed\":true}")]
    [InlineData("{\"Name\":\"test\",\"Kind\":2,\"IsPressed\":true}")]
    [InlineData("{\"Name\":\"test\",\"Kind\":1,\"IsPressed\":true,\"UpperIsLit\":true}")]
    [InlineData("{\"Name\":\"test\",\"Kind\":0,\"IsPressed\":true,\"IsLit\":true,\"LowerIsLit\":false}")]
    public void MissingOrMalformedStateIsUnavailable(string item)
    {
        var store = new ReceiveState();
        store.AcceptData(Json("{\"IlluminatedButtons\":[" + item + "]}"));
        Assert.False(IlluminatedButtonState.TryRead(store.Snapshot, "test", out _));
    }

    [Fact]
    public void LegacyButtonOperationAndResponseStayCompatible()
    {
        var press = PanelOperation.Button("legacy", true);
        var release = PanelOperation.Button("legacy", false);
        Assert.Equal("SetDestinationButtonState", press.Method);
        Assert.Equal("PhysicalButtons", press.Collection);
        Assert.Equal(1, press.Payload.GetProperty("IsRaised").GetInt32());
        Assert.Equal(0, release.Payload.GetProperty("IsRaised").GetInt32());
        Assert.True(press.Payload.TryGetProperty("OperatedAt", out _));
        Assert.False(press.Payload.TryGetProperty("IsPressed", out _));
        var store = new ReceiveState();
        store.AcceptOperationResponse(press, press.Payload);
        Assert.Equal(1, store.Snapshot.Data.GetProperty("PhysicalButtons")[0].GetProperty("IsRaised").GetInt32());
        Assert.False(IlluminatedButtonState.TryRead(store.Snapshot, "legacy", out _));
    }
}
