namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Models;

    public class ProcessMonitorManagerService : IProcessMonitorManagerService
    {
        private readonly IProcessMonitorService processMonitorService;
        private readonly INotificationService notificationService;
        private readonly IApplicationSettingsService settingsService;
        private readonly IProcessService processService;
        private readonly ICoreMaskService coreMaskService;
        private readonly IPersistentRuleAutoApplyService persistentRuleAutoApplyService;
        private readonly ILogger<ProcessMonitorManagerService> logger;
        private readonly IEnhancedLoggingService enhancedLogger;
        private readonly object lockObject = new();

        private readonly ConcurrentDictionary<int, byte> ruleAppliedProcesses = new();
        private readonly SemaphoreSlim stateMutationSemaphore = new(1, 1);

        private bool isRunning;
        private string status = "Stopped";
        private bool disposed;

        public event EventHandler<ServiceStatusEventArgs>? ServiceStatusChanged;

        public bool IsRunning => this.isRunning;

        public string Status => this.status;

        public ProcessMonitorManagerService(
            IProcessMonitorService processMonitorService,
            INotificationService notificationService,
            IApplicationSettingsService settingsService,
            IProcessService processService,
            ICoreMaskService coreMaskService,
            IPersistentRuleAutoApplyService persistentRuleAutoApplyService,
            ILogger<ProcessMonitorManagerService> logger,
            IEnhancedLoggingService enhancedLogger)
        {
            this.processMonitorService = processMonitorService ?? throw new ArgumentNullException(nameof(processMonitorService));
            this.notificationService = notificationService ?? throw new ArgumentNullException(nameof(notificationService));
            this.settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
            this.processService = processService ?? throw new ArgumentNullException(nameof(processService));
            this.coreMaskService = coreMaskService ?? throw new ArgumentNullException(nameof(coreMaskService));
            this.persistentRuleAutoApplyService = persistentRuleAutoApplyService ?? throw new ArgumentNullException(nameof(persistentRuleAutoApplyService));
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
            this.enhancedLogger = enhancedLogger ?? throw new ArgumentNullException(nameof(enhancedLogger));

            this.processMonitorService.ProcessStarted += this.OnProcessStarted;
            this.processMonitorService.ProcessStopped += this.OnProcessStopped;
            this.processMonitorService.MonitoringStatusChanged += this.OnMonitoringStatusChanged;
        }

        public async Task StartAsync()
        {
            if (this.disposed)
            {
                throw new ObjectDisposedException(nameof(ProcessMonitorManagerService));
            }

            await this.stateMutationSemaphore.WaitAsync();
            try
            {
                if (this.isRunning)
                {
                    return;
                }

                this.logger.LogInformation("Starting Process Monitor Manager Service");
                await this.enhancedLogger.LogSystemEventAsync(
                    LogEventTypes.System.ServiceStarted,
                    "Process Monitor Manager Service starting");
                this.SetStatus(true, "Starting...");

                await this.processMonitorService.StartMonitoringAsync();
                this.logger.LogInformation("Process monitoring started");

                await this.enhancedLogger.LogProcessMonitoringEventAsync(
                    LogEventTypes.ProcessMonitoring.MonitoringStarted,
                    "ProcessMonitorService", 0, "WMI-based process monitoring started");

                this.isRunning = true;
                this.SetStatus(true, "Running");

                this.logger.LogInformation("Process Monitor Manager Service started successfully");

                await this.enhancedLogger.LogSystemEventAsync(
                    LogEventTypes.System.ServiceStarted,
                    "Process Monitor Manager Service started successfully");
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Failed to start Process Monitor Manager Service");
                await this.enhancedLogger.LogErrorAsync(ex, "ProcessMonitorManagerService.StartAsync",
                    new Dictionary<string, object> { ["ServiceName"] = "ProcessMonitorManagerService" });
                this.isRunning = false;
                this.SetStatus(false, "Failed to start", $"Error: {ex.Message}", ex);
                throw;
            }
            finally
            {
                this.stateMutationSemaphore.Release();
            }

            await this.EvaluateCurrentProcessesAsync();
        }

        public async Task StopAsync()
        {
            await this.stateMutationSemaphore.WaitAsync();
            try
            {
                if (!this.isRunning)
                {
                    return;
                }

                this.SetStatus(false, "Stopping...");

                this.isRunning = false;

                await this.processMonitorService.StopMonitoringAsync();

                foreach (var processId in this.ruleAppliedProcesses.Keys)
                {
                    this.coreMaskService.UnregisterMaskApplication(processId);
                    this.processService.UntrackProcess(processId);
                    this.persistentRuleAutoApplyService.MarkProcessExited(processId);
                }

                this.ruleAppliedProcesses.Clear();

                this.SetStatus(false, "Stopped");
            }
            catch (Exception ex)
            {
                this.SetStatus(false, "Error stopping", $"Error: {ex.Message}", ex);
                throw;
            }
            finally
            {
                this.stateMutationSemaphore.Release();
            }
        }

        public async Task SetAutomationMonitoringEnabledAsync(bool enabled)
        {
            if (enabled)
            {
                await this.StartAsync();
            }
            else
            {
                await this.StopAsync();
            }

            var settings = this.settingsService.Settings;
            settings.EnableAutomationMonitoring = enabled;
            await this.settingsService.UpdateSettingsAsync(settings);
        }

        public async Task EvaluateCurrentProcessesAsync()
        {
            if (!this.isRunning)
            {
                return;
            }

            try
            {
                var currentProcesses = (await this.processMonitorService.GetRunningProcessesAsync()).ToList();
                await this.ApplyPersistentRulesForDiscoveredProcessesAsync(currentProcesses);

                var currentProcessIds = new HashSet<int>(currentProcesses.Select(p => p.ProcessId));

                foreach (var trackedPid in this.ruleAppliedProcesses.Keys)
                {
                    if (!currentProcessIds.Contains(trackedPid) && this.ruleAppliedProcesses.TryRemove(trackedPid, out _))
                    {
                        this.coreMaskService.UnregisterMaskApplication(trackedPid);
                        this.processService.UntrackProcess(trackedPid);
                        this.persistentRuleAutoApplyService.MarkProcessExited(trackedPid);
                    }
                }
            }
            catch (Exception ex)
            {
                this.SetStatus(this.isRunning, "Error evaluating processes", $"Error: {ex.Message}", ex);
            }
        }

        public void UpdateSettings()
        {
            this.processMonitorService.UpdateSettings();

            this.logger.LogDebug("ProcessMonitorManagerService settings updated");
        }

        public void Dispose()
        {
            if (this.disposed)
            {
                return;
            }

            try
            {
                // Dispose can be called from the WPF UI thread; stop on the thread pool to avoid
                // deadlocking on a captured SynchronizationContext during async shutdown.
                Task.Run(this.StopAsync).GetAwaiter().GetResult();
            }
            finally
            {
                this.processMonitorService.ProcessStarted -= this.OnProcessStarted;
                this.processMonitorService.ProcessStopped -= this.OnProcessStopped;
                this.processMonitorService.MonitoringStatusChanged -= this.OnMonitoringStatusChanged;

                this.stateMutationSemaphore.Dispose();
                this.disposed = true;
            }
        }

        private void OnProcessStarted(object? sender, ProcessEventArgs e)
        {
            TaskSafety.FireAndForget(this.OnProcessStartedAsync(e), ex =>
            {
                this.SetStatus(this.isRunning, "Error handling process start", $"Error: {ex.Message}", ex);
            });
        }

        private async Task OnProcessStartedAsync(ProcessEventArgs e)
        {
            if (!this.isRunning)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(e.Process.Name) || e.Process.ProcessId <= 0)
            {
                return;
            }

            try
            {
                this.logger.LogDebug(
                    "Process started: {ProcessName} (PID: {ProcessId})",
                    e.Process.Name,
                    e.Process.ProcessId);

                await this.ApplyPersistentRulesForProcessStartAsync(e.Process);
            }
            catch (Exception ex)
            {
                await this.enhancedLogger.LogErrorAsync(ex, "ProcessMonitorManagerService.OnProcessStarted",
                    new Dictionary<string, object>
                    {
                        ["ProcessName"] = e.Process.Name,
                        ["ProcessId"] = e.Process.ProcessId,
                    });
                this.SetStatus(this.isRunning, "Error handling process start", $"Error: {ex.Message}", ex);
            }
        }

        private void OnProcessStopped(object? sender, ProcessEventArgs e)
        {
            TaskSafety.FireAndForget(this.OnProcessStoppedAsync(e), ex =>
            {
                this.SetStatus(this.isRunning, "Error handling process stop", $"Error: {ex.Message}", ex);
            });
        }

        private Task OnProcessStoppedAsync(ProcessEventArgs e)
        {
            if (!this.isRunning)
            {
                return Task.CompletedTask;
            }

            try
            {
                this.persistentRuleAutoApplyService.MarkProcessExited(e.Process.ProcessId);
                this.coreMaskService.UnregisterMaskApplication(e.Process.ProcessId);
                this.processService.UntrackProcess(e.Process.ProcessId);
                this.ruleAppliedProcesses.TryRemove(e.Process.ProcessId, out _);
            }
            catch (Exception ex)
            {
                this.SetStatus(this.isRunning, "Error handling process stop", $"Error: {ex.Message}", ex);
            }

            return Task.CompletedTask;
        }

        private void OnMonitoringStatusChanged(object? sender, MonitoringStatusEventArgs e)
        {
            var details = e.StatusMessage ?? (e.IsMonitoring ? "Monitoring active" : "Monitoring inactive");
            this.SetStatus(this.isRunning, $"Monitor: {details}", e.StatusMessage, e.Error);
        }

        private void SetStatus(bool isRunning, string status, string? details = null, Exception? error = null)
        {
            lock (this.lockObject)
            {
                this.status = status;
            }

            this.ServiceStatusChanged?.Invoke(this, new ServiceStatusEventArgs(isRunning, status, details, error));

            if (error != null)
            {
                TaskSafety.FireAndForget(
                    this.notificationService.ShowErrorNotificationAsync(
                        "Process Monitor Error",
                        details ?? status,
                        error),
                    ex =>
                {
                    this.logger.LogError(ex, "Failed to show error notification");
                });
            }
        }

        private async Task ApplyPersistentRulesForDiscoveredProcessesAsync(IEnumerable<ProcessModel> processes)
        {
            try
            {
                var results = await this.persistentRuleAutoApplyService.ApplyForDiscoveredProcessesAsync(processes);
                await this.LogPersistentRuleResultsAsync(results);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Persistent rule auto-apply failed during process snapshot refresh");
            }
        }

        private async Task ApplyPersistentRulesForProcessStartAsync(ProcessModel process)
        {
            try
            {
                var results = await this.persistentRuleAutoApplyService.ApplyForProcessStartAsync(process);
                await this.LogPersistentRuleResultsAsync(results);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(
                    ex,
                    "Persistent rule auto-apply failed for process {ProcessName} (PID: {ProcessId})",
                    process.Name,
                    process.ProcessId);
            }
        }

        private async Task LogPersistentRuleResultsAsync(IReadOnlyList<PersistentRuleAutoApplyResult> results)
        {
            foreach (var result in results)
            {
                if (result.Success)
                {
                    this.ruleAppliedProcesses[result.ProcessId] = 0;

                    await this.enhancedLogger.LogProcessMonitoringEventAsync(
                        LogEventTypes.ProcessMonitoring.PersistentRuleApplied,
                        result.ProcessName,
                        result.ProcessId,
                        $"Persistent rule '{result.RuleId}' applied automatically");
                }
                else
                {
                    this.logger.LogDebug(
                        "Persistent rule {RuleId} was not applied to process {ProcessName} (PID: {ProcessId}): {Message}",
                        result.RuleId,
                        result.ProcessName,
                        result.ProcessId,
                        result.UserMessage);
                }
            }
        }
    }
}
