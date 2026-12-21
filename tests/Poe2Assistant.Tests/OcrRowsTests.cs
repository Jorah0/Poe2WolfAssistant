using Poe2Assistant.Core.Ocr;

namespace Poe2Assistant.Tests;

public class OcrRowsTests
{
    [Fact]
    public void Joins_words_on_the_same_row_left_to_right_and_rows_top_to_bottom()
    {
        var words = new (string, double, double, double)[]
        {
            ("1,480", 900, 101, 20), ("Life", 40, 100, 20),
            ("Resistance", 120, 152, 22), ("Fire", 40, 150, 20), ("75%", 900, 149, 20),
        };
        Assert.Equal("Life 1,480\nFire Resistance 75%", OcrRows.Join(words));
    }

    [Fact]
    public void Empty_input_gives_empty_text() => Assert.Equal("", OcrRows.Join([]));
}
