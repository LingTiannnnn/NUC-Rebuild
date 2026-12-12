using System.Threading;

// Wake signal for the resident console. The UI creates this event only while it is parked in
// the background with no window; a second launch or the tray opens it and sets it instead of
// starting another console. Shared source, compiled into both the UI and the tray.
internal static class UiWake
{
    public const string EventName = "Local\\NUCFix.Ui.Wake";

    // Returns false when nobody is resident, so the caller keeps its normal path.
    public static bool TrySignal()
    {
        try
        {
            EventWaitHandle handle;
            if (!EventWaitHandle.TryOpenExisting(EventName, out handle)) return false;
            using (handle) handle.Set();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static EventWaitHandle Create()
    {
        return new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
    }
}
