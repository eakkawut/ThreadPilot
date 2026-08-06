namespace ThreadPilot.Services
{
    using System;
    using System.Threading.Tasks;

    public interface IProcessMonitorManagerService : IDisposable
    {
        event EventHandler<ServiceStatusEventArgs>? ServiceStatusChanged;

        bool IsRunning { get; }

        string Status { get; }

        Task StartAsync();

        Task StopAsync();

        Task SetAutomationMonitoringEnabledAsync(bool enabled);

        Task EvaluateCurrentProcessesAsync();

        void UpdateSettings();
    }

    public class ServiceStatusEventArgs : EventArgs
    {
        public bool IsRunning { get; }

        public string Status { get; }

        public string? Details { get; }

        public Exception? Error { get; }

        public DateTime Timestamp { get; }

        public ServiceStatusEventArgs(bool isRunning, string status, string? details = null, Exception? error = null)
        {
            this.IsRunning = isRunning;
            this.Status = status;
            this.Details = details;
            this.Error = error;
            this.Timestamp = DateTime.Now;
        }
    }
}
