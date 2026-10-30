using System;
using System.Diagnostics;

namespace NUCFix.Installer
{
    internal static class EventLogCheck
    {
        public static bool Check(DateTime sinceLocal, out string error)
        {
            error = "";
            int vendorCrashes = 0;
            int nucfixEvents = 0;

            try
            {
                using (EventLog log = new EventLog("Application"))
                {
                    for (int i = log.Entries.Count - 1; i >= 0; i--)
                    {
                        EventLogEntry entry = log.Entries[i];
                        if (entry.TimeGenerated < sinceLocal) break;
                        if (!string.Equals(entry.Source, ".NET Runtime", StringComparison.OrdinalIgnoreCase)) continue;

                        string message = entry.Message ?? "";
                        if (entry.InstanceId == 1026 &&
                            message.IndexOf("UniwillService", StringComparison.OrdinalIgnoreCase) >= 0)
                            vendorCrashes++;
                        if (message.IndexOf("NUCFix", StringComparison.OrdinalIgnoreCase) >= 0)
                            nucfixEvents++;
                    }
                }
            }
            catch (Exception ex)
            {
                error = "event log unreadable: " + ex.GetType().Name;
                return false;
            }

            if (vendorCrashes > 0)
            {
                error = ".NET Runtime 1026 events for UniwillService: " + vendorCrashes;
                return false;
            }
            if (nucfixEvents > 0)
            {
                error = ".NET Runtime events mentioning NUCFix: " + nucfixEvents;
                return false;
            }
            return true;
        }
    }
}
