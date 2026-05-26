namespace StatisticsParser.Vsix.Updates
{
    public enum UpdateStatus
    {
        UpToDate,
        UpdateAvailable,
        CheckFailed,
        Disabled,
    }

    public sealed class UpdateCheckResult
    {
        public UpdateCheckResult(UpdateStatus status, UpdateInfo update)
        {
            Status = status;
            Update = update;
        }

        public UpdateStatus Status { get; }
        public UpdateInfo Update { get; }

        public static UpdateCheckResult UpToDate() => new UpdateCheckResult(UpdateStatus.UpToDate, null);
        public static UpdateCheckResult Available(UpdateInfo info) => new UpdateCheckResult(UpdateStatus.UpdateAvailable, info);
        public static UpdateCheckResult Failed() => new UpdateCheckResult(UpdateStatus.CheckFailed, null);
        public static UpdateCheckResult Disabled() => new UpdateCheckResult(UpdateStatus.Disabled, null);
    }
}
