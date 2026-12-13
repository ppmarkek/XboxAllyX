using System.Globalization;
using System.Text;

namespace AllyFlow.Metrics.Tests;

/// <summary>Small PresentMon CSV samples. Headers copied from PresentMon 1.9 README and v2.3 / v2.6.1 CsvOutput.cpp.</summary>
internal static class SampleCsv
{
    // PresentMon 1.9.x default header. Dropped=1 frames have msBetweenDisplayChange 0.
    public const string V1 =
        """
        Application,ProcessID,SwapChainAddress,Runtime,SyncInterval,PresentFlags,Dropped,TimeInSeconds,msInPresentAPI,msBetweenPresents,AllowsTearing,PresentMode,msUntilRenderComplete,msUntilDisplayed,msBetweenDisplayChange,WasBatched,DwmNotified
        steam.exe,99,0x0000020A1B2C3D40,DXGI,1,0,0,0.010000,0.10,16.6667,0,Composed: Flip,1.0,20.0,16.6667,0,1
        game.exe,1234,0x0000020A00000001,DXGI,0,512,0,0.016000,0.20,16.0000,1,Hardware: Independent Flip,2.0,5.0,16.0000,0,0
        game.exe,1234,0x0000020A00000001,DXGI,0,512,0,0.036000,0.20,20.0000,1,Hardware: Independent Flip,2.0,5.0,20.0000,0,0
        steam.exe,99,0x0000020A1B2C3D40,DXGI,1,0,0,0.026667,0.10,16.6667,0,Composed: Flip,1.0,20.0,16.6667,0,1
        game.exe,1234,0x0000020A00000001,DXGI,0,512,1,0.060000,0.20,24.0000,1,Hardware: Independent Flip,2.0,0.0,0.0000,0,0
        game.exe,1234,0x0000020A00000001,DXGI,0,512,0,0.080000,0.20,20.0000,1,Hardware: Independent Flip,2.0,5.0,44.0000,0,0
        """;

    // PresentMon 2.0–2.3 default header (FrameType present via --track_frame_type), with AFMF rows.
    public const string V2WithAfmf =
        """
        Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,FrameType,CPUStartTime,FrameTime,CPUBusy,CPUWait,GPULatency,GPUTime,GPUBusy,GPUWait,DisplayLatency,DisplayedTime,AnimationError,ClickToPhotonLatency,AllInputToPhotonLatency
        game.exe,1234,0x1,DXGI,0,512,1,Hardware: Independent Flip,Application,0.0000,20.0000,5.0,15.0,1.0,10.0,9.0,1.0,30.0,10.0000,0.0,NA,NA
        game.exe,1234,0x1,DXGI,0,512,1,Hardware: Independent Flip,AMD AFMF,0.0000,0.0000,0.0,0.0,0.0,0.0,0.0,0.0,40.0,10.0000,NA,NA,NA
        game.exe,1234,0x1,DXGI,0,512,1,Hardware: Independent Flip,Application,0.0200,20.0000,5.0,15.0,1.0,10.0,9.0,1.0,30.0,10.0000,0.0,NA,NA
        game.exe,1234,0x1,DXGI,0,512,1,Hardware: Independent Flip,AMD AFMF,0.0200,0.0000,0.0,0.0,0.0,0.0,0.0,0.0,40.0,10.0000,NA,NA,NA
        game.exe,1234,0x1,DXGI,0,512,1,Hardware: Independent Flip,Application,0.0400,20.0000,5.0,15.0,1.0,10.0,9.0,1.0,NA,NA,0.0,NA,NA
        """;

    // PresentMon 2.6.1 default header (no --track_frame_type), process filtered by --process_id.
    public const string V3Header =
        "Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode," +
        "TimeInSeconds,MsBetweenSimulationStart,MsBetweenPresents,MsBetweenDisplayChange,MsInPresentAPI,MsRenderPresentLatency," +
        "MsUntilDisplayed,CPUStartTimeInSeconds,MsBetweenAppStart,MsCPUBusy,MsCPUWait,MsGPULatency,MsGPUTime,MsGPUBusy,MsGPUWait," +
        "MsAnimationError,AnimationTime,MsFlipDelay,MsAllInputToPhotonLatency,MsClickToPhotonLatency";

    /// <summary>2.6.1 rows with the given frame times; every frame displayed for the same time.</summary>
    public static string V3(IEnumerable<double> frameTimes, string app = "game.exe", int pid = 1234, bool displayed = true)
    {
        var sb = new StringBuilder(V3Header).Append("\r\n");
        double t = 0;
        foreach (var ft in frameTimes)
        {
            t += ft / 1000;
            string disp = displayed ? ft.ToString("F4", CultureInfo.InvariantCulture) : "NA";
            string ms = ft.ToString("F14", CultureInfo.InvariantCulture);
            sb.Append(CultureInfo.InvariantCulture,
                $"{app},{pid},0x2A,DXGI,0,512,1,Hardware: Independent Flip,{t:F14},NA,{ms},{disp},0.1,2.0,{(displayed ? "5.0" : "NA")},{t:F4},{ft:F4},3.0,{ft - 3:F4},0.5,8.0,7.5,0.5,NA,NA,NA,NA,NA\r\n");
        }
        return sb.ToString();
    }

    // 2.6.1 with --no_track_display --no_track_gpu --no_track_input: no display columns at all.
    public const string V3NoDisplay =
        """
        Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,TimeInSeconds,MsBetweenSimulationStart,MsBetweenPresents,MsInPresentAPI,MsRenderPresentLatency,CPUStartTimeInSeconds,MsBetweenAppStart,MsCPUBusy,MsCPUWait
        game.exe,1234,0x2A,DXGI,0,512,0.0100,NA,10.0000,0.1,2.0,0.0100,10.0000,3.0,7.0
        game.exe,1234,0x2A,DXGI,0,512,0.0300,NA,20.0000,0.1,2.0,0.0300,20.0000,3.0,17.0
        """;
}
