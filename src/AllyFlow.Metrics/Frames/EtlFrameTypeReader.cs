using System.Runtime.InteropServices;

namespace AllyFlow.Metrics.Frames;

/// <summary>
/// Reads the frame-type reports of an .etl file with the Windows ETW consumer API (OpenTrace/ProcessTrace in file mode).
/// Reading a file needs no administrator rights; recording one does (see <see cref="FrameTypeTrace"/>). x64 only.
/// </summary>
public static class EtlFrameTypeReader
{
    private const uint ProcessTraceModeEventRecord = 0x10000000;
    private const ulong InvalidProcessTraceHandle = ulong.MaxValue;
    private const uint ErrorCancelled = 1223;

    // EVENT_RECORD (x64): EVENT_HEADER at 0 { ProcessId @12, ProviderId @24, EventDescriptor.Id @40, .Version @42 },
    // UserDataLength @86, UserData @96.
    private const int ProcessIdOffset = 12, ProviderIdOffset = 24, IdOffset = 40, VersionOffset = 42;
    private const int UserDataLengthOffset = 86, UserDataOffset = 96;

    /// <summary>EVENT_TRACE_LOGFILEW on x64 (448 bytes); only the fields a file consumer sets are named.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 448)]
    private struct EventTraceLogfile
    {
        [FieldOffset(0)] public IntPtr LogFileName;
        [FieldOffset(8)] public IntPtr LoggerName;
        [FieldOffset(28)] public uint ProcessTraceMode;
        [FieldOffset(424)] public IntPtr EventRecordCallback;
        [FieldOffset(440)] public IntPtr Context;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void EventRecordCallback(IntPtr eventRecord);

    [DllImport("advapi32.dll", EntryPoint = "OpenTraceW", SetLastError = true)]
    private static extern ulong OpenTrace(ref EventTraceLogfile logfile);

    [DllImport("advapi32.dll")]
    private static extern uint ProcessTrace(ulong[] handleArray, uint handleCount, IntPtr startTime, IntPtr endTime);

    [DllImport("advapi32.dll")]
    private static extern uint CloseTrace(ulong traceHandle);

    /// <summary>Counts the frame-type reports in <paramref name="etlPath"/>. Null when the file cannot be read.</summary>
    /// <param name="error">Why the file was not read; null on success.</param>
    public static DriverFrameReport? Read(string etlPath, int? gameProcessId, out string? error)
    {
        error = null;
        if (!OperatingSystem.IsWindows() || IntPtr.Size != 8) { error = "нужна 64-битная Windows"; return null; }
        if (!File.Exists(etlPath)) { error = "файл записи не найден"; return null; }

        var counter = new DriverFrameCounter(gameProcessId);
        var data = new byte[64];
        var guid = new byte[16];
        EventRecordCallback callback = record =>
        {
            // Exceptions must not cross into native code.
            try
            {
                Marshal.Copy(record + ProviderIdOffset, guid, 0, 16);
                var provider = new Guid(guid);
                int length = 0;
                if (provider == FrameTypeEvents.ProviderId)
                {
                    length = Math.Min((ushort)Marshal.ReadInt16(record, UserDataLengthOffset), data.Length);
                    IntPtr userData = Marshal.ReadIntPtr(record, UserDataOffset);
                    if (length > 0 && userData != IntPtr.Zero) Marshal.Copy(userData, data, 0, length);
                    else length = 0;
                }
                counter.Add(provider, (ushort)Marshal.ReadInt16(record, IdOffset), Marshal.ReadByte(record, VersionOffset),
                    Marshal.ReadInt32(record, ProcessIdOffset), new ReadOnlySpan<byte>(data, 0, length));
            }
            catch
            {
                // a malformed record: skip it
            }
        };

        IntPtr name = Marshal.StringToHGlobalUni(etlPath);
        try
        {
            var logfile = new EventTraceLogfile
            {
                LogFileName = name,
                ProcessTraceMode = ProcessTraceModeEventRecord,
                EventRecordCallback = Marshal.GetFunctionPointerForDelegate(callback),
            };
            ulong handle = OpenTrace(ref logfile);
            if (handle == InvalidProcessTraceHandle)
            {
                error = $"OpenTrace: ошибка {Marshal.GetLastPInvokeError()}";
                return null;
            }
            try
            {
                uint rc = ProcessTrace([handle], 1, IntPtr.Zero, IntPtr.Zero);
                if (rc != 0 && rc != ErrorCancelled)
                {
                    error = $"ProcessTrace: ошибка {rc}";
                    return null;
                }
            }
            finally
            {
                CloseTrace(handle);
            }
            return counter.ToReport();
        }
        finally
        {
            Marshal.FreeHGlobal(name);
            GC.KeepAlive(callback);
        }
    }
}
