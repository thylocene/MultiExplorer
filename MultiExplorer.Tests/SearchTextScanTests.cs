namespace MultiExplorer.Tests;

public sealed class SearchTextScanTests
{
    [Fact]
    public void BinaryDetection_PreservesEveryControlCharacterAndTheOriginalThreshold()
    {
        for (char value = '\0'; value < ' '; value++)
        {
            foreach (int length in new[] { 1, 99, 199, 200, 299, 300, 32768 })
            {
                char[] text = Enumerable.Repeat('x', length).ToArray();
                int threshold = Math.Max(2, length / 100);
                for (int index = 0; index < Math.Min(length, threshold + 2); index++)
                {
                    text[length - index - 1] = value;
                    Assert.Equal(ReferenceIsBinary(text), FileSearchService.IsBinary(text));
                }
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(127)]
    [InlineData(128)]
    [InlineData(4096)]
    [InlineData(32768)]
    public void BinaryDetection_MatchesScalarReferenceForMixedUnicodeAndBufferEdges(int length)
    {
        var random = new Random(9037 + length);
        char[] alphabet = "ordinary text\r\n\t\f\b Caf\u00e9 \u6771\u4eac \ud83d\ude00 \u2028\uffff\u0100".ToCharArray();
        for (int trial = 0; trial < 40; trial++)
        {
            char[] text = Enumerable.Range(0, length).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray();
            if (text.Length > 0 && trial % 2 == 1)
            {
                int count = random.Next(Math.Max(3, length / 80));
                for (int index = 0; index < count; index++) text[random.Next(length)] = (char)random.Next(32);
            }
            Assert.Equal(ReferenceIsBinary(text), FileSearchService.IsBinary(text));
        }
    }

    private static bool ReferenceIsBinary(ReadOnlySpan<char> text)
    {
        int controls = 0;
        foreach (char value in text)
        {
            if (value == '\0') return true;
            if (value < ' ' && value is not ('\r' or '\n' or '\t' or '\f' or '\b')) controls++;
        }
        return controls > Math.Max(2, text.Length / 100);
    }
}
