namespace AllyFlow.Metrics.Frames;

public sealed record AfmfProbe(int Total, int Generated, bool HasLabels)
{
    public static AfmfProbe Read(FrameCapture capture, int pid)
    {
        var frames = new ProcessFilter { ProcessId = pid }.Apply(capture.Frames);
        return new(frames.Count, frames.Count(f => f.IsAfmf), capture.HasFrameTypeColumn);
    }
}
