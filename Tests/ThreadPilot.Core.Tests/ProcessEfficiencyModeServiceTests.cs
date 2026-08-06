/*
 * ThreadPilot - process efficiency mode service tests.
 */
namespace ThreadPilot.Core.Tests
{
    using System.ComponentModel;
    using Microsoft.Win32.SafeHandles;
    using ThreadPilot.Models;
    using ThreadPilot.Platforms.Windows;
    using ThreadPilot.Services;

    public sealed class ProcessEfficiencyModeServiceTests
    {
        [Fact]
        public async Task SetEfficiencyModeAsync_WhenEnabling_RequestsEcoQoSThrottling()
        {
            var nativeApi = new FakeProcessEfficiencyModeNativeApi();
            var service = CreateService(nativeApi);

            var result = await service.SetEfficiencyModeAsync(CreateProcess(), ProcessEfficiencyMode.Enabled);

            Assert.True(result.Success);
            Assert.Equal("Efficiency mode applied.", result.UserMessage);
            Assert.Equal(ProcessAccessFlags.PROCESS_SET_INFORMATION, nativeApi.LastOpenAccess);
            Assert.Equal(ProcessInformationClass.ProcessPowerThrottling, nativeApi.LastSetInformationClass);
            Assert.Equal(ProcessPowerThrottling.CurrentVersion, nativeApi.LastSetState.Version);
            Assert.Equal(ProcessPowerThrottling.ExecutionSpeed, nativeApi.LastSetState.ControlMask);
            Assert.Equal(ProcessPowerThrottling.ExecutionSpeed, nativeApi.LastSetState.StateMask);
        }

        [Fact]
        public async Task SetEfficiencyModeAsync_WhenDisabling_ControlsExecutionSpeedButClearsState()
        {
            var nativeApi = new FakeProcessEfficiencyModeNativeApi();
            var service = CreateService(nativeApi);

            var result = await service.SetEfficiencyModeAsync(CreateProcess(), ProcessEfficiencyMode.Disabled);

            Assert.True(result.Success);
            Assert.Equal(ProcessPowerThrottling.ExecutionSpeed, nativeApi.LastSetState.ControlMask);
            Assert.Equal(0u, nativeApi.LastSetState.StateMask);
        }

        [Fact]
        public async Task SetEfficiencyModeAsync_WhenResettingToSystemManaged_ClearsTheControlMask()
        {
            var nativeApi = new FakeProcessEfficiencyModeNativeApi();
            var service = CreateService(nativeApi);

            var result = await service.SetEfficiencyModeAsync(CreateProcess(), ProcessEfficiencyMode.SystemManaged);

            Assert.True(result.Success);
            Assert.Equal(0u, nativeApi.LastSetState.ControlMask);
            Assert.Equal(0u, nativeApi.LastSetState.StateMask);
        }

        [Theory]
        [InlineData(0u, 0u, ProcessEfficiencyMode.SystemManaged)]
        [InlineData(0u, 1u, ProcessEfficiencyMode.SystemManaged)]
        [InlineData(1u, 1u, ProcessEfficiencyMode.Enabled)]
        [InlineData(1u, 0u, ProcessEfficiencyMode.Disabled)]
        public void FromThrottlingState_MapsTheControlAndStateMasks(uint controlMask, uint stateMask, ProcessEfficiencyMode expected)
        {
            var state = new ProcessPowerThrottlingState
            {
                Version = ProcessPowerThrottling.CurrentVersion,
                ControlMask = controlMask,
                StateMask = stateMask,
            };

            Assert.Equal(expected, ProcessEfficiencyModeService.FromThrottlingState(state));
        }

        [Fact]
        public async Task GetEfficiencyModeAsync_WithValidProcess_ReadsNativeApi()
        {
            var nativeApi = new FakeProcessEfficiencyModeNativeApi
            {
                ControlMaskToReturn = ProcessPowerThrottling.ExecutionSpeed,
                StateMaskToReturn = ProcessPowerThrottling.ExecutionSpeed,
            };
            var service = CreateService(nativeApi);

            var mode = await service.GetEfficiencyModeAsync(CreateProcess());

            Assert.Equal(ProcessEfficiencyMode.Enabled, mode);
            Assert.Equal(ProcessAccessFlags.PROCESS_QUERY_LIMITED_INFORMATION, nativeApi.LastOpenAccess);
            Assert.Equal(ProcessInformationClass.ProcessPowerThrottling, nativeApi.LastGetInformationClass);
        }

