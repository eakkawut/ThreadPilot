/*
 * ThreadPilot - Windows process efficiency mode native API abstraction.
 */
namespace ThreadPilot.Platforms.Windows
{
    using System;
    using System.Runtime.InteropServices;
    using Microsoft.Win32.SafeHandles;

    public interface IProcessEfficiencyModeNativeApi
    {
        bool IsSupported { get; }

        SafeProcessHandle OpenProcess(ProcessAccessFlags access, bool inheritHandle, uint processId);

        bool GetProcessInformation(
            SafeProcessHandle process,
            ProcessInformationClass processInformationClass,
            ref ProcessPowerThrottlingState processInformation,
            uint processInformationSize);

        bool SetProcessInformation(
            SafeProcessHandle process,
            ProcessInformationClass processInformationClass,
            ref ProcessPowerThrottlingState processInformation,
            uint processInformationSize);

        int GetLastWin32Error();
    }

    public sealed class ProcessEfficiencyModeNativeApi : IProcessEfficiencyModeNativeApi
    {
        public static ProcessEfficiencyModeNativeApi Instance { get; } = new();

        private ProcessEfficiencyModeNativeApi()
        {
        }

        public bool IsSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 16299);

        public SafeProcessHandle OpenProcess(ProcessAccessFlags access, bool inheritHandle, uint processId)
        {
            return ProcessEfficiencyModeNativeMethods.OpenProcess(access, inheritHandle, processId);
        }

        public bool GetProcessInformation(
            SafeProcessHandle process,
            ProcessInformationClass processInformationClass,
            ref ProcessPowerThrottlingState processInformation,
            uint processInformationSize)
        {
            return ProcessEfficiencyModeNativeMethods.GetProcessInformation(
                process,
                processInformationClass,
                ref processInformation,
                processInformationSize);
        }

        public bool SetProcessInformation(
            SafeProcessHandle process,
            ProcessInformationClass processInformationClass,
            ref ProcessPowerThrottlingState processInformation,
            uint processInformationSize)
        {
            return ProcessEfficiencyModeNativeMethods.SetProcessInformation(
                process,
                processInformationClass,
                ref processInformation,
                processInformationSize);
        }

        public int GetLastWin32Error()
        {
            return Marshal.GetLastWin32Error();
        }
    }

    public static class ProcessPowerThrottling
    {
        public const uint CurrentVersion = 1;

        public const uint ExecutionSpeed = 0x00000001;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessPowerThrottlingState
    {
        public uint Version;

        public uint ControlMask;

        public uint StateMask;
    }
}
