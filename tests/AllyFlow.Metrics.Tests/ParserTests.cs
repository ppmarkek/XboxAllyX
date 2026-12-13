using AllyFlow.Metrics.Frames;

namespace AllyFlow.Metrics.Tests;

public class ParserTests
{
    [Fact]
    public void V1_columns_and_dropped_frames()
    {
        var cap = PresentMonCsvParser.Parse(SampleCsv.V1);

        Assert.Equal(PresentMonCsvFormat.V1, cap.Format);
        Assert.True(cap.HasDisplayColumn);
        Assert.False(cap.HasFrameTypeColumn);
        Assert.Equal(6, cap.Frames.Count);

        var game = cap.Frames.Where(f => f.ProcessId == 1234).ToList();
        Assert.Equal([16.0, 20.0, 24.0, 20.0], game.Select(f => f.FrameTimeMs!.Value));
        var dropped = game[2];
        Assert.False(dropped.Displayed);
        Assert.Null(dropped.DisplayMs);
        Assert.Equal(44.0, game[3].DisplayMs);
        Assert.Equal(0.036, game[1].TimeSeconds!.Value, 6);
        Assert.Null(game[0].FrameType);
        Assert.False(game[0].IsGenerated);
    }

    [Fact]
    public void V2_columns_with_frame_type()
    {
        var cap = PresentMonCsvParser.Parse(SampleCsv.V2WithAfmf);

        Assert.Equal(PresentMonCsvFormat.V2, cap.Format);
        Assert.True(cap.HasDisplayColumn);
        Assert.True(cap.HasFrameTypeColumn);
        Assert.Equal(5, cap.Frames.Count);
        Assert.Equal(2, cap.Frames.Count(f => f.IsGenerated));
        Assert.Equal("AMD AFMF", cap.Frames[1].FrameType);
        Assert.Equal(20.0, cap.Frames[0].FrameTimeMs);
        Assert.Equal(10.0, cap.Frames[0].DisplayMs);
        // DisplayedTime = NA -> not displayed
        Assert.False(cap.Frames[4].Displayed);
        Assert.Null(cap.Frames[4].DisplayMs);
        // CPUStartTime has ambiguous units across 2.x versions and is not used as a timestamp.
        Assert.Null(cap.Frames[0].TimeSeconds);
    }

    [Fact]
    public void V3_columns_from_2_6_1()
    {
        var cap = PresentMonCsvParser.Parse(SampleCsv.V3([10, 20, 30]));

        Assert.Equal(PresentMonCsvFormat.V3, cap.Format);
        Assert.True(cap.HasDisplayColumn);
        Assert.False(cap.HasFrameTypeColumn);
        Assert.Equal([10.0, 20.0, 30.0], cap.Frames.Select(f => f.FrameTimeMs!.Value));
        Assert.All(cap.Frames, f => Assert.True(f.Displayed));
        Assert.Equal(0.06, cap.Frames[2].TimeSeconds!.Value, 9);
        Assert.Equal("0x2A", cap.Frames[0].SwapChain);
    }

    [Fact]
    public void Missing_display_columns_give_null_display_values()
    {
        var cap = PresentMonCsvParser.Parse(SampleCsv.V3NoDisplay);

        Assert.False(cap.HasDisplayColumn);
        Assert.All(cap.Frames, f => { Assert.Null(f.Displayed); Assert.Null(f.DisplayMs); Assert.Null(f.FrameType); });
        Assert.Equal([10.0, 20.0], cap.Frames.Select(f => f.FrameTimeMs!.Value));
    }

    [Fact]
    public void Tolerates_bom_blank_lines_truncated_rows_and_NA()
    {
        var csv = "\uFEFF" + SampleCsv.V3([10, 20]) + "\r\n\r\ngame.exe,1234,0x2A,DXGI"; // truncated tail
        var cap = PresentMonCsvParser.Parse(csv);
        Assert.Equal(2, cap.Frames.Count);
        Assert.Equal(PresentMonCsvFormat.V3, cap.Format);
    }

    [Fact]
    public void Empty_input_is_empty_capture()
    {
        Assert.Empty(PresentMonCsvParser.Parse("").Frames);
    }

    [Fact]
    public void Non_presentmon_csv_throws()
    {
        Assert.Throws<FormatException>(() => PresentMonCsvParser.Parse("a,b,c\r\n1,2,3\r\n"));
    }

    [Fact]
    public void Quoted_fields_are_split_correctly()
    {
        Assert.Equal(["a,b", "c\"d", ""], PresentMonCsvParser.SplitLine("\"a,b\",\"c\"\"d\","));
    }
}
