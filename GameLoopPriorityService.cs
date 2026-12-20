using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.ComponentModel;

namespace PUBG_Performance_Toolkit;

internal sealed record PriorityApplyResult(
    int HighPriorityCount,
    IReadOnlyList<string> Failures);

internal sealed class GameLoopPriorityService
{
    private static readonly string[] TargetProcesses =
    {
        "GameLoop", "AndroidEmulatorEn", "AndroidEmulatorEx",
        "AndroidEmulator", "AndroidProcess", "aow_exe"
    };

    public PriorityApplyResult ApplyHighPriority()
    {
        int highPriorityCount = 0;
        var failures = new List<string>();
        foreach (Process process in Process.GetProcesses())
        {
            try
            {
                if (!TargetProcesses.Contains(process.ProcessName,
                        StringComparer.OrdinalIgnoreCase))
                    continue;

                if (process.PriorityClass != ProcessPriorityClass.High)
                    process.PriorityClass = ProcessPriorityClass.High;
                highPriorityCount++;
            }
            catch (Exception ex) when (ex is InvalidOperationException
                                       or Win32Exception
                                       or NotSupportedException)
            {
                failures.Add($"{process.ProcessName}: {ex.Message}");
            }
            finally
            {
                process.Dispose();
            }
        }

        return new PriorityApplyResult(highPriorityCount, failures);
    }
}
