using System.Text;
using Tatehama_Interlocking_Panel.PointTrials;
using Xunit;

public sealed class LocalTsvInputTests
{
    private const string Text = "駅コード\tNo\t進路名①\t進路名②\t進路名③\t制御される転てつ器\r\nTH999\t7\t\tなし\tTH999_1R\t21R\t\t22N\r\n\r\nTH999\t7\tTH999_1R\t\t\t";

    [Theory]
    [InlineData("utf8")]
    [InlineData("utf8-bom")]
    [InlineData("utf16-le")]
    [InlineData("utf16-be")]
    public async Task FileDecodingPreservesSourceRowsSlotsDuplicatesAndEmptyPoints(string name)
    {
        Encoding encoding = name switch {
            "utf8" => new UTF8Encoding(false), "utf8-bom" => new UTF8Encoding(true),
            "utf16-le" => new UnicodeEncoding(false, true), _ => new UnicodeEncoding(true, true) };
        await WithFile(encoding.GetPreamble().Concat(encoding.GetBytes(Text)).ToArray(), async path => {
            var input = new LocalTsvInput();
            await input.LoadAsync(path, CancellationToken.None);
            Assert.True(input.Table!.IsValid);
            Assert.Equal(Path.GetFileName(path), input.FileName);
            Assert.Equal(new[] { 2, 4 }, input.Table.Rows.Select(r => r.Row));
            Assert.Equal(new[] { "7", "7" }, input.Table.Rows.Select(r => r.Number));
            Assert.Equal(new string?[] { null, null, "TH999_1R" }, input.Table.Rows[0].RouteCells);
            Assert.Equal(new[] { 6, 8 }, input.Table.Rows[0].Points.Select(p => p.Column));
            Assert.Empty(input.Table.Rows[1].Points);
        });
    }

    [Fact]
    public async Task CancelledPickerAndCancelledReadClearPreviousDefinition()
    {
        await WithFile(Encoding.UTF8.GetBytes(Text), async path => {
            var input = new LocalTsvInput();
            await input.LoadAsync(path, CancellationToken.None);
            await input.LoadAsync(null, CancellationToken.None);
            Assert.Null(input.Table); Assert.Null(input.FileName);
            await input.LoadAsync(path, CancellationToken.None);
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => input.LoadAsync(path, cancelled.Token));
            Assert.Null(input.Table); Assert.Null(input.FileName);
        });
    }

    [Theory]
    [InlineData("invalid-utf8")]
    [InlineData("truncated-utf16")]
    [InlineData("utf32")]
    [InlineData("oversized")]
    public async Task InvalidReplacementClearsPreviousDefinition(string kind)
    {
        byte[] bytes = kind switch {
            "invalid-utf8" => new byte[] { 0xff, 0x21 },
            "truncated-utf16" => new byte[] { 0xff, 0xfe, 0x01 },
            "utf32" => new byte[] { 0xff, 0xfe, 0, 0 },
            _ => new byte[LocalTsvInput.MaxBytes + 1] };
        await WithFile(Encoding.UTF8.GetBytes(Text), async path => {
            var input = new LocalTsvInput();
            await input.LoadAsync(path, CancellationToken.None);
            await File.WriteAllBytesAsync(path, bytes);
            await Assert.ThrowsAsync<InvalidDataException>(() => input.LoadAsync(path, CancellationToken.None));
            Assert.Null(input.Table); Assert.Null(input.FileName);
        });
    }

    [Fact]
    public async Task MissingAndMalformedFilesCannotKeepValidatedRows()
    {
        await WithFile(Encoding.UTF8.GetBytes(Text), async path => {
            var input = new LocalTsvInput();
            await input.LoadAsync(path, CancellationToken.None);
            await Assert.ThrowsAsync<FileNotFoundException>(() => input.LoadAsync(path + ".missing", CancellationToken.None));
            Assert.Null(input.Table);
            await File.WriteAllTextAsync(path, Text + "\r\nTH999\t8\tTH998_1R\t\t\t");
            await input.LoadAsync(path, CancellationToken.None);
            Assert.False(input.Table!.IsValid);
            Assert.Contains(input.Table.Errors, e => e.Row == 5 && e.Column == 3);
            Assert.Equal(3, input.Table.Rows.Count);
        });
    }

    private static async Task WithFile(byte[] bytes, Func<string, Task> test)
    {
        string path = Path.Combine(Path.GetTempPath(), "point-trial-test-" + Guid.NewGuid().ToString("N") + ".tsv");
        try { await File.WriteAllBytesAsync(path, bytes); await test(path); }
        finally { File.Delete(path); }
    }
}
