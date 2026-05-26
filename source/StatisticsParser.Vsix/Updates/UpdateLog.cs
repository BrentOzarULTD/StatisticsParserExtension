using System;
using System.Globalization;
using System.Threading;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace StatisticsParser.Vsix.Updates
{
    // Thin wrapper over IVsActivityLog so the update-check flow can record what happened
    // without inventing a parallel log file. The activity log lives under
    // %AppData%\Microsoft\SSMS\<hive>\ActivityLog.xml; users surface it by launching SSMS
    // with `/log` or by opening the XML directly.
    //
    // Every public method swallows exceptions: the update check is best-effort and must
    // never disrupt SSMS (same invariant as UpdateStateStore's silent catches).
    internal static class UpdateLog
    {
        private const string Source = "StatisticsParser.UpdateCheck";

        // __ACTIVITYLOG_ENTRYTYPE values — stable COM constants, copied here so the helper
        // doesn't depend on the specific Microsoft.VisualStudio.Shell.Interop version that
        // exposes the enum (it has moved between assemblies across SDK releases).
        private const uint AleInformation = 1;
        private const uint AleWarning = 2;
        private const uint AleError = 3;

        // IVsActivityLog.LogEntry is documented as free-threaded. The service is resolved
        // through Package.GetGlobalService which is also free-threaded once the shell has
        // initialized. The first call may return null if the shell isn't ready yet; in that
        // case we retry on the next call.
        private static IVsActivityLog _cached;

        private static IVsActivityLog GetLog()
        {
            var existing = _cached;
            if (existing != null) return existing;

            try
            {
                var log = Package.GetGlobalService(typeof(SVsActivityLog)) as IVsActivityLog;
                if (log != null) Interlocked.CompareExchange(ref _cached, log, null);
                return _cached;
            }
            catch
            {
                return null;
            }
        }

        public static void Info(string format, params object[] args)
        {
            Write(AleInformation, Format(format, args));
        }

        public static void Warn(string format, params object[] args)
        {
            Write(AleWarning, Format(format, args));
        }

        public static void Error(string format, params object[] args)
        {
            Write(AleError, Format(format, args));
        }

        public static void ErrorEx(Exception ex, string contextFormat, params object[] args)
        {
            string context = Format(contextFormat, args);
            string message = ex == null
                ? context
                : context + " — " + ex.GetType().Name + ": " + ex.Message;
            Write(AleError, message);
        }

        private static string Format(string format, object[] args)
        {
            if (string.IsNullOrEmpty(format)) return string.Empty;
            if (args == null || args.Length == 0) return format;
            try
            {
                return string.Format(CultureInfo.InvariantCulture, format, args);
            }
            catch (FormatException)
            {
                return format;
            }
        }

        private static void Write(uint entryType, string message)
        {
            try
            {
                var log = GetLog();
                if (log == null) return;
                log.LogEntry(entryType, Source, message ?? string.Empty);
            }
            catch
            {
                // Logging must never throw. Swallow and continue.
            }
        }
    }
}