        [Fact]
        public async Task GetEfficiencyModeAsync_WhenUnsupported_ReturnsNullWithoutOpeningTheProcess()
        {
            var nativeApi = new FakeProcessEfficiencyModeNativeApi { IsSupported = false };
            var service = CreateService(nativeApi);

            var mode = await service.GetEfficiencyModeAsync(CreateProcess());

            Assert.Null(mode);
            Assert.False(nativeApi.OpenProcessCalled);
        }

        [Fact]
        public async Task SetEfficiencyModeAsync_WithNullProcess_ReturnsControlledFailure()
        {
            var service = CreateService(new FakeProcessEfficiencyModeNativeApi());

            var result = await service.SetEfficiencyModeAsync(null!, ProcessEfficiencyMode.Enabled);

            Assert.False(result.Success);
            Assert.Equal("InvalidProcess", result.ErrorCode);
            Assert.Equal(ProcessOperationUserMessages.ProcessExited, result.UserMessage);
            Assert.NotEqual(ProcessEfficiencyModeService.UnsupportedUserMessage, result.UserMessage);
        }

        [Fact]
        public async Task SetEfficiencyModeAsync_WithUndefinedMode_ReturnsInvalidModeFailure()
        {
            var service = CreateService(new FakeProcessEfficiencyModeNativeApi());

            var result = await service.SetEfficiencyModeAsync(CreateProcess(), (ProcessEfficiencyMode)99);

            Assert.False(result.Success);
            Assert.Equal("InvalidEfficiencyMode", result.ErrorCode);
            Assert.Equal("This efficiency mode value is not supported.", result.UserMessage);
        }

        [Fact]
        public async Task SetEfficiencyModeAsync_WhenUnsupported_ReturnsControlledFailure()
        {
            var service = CreateService(new FakeProcessEfficiencyModeNativeApi { IsSupported = false });

            var result = await service.SetEfficiencyModeAsync(CreateProcess(), ProcessEfficiencyMode.Enabled);

            Assert.False(result.Success);
            Assert.Equal("Unsupported", result.ErrorCode);
            Assert.Equal(ProcessEfficiencyModeService.UnsupportedUserMessage, result.UserMessage);
        }

        [Fact]
        public async Task SetEfficiencyModeAsync_WhenProcessExited_ReturnsProcessExitedFailure()
        {
            var service = CreateService(new FakeProcessEfficiencyModeNativeApi
            {
                OpenException = new InvalidOperationException("The process has exited."),
            });

            var result = await service.SetEfficiencyModeAsync(CreateProcess(), ProcessEfficiencyMode.Enabled);

            Assert.False(result.Success);
            Assert.True(result.IsProcessExited);
            Assert.Equal(AffinityApplyErrorCodes.ProcessExited, result.ErrorCode);
            Assert.Equal(ProcessOperationUserMessages.ProcessExited, result.UserMessage);
        }

        [Fact]
        public async Task SetEfficiencyModeAsync_WhenAccessDenied_ReturnsSafeAccessDeniedFailure()
        {
            var service = CreateService(new FakeProcessEfficiencyModeNativeApi
            {
                SetException = new Win32Exception(5, "Access is denied."),
            });

            var result = await service.SetEfficiencyModeAsync(CreateProcess(), ProcessEfficiencyMode.Enabled);

            Assert.False(result.Success);
            Assert.True(result.IsAccessDenied);
            Assert.Equal(AffinityApplyErrorCodes.AccessDenied, result.ErrorCode);
            Assert.Equal(ProcessOperationUserMessages.AccessDenied, result.UserMessage);
        }

