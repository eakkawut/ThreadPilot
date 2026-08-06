/*
 * ThreadPilot - process efficiency mode service.
 */
namespace ThreadPilot.Services
{
    using System.ComponentModel;
    using System.Runtime.InteropServices;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Models;
    using ThreadPilot.Platforms.Windows;

    public sealed class ProcessEfficiencyModeService : IProcessEfficiencyModeService
    {
        public const string UnsupportedUserMessage =
            "Efficiency mode is not supported on this Windows version or process.";

        private const string InvalidEfficiencyModeUserMessage =
            "This efficiency mode value is not supported.";

        private const string InvalidProcessErrorCode = "InvalidProcess";
        private const string UnsupportedErrorCode = "Unsupported";
        private const string InvalidModeErrorCode = "InvalidEfficiencyMode";

        private static readonly uint ProcessPowerThrottlingStateSize =
            (uint)Marshal.SizeOf<ProcessPowerThrottlingState>();

        private readonly IProcessEfficiencyModeNativeApi nativeApi;
        private readonly ILogger<ProcessEfficiencyModeService> logger;

        public ProcessEfficiencyModeService(
            IProcessEfficiencyModeNativeApi nativeApi,
            ILogger<ProcessEfficiencyModeService> logger)
        {
            this.nativeApi = nativeApi ?? throw new ArgumentNullException(nameof(nativeApi));
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public Task<ProcessEfficiencyMode?> GetEfficiencyModeAsync(ProcessModel process)
        {
            if (!this.nativeApi.IsSupported || !IsValidProcess(process))
            {
                return Task.FromResult<ProcessEfficiencyMode?>(null);
            }

            try
            {
                using var handle = this.nativeApi.OpenProcess(
                    ProcessAccessFlags.PROCESS_QUERY_LIMITED_INFORMATION,
                    inheritHandle: false,
                    (uint)process.ProcessId);

                if (handle.IsInvalid)
                {
                    this.logger.LogDebug(
                        "OpenProcess failed while reading efficiency mode for process {ProcessName} (PID: {ProcessId}): {Error}",
                        process.Name,
                        process.ProcessId,
                        this.nativeApi.GetLastWin32Error());
                    return Task.FromResult<ProcessEfficiencyMode?>(null);
                }

                var state = new ProcessPowerThrottlingState
                {
                    Version = ProcessPowerThrottling.CurrentVersion,
                };

                if (!this.nativeApi.GetProcessInformation(
                    handle,
                    ProcessInformationClass.ProcessPowerThrottling,
                    ref state,
                    ProcessPowerThrottlingStateSize))
                {
                    this.logger.LogDebug(
                        "GetProcessInformation(ProcessPowerThrottling) failed for process {ProcessName} (PID: {ProcessId}): {Error}",
                        process.Name,
                        process.ProcessId,
                        this.nativeApi.GetLastWin32Error());
                    return Task.FromResult<ProcessEfficiencyMode?>(null);
                }

                return Task.FromResult<ProcessEfficiencyMode?>(FromThrottlingState(state));
            }
            catch (Exception ex) when (IsUnsupported(ex) || AffinityApplyExceptionClassifier.IsAccessDenied(ex) || AffinityApplyExceptionClassifier.IsProcessExited(ex))
            {
                this.logger.LogDebug(
                    ex,
                    "Could not read efficiency mode for process {ProcessName} (PID: {ProcessId})",
                    process.Name,
                    process.ProcessId);
                return Task.FromResult<ProcessEfficiencyMode?>(null);
            }
        }

        public Task<ProcessOperationResult> SetEfficiencyModeAsync(ProcessModel process, ProcessEfficiencyMode mode)
        {
            if (!IsValidProcess(process))
            {
                return Task.FromResult(ProcessOperationResult.Failed(
                    InvalidProcessErrorCode,
                    ProcessOperationUserMessages.ProcessExited,
                    "Process is null or has an invalid PID."));
            }

            if (!IsDefinedMode(mode))
            {
                return Task.FromResult(ProcessOperationResult.Failed(
                    InvalidModeErrorCode,
                    InvalidEfficiencyModeUserMessage,
                    $"Efficiency mode value '{mode}' is not supported."));
            }

            if (!this.nativeApi.IsSupported)
            {
                return Task.FromResult(Unsupported("The Windows process power throttling APIs are unavailable."));
            }

            try
            {
                using var handle = this.nativeApi.OpenProcess(
                    ProcessAccessFlags.PROCESS_SET_INFORMATION,
                    inheritHandle: false,
                    (uint)process.ProcessId);

                if (handle.IsInvalid)
                {
                    return Task.FromResult(this.FromLastError(
                        "OpenProcess failed before SetProcessInformation(ProcessPowerThrottling)."));
                }

                var state = ToThrottlingState(mode);

                if (!this.nativeApi.SetProcessInformation(
                    handle,
                    ProcessInformationClass.ProcessPowerThrottling,
                    ref state,
                    ProcessPowerThrottlingStateSize))
                {
                    return Task.FromResult(this.FromLastError(
                        "SetProcessInformation(ProcessPowerThrottling) failed."));
                }

                return Task.FromResult(ProcessOperationResult.Succeeded(
                    "Efficiency mode applied.",
                    $"Process {process.Name} (PID: {process.ProcessId}) efficiency mode set to {mode}."));
            }
            catch (Exception ex) when (IsUnsupported(ex))
            {
                return Task.FromResult(Unsupported(ex.Message));
            }
            catch (Exception ex) when (AffinityApplyExceptionClassifier.IsProcessExited(ex))
            {
                return Task.FromResult(ProcessOperationResult.Failed(
                    AffinityApplyErrorCodes.ProcessExited,
                    ProcessOperationUserMessages.ProcessExited,
                    ex.Message,
                    isProcessExited: true));
            }
            catch (Exception ex) when (AffinityApplyExceptionClassifier.IsAccessDenied(ex))
            {
                var antiCheatLikely = AffinityApplyExceptionClassifier.IsAntiCheatLikely(ex);
                return Task.FromResult(ProcessOperationResult.Failed(
                    antiCheatLikely
                        ? AffinityApplyErrorCodes.AntiCheatOrProtectedProcessLikely
                        : AffinityApplyErrorCodes.AccessDenied,
                    antiCheatLikely
                        ? ProcessOperationUserMessages.AntiCheatProtectedLikely
                        : ProcessOperationUserMessages.AccessDenied,
                    ex.Message,
                    isAccessDenied: true,
                    isAntiCheatLikely: antiCheatLikely));
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(
                    ex,
                    "Efficiency mode apply failed for process {ProcessName} (PID: {ProcessId})",
                    process.Name,
                    process.ProcessId);

                return Task.FromResult(ProcessOperationResult.Failed(
                    AffinityApplyErrorCodes.NativeApplyFailed,
                    "ThreadPilot could not apply the efficiency mode change.",
                    ex.Message));
            }
        }

        internal static ProcessEfficiencyMode FromThrottlingState(ProcessPowerThrottlingState state)
        {
            if ((state.ControlMask & ProcessPowerThrottling.ExecutionSpeed) == 0)
            {
                return ProcessEfficiencyMode.SystemManaged;
            }

            return (state.StateMask & ProcessPowerThrottling.ExecutionSpeed) != 0
                ? ProcessEfficiencyMode.Enabled
                : ProcessEfficiencyMode.Disabled;
        }

        internal static ProcessPowerThrottlingState ToThrottlingState(ProcessEfficiencyMode mode) => mode switch
        {
            ProcessEfficiencyMode.Enabled => new ProcessPowerThrottlingState
            {
                Version = ProcessPowerThrottling.CurrentVersion,
                ControlMask = ProcessPowerThrottling.ExecutionSpeed,
                StateMask = ProcessPowerThrottling.ExecutionSpeed,
            },
            ProcessEfficiencyMode.Disabled => new ProcessPowerThrottlingState
            {
                Version = ProcessPowerThrottling.CurrentVersion,
                ControlMask = ProcessPowerThrottling.ExecutionSpeed,
                StateMask = 0,
            },
            ProcessEfficiencyMode.SystemManaged => new ProcessPowerThrottlingState
            {
                Version = ProcessPowerThrottling.CurrentVersion,
                ControlMask = 0,
                StateMask = 0,
            },
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported efficiency mode value."),
        };

        private static bool IsValidProcess(ProcessModel? process) =>
            process != null && process.ProcessId > 0;

        private static bool IsDefinedMode(ProcessEfficiencyMode mode) =>
            mode is ProcessEfficiencyMode.SystemManaged or
                ProcessEfficiencyMode.Enabled or
                ProcessEfficiencyMode.Disabled;

        private static bool IsUnsupported(Exception ex) =>
            ex is EntryPointNotFoundException ||
            ex is DllNotFoundException ||
            (ex is Win32Exception win32Exception && win32Exception.NativeErrorCode == 50);

        private static ProcessOperationResult Unsupported(string technicalMessage) =>
            ProcessOperationResult.Failed(
                UnsupportedErrorCode,
                UnsupportedUserMessage,
                technicalMessage);

        private ProcessOperationResult FromLastError(string context)
        {
            var error = this.nativeApi.GetLastWin32Error();
            var technicalMessage = $"{context} Win32 error {error}.";

            return error switch
            {
                5 => ProcessOperationResult.Failed(
                    AffinityApplyErrorCodes.AccessDenied,
                    ProcessOperationUserMessages.AccessDenied,
                    technicalMessage,
                    isAccessDenied: true),
                50 => Unsupported(technicalMessage),
                87 => ProcessOperationResult.Failed(
                    AffinityApplyErrorCodes.ProcessExited,
                    ProcessOperationUserMessages.ProcessExited,
                    technicalMessage,
                    isProcessExited: true),
                _ => ProcessOperationResult.Failed(
                    AffinityApplyErrorCodes.NativeApplyFailed,
                    "ThreadPilot could not apply the efficiency mode change.",
                    technicalMessage),
            };
        }
    }
}
