namespace ThreadPilot.Services
{
    public enum ProcessPriorityWriteSource
    {
        UnknownInternal,
        PersistentRuleInitialApply,
        PersistentRuleRetry,
        ProcessProfileLoad,
        ManualUiAction,
        CleanupOrRestore,
    }
}
