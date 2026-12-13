using Windows.UI.ViewManagement;

namespace AllyFlow.App.Controls;

/// <summary>
/// One answer to "may the shell animate right now?". Honors the Windows "Animation effects" setting,
/// an in-app reduce-motion override, and a suspension flag the window sets while minimized or in the background.
/// </summary>
public static class MotionPolicy
{
    private static readonly UISettings s_ui = new();
    private static bool s_suspended;
    private static bool s_reduceMotion;

    /// <summary>Raised on the thread that changed a flag; listeners must not assume the UI thread.</summary>
    public static event EventHandler? Changed;

    /// <summary>True while the window is minimized, hidden, or not in the foreground. Set by MainWindow.</summary>
    public static bool IsSuspended
    {
        get => s_suspended;
        set { if (s_suspended != value) { s_suspended = value; Changed?.Invoke(null, EventArgs.Empty); } }
    }

    /// <summary>In-app "Уменьшить движение", in addition to the system setting.</summary>
    public static bool ReduceMotion
    {
        get => s_reduceMotion;
        set { if (s_reduceMotion != value) { s_reduceMotion = value; Changed?.Invoke(null, EventArgs.Empty); } }
    }

    public static bool AnimationsEnabled
    {
        get
        {
            if (s_suspended || s_reduceMotion) return false;
            try { return s_ui.AnimationsEnabled; }
            catch { return true; }
        }
    }
}