        [Fact]
        public async Task SetEfficiencyModeAsync_WhenProtectedByAntiCheat_ReturnsMessageWithoutBypassPromise()
        {
            var service = CreateService(new FakeProcessEfficiencyModeNativeApi
            {
                SetException = new UnauthorizedAccessException("Protected anti-cheat process."),
            });

            var result = await service.SetEfficiencyModeAsync(CreateProcess(), ProcessEfficiencyMode.Enabled);

            Assert.False(result.Success);
            Assert.True(result.IsAntiCheatLikely);
            Assert.Equal(AffinityApplyErrorCodes.AntiCheatOrProtectedProcessLikely, result.ErrorCode);
            Assert.Equal(ProcessOperationUserMessages.AntiCheatProtectedLikely, result.UserMessage);
            Assert.DoesNotContain("administrator", result.UserMessage, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task SetEfficiencyModeAsync_WhenNativeCallFails_ReturnsControlledFailure()
        {
            var service = CreateService(new FakeProcessEfficiencyModeNativeApi
            {
                SetResult = false,
                LastError = 31,
            });

            var result = await service.SetEfficiencyModeAsync(CreateProcess(), ProcessEfficiencyMode.Enabled);

            Assert.False(result.Success);
            Assert.Equal(AffinityApplyErrorCodes.NativeApplyFailed, result.ErrorCode);
            Assert.Contains("SetProcessInformation(ProcessPowerThrottling) failed", result.TechnicalMessage);
        }

        [Fact]
        public async Task SetEfficiencyModeAsync_WhenNativeCallReportsNotSupported_ReturnsUnsupportedMessage()
        {
            var service = CreateService(new FakeProcessEfficiencyModeNativeApi
            {
                SetResult = false,
                LastError = 50,
            });

            var result = await service.SetEfficiencyModeAsync(CreateProcess(), ProcessEfficiencyMode.Enabled);

            Assert.False(result.Success);
            Assert.Equal("Unsupported", result.ErrorCode);
            Assert.Equal(ProcessEfficiencyModeService.UnsupportedUserMessage, result.UserMessage);
        }

        private static ProcessEfficiencyModeService CreateService(IProcessEfficiencyModeNativeApi nativeApi) =>
            new(nativeApi, Microsoft.Extensions.Logging.Abstractions.NullLogger<ProcessEfficiencyModeService>.Instance);

        private static ProcessModel CreateProcess() =>
            new()
            {
                ProcessId = 42,
                Name = "game.exe",
                ExecutablePath = @"C:\Games\Game.exe",
            };

        private sealed class FakeProcessEfficiencyModeNativeApi : IProcessEfficiencyModeNativeApi
        {
            public bool IsSupported { get; init; } = true;

            public bool OpenProcessCalled { get; private set; }

            public ProcessAccessFlags LastOpenAccess { get; private set; }

            public ProcessInformationClass LastGetInformationClass { get; private set; }

            public ProcessInformationClass LastSetInformationClass { get; private set; }

            public ProcessPowerThrottlingState LastSetState { get; private set; }

            public uint ControlMaskToReturn { get; init; }

            public uint StateMaskToReturn { get; init; }

            public Exception? OpenException { get; init; }

            public Exception? SetException { get; init; }

            public bool SetResult { get; init; } = true;

            public int LastError { get; init; }

            public SafeProcessHandle OpenProcess(ProcessAccessFlags access, bool inheritHandle, uint processId)
            {
                this.OpenProcessCalled = true;
                this.LastOpenAccess = access;
                if (this.OpenException != null)
                {
                    throw this.OpenException;
                }

                return new SafeProcessHandle(new IntPtr(1), ownsHandle: false);
            }

            public bool GetProcessInformation(
                SafeProcessHandle process,
                ProcessInformationClass processInformationClass,
                ref ProcessPowerThrottlingState processInformation,
                uint processInformationSize)
            {
                this.LastGetInformationClass = processInformationClass;
                processInformation.ControlMask = this.ControlMaskToReturn;
                processInformation.StateMask = this.StateMaskToReturn;
                return true;
            }

            public bool SetProcessInformation(
                SafeProcessHandle process,
                ProcessInformationClass processInformationClass,
                ref ProcessPowerThrottlingState processInformation,
                uint processInformationSize)
            {
                if (this.SetException != null)
                {
                    throw this.SetException;
                }

                this.LastSetInformationClass = processInformationClass;
                this.LastSetState = processInformation;
                return this.SetResult;
            }

            public int GetLastWin32Error() => this.LastError;
        }
    }
}
