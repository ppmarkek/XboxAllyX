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

    /// <summary>
    /// Real PresentMon 2.6.1 output with our flags (--track_frame_type --process_id), produced offline from the PresentMon
    /// gold trace Tests/Gold/test_case_2.etl (MIT, GameTechDev/PresentMon v2.6.1) for PID 5348. The trace has no
    /// frame-type events, so every row reads "Application": the same picture as a driver that does not report AFMF frames.
    /// Note the default time column is TimeInMs, not TimeInSeconds.
    /// </summary>
    public const string RealV3TrackFrameType =
        """
        Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,FrameType,TimeInMs,MsBetweenSimulationStart,MsBetweenPresents,MsBetweenDisplayChange,MsInPresentAPI,MsRenderPresentLatency,MsUntilDisplayed,CPUStartTimeInMs,MsBetweenAppStart,MsCPUBusy,MsCPUWait,MsGPULatency,MsGPUTime,MsGPUBusy,MsGPUWait,MsAnimationError,AnimationTime,MsFlipDelay,MsAllInputToPhotonLatency,MsClickToPhotonLatency
        Presenter.exe,5348,0x28F99FCFD50,DXGI,0,0,0,Composed: Flip,Application,1140.4065,NA,15.60610000000000,16.65630000000000,1.33410000000000,0.28650000000000,115.1763,1127.5351,14.2055,12.8714,1.3341,0.7979,12.3600,0.6429,11.7171,NA,1127.5351,NA,NA,NA
        Presenter.exe,5348,0x28F99FCFD50,DXGI,0,0,0,Composed: Flip,Application,1156.0821,NA,15.67560000000000,16.67030000000000,0.21760000000000,75.92380000000000,116.1710,1141.7406,14.5591,14.3415,0.2176,0.1619,90.1034,0.6611,89.4423,-2.4648,1141.7406,NA,NA,NA
        Presenter.exe,5348,0x28F99FCFD50,DXGI,0,0,0,Hardware: Independent Flip,Application,1249.8184,NA,93.73630000000000,16.69620000000000,0.15920000000000,6.31560000000000,39.1309,1156.2997,93.6779,93.5187,0.1592,99.3280,0.5063,0.5063,0.0000,-2.1371,1156.2997,NA,NA,NA
        Presenter.exe,5348,0x28F99FCFD50,DXGI,0,0,0,Hardware: Independent Flip,Application,1265.4662,NA,15.64780000000000,16.67710000000000,0.14070000000000,7.37390000000000,40.1602,1249.9776,15.6293,15.4886,0.1407,22.3156,0.5469,0.5469,0.0000,77.0008,1249.9776,NA,NA,NA
        Presenter.exe,5348,0x28F99FCFD50,DXGI,0,0,0,Hardware: Independent Flip,Application,1281.0571,NA,15.59090000000000,16.73690000000000,0.10480000000000,8.47930000000000,41.3062,1265.6069,15.5550,15.4502,0.1048,23.4320,0.4975,0.4975,0.0000,-1.1076,1265.6069,NA,NA,NA
        Presenter.exe,5348,0x28F99FCFD50,DXGI,0,0,0,Hardware: Independent Flip,Application,1296.6873,NA,15.63020000000000,16.67670000000000,0.17240000000000,9.51070000000000,42.3527,1281.1619,15.6978,15.5254,0.1724,24.5327,0.5034,0.5034,0.0000,-1.1217,1281.1619,NA,NA,NA
        Presenter.exe,5348,0x28F99FCFD50,DXGI,0,0,0,Hardware: Independent Flip,Application,1327.9259,NA,31.23860000000000,16.76280000000000,0.12480000000000,0.41630000000000,27.8769,1296.8597,31.1910,31.0662,0.1248,25.6052,5.8773,0.7893,5.0880,-1.0650,1296.8597,NA,NA,NA
        Presenter.exe,5348,0x28F99FCFD50,DXGI,0,0,0,Hardware: Independent Flip,Application,1343.5443,NA,15.61840000000000,16.69940000000000,0.11930000000000,0.31420000000000,28.9579,1328.0507,15.6129,15.4936,0.1193,11.0417,4.7661,0.7249,4.0412,14.4916,1328.0507,NA,NA,NA
        Presenter.exe,5348,0x28F99FCFD50,DXGI,0,0,0,Hardware: Independent Flip,Application,1359.2184,NA,15.67410000000000,16.68240000000000,0.25300000000000,0.48600000000000,29.9662,1343.6636,15.8078,15.5548,0.2530,12.2542,3.7866,0.8839,2.9027,-1.0695,1343.6636,NA,NA,NA
        Presenter.exe,5348,0x28F99FCFD50,DXGI,0,0,0,Hardware: Independent Flip,Application,1374.8739,NA,15.65550000000000,16.68020000000000,0.24080000000000,0.50220000000000,30.9909,1359.4714,15.6433,15.4025,0.2408,13.1256,2.7791,0.8395,1.9396,-0.8724,1359.4714,NA,NA,NA
        Presenter.exe,5348,0x28F99FCFD50,DXGI,0,0,0,Hardware: Independent Flip,Application,1390.4688,NA,15.59490000000000,16.61160000000000,0.22670000000000,0.40420000000000,32.0076,1375.1147,15.5808,15.3541,0.2267,14.1875,1.5708,0.7974,0.7734,-0.9683,1375.1147,NA,NA,NA
        Presenter.exe,5348,0x28F99FCFD50,DXGI,0,0,0,Hardware: Independent Flip,Application,1405.9869,NA,15.51810000000000,16.67090000000000,0.32280000000000,0.56820000000000,33.1604,1390.6955,15.6142,15.2914,0.3228,15.3041,0.5555,0.5555,0.0000,-1.0901,1390.6955,NA,NA,NA
        Presenter.exe,5348,0x28F99FCFD50,DXGI,0,0,0,Hardware: Independent Flip,Application,1421.7931,NA,15.80620000000000,16.68260000000000,0.24940000000000,1.34340000000000,34.0368,1406.3097,15.7328,15.4834,0.2494,16.2762,0.5506,0.5506,0.0000,-1.0684,1406.3097,NA,NA,NA
        Presenter.exe,5348,0x28F99FCFD50,DXGI,0,0,0,Hardware: Independent Flip,Application,1437.4005,NA,15.60740000000000,16.67440000000000,0.26740000000000,2.40270000000000,35.1038,1422.0425,15.6254,15.3580,0.2674,17.2159,0.5448,0.5448,0.0000,-0.9416,1422.0425,NA,NA,NA
        Presenter.exe,5348,0x28F99FCFD50,DXGI,0,0,0,Hardware: Independent Flip,Application,1453.0283,NA,15.62780000000000,16.68140000000000,0.23340000000000,3.37720000000000,36.1574,1437.6679,15.5938,15.3604,0.2334,18.2766,0.4610,0.4610,0.0000,-1.0560,1437.6679,NA,NA,NA
        Presenter.exe,5348,0x28F99FCFD50,DXGI,0,0,0,Hardware: Independent Flip,Application,1468.6634,NA,15.63510000000000,16.67740000000000,0.24790000000000,4.42240000000000,37.1997,1453.2617,15.6496,15.4017,0.2479,19.3682,0.4559,0.4559,0.0000,-1.0836,1453.2617,NA,NA,NA
        Presenter.exe,5348,0x28F99FCFD50,DXGI,0,0,0,Hardware: Independent Flip,Application,1484.2819,NA,15.61850000000000,16.68210000000000,0.22510000000000,5.49530000000000,38.2633,1468.9113,15.5957,15.3706,0.2251,20.4079,0.4580,0.4580,0.0000,-1.0325,1468.9113,NA,NA,NA
        Presenter.exe,5348,0x28F99FCFD50,DXGI,0,0,0,Hardware: Independent Flip,Application,1499.9005,NA,15.61860000000000,16.64510000000000,0.22680000000000,6.53600000000000,39.2898,1484.5070,15.6203,15.3935,0.2268,21.4743,0.4552,0.4552,0.0000,-1.0494,1484.5070,NA,NA,NA
        """;
}
