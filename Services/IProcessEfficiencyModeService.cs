/*
 * ThreadPilot - process efficiency mode service contract.
 */
namespace ThreadPilot.Services
{
    using ThreadPilot.Models;

    public interface IProcessEfficiencyModeService
    {
        Task<ProcessEfficiencyMode?> GetEfficiencyModeAsync(ProcessModel process);

        Task<ProcessOperationResult> SetEfficiencyModeAsync(ProcessModel process, ProcessEfficiencyMode mode);
    }
}
