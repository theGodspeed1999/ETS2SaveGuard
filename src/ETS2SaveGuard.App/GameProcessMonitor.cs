using System.Diagnostics;
using ETS2SaveGuard.Core.Models;

namespace ETS2SaveGuard.App;

/// <summary>
/// Lightweight monitor that detects eurotrucks2.exe start and stop transitions (Steam or TruckersMP).
/// </summary>
public sealed class GameProcessMonitor : IDisposable
{
    private const string GameProcessName = "eurotrucks2";
    private const string SteamLaunchUri = "steam://rungameid/227300";
    private const int PollIntervalMs = 3000;

    private readonly System.Windows.Forms.Timer _pollTimer;
    private bool _wasRunning;
    private bool _disposed;

    public event EventHandler? GameStarted;
    public event EventHandler? GameStopped;
    public event EventHandler<bool>? GameRunningStateChanged;

    public bool IsRunning => _wasRunning;

    public GameProcessMonitor()
    {
        _wasRunning = CheckIsGameRunning();
        _pollTimer = new System.Windows.Forms.Timer
        {
            Interval = PollIntervalMs
        };
        _pollTimer.Tick += OnPollTimerTick;
    }

    public void Start()
    {
        if (_disposed)
        {
            return;
        }

        _wasRunning = CheckIsGameRunning();
        _pollTimer.Start();
    }

    public void Stop()
    {
        _pollTimer.Stop();
    }

    public static bool CheckIsGameRunning()
    {
        Process[] processes = Process.GetProcessesByName(GameProcessName);
        try
        {
            return processes.Length > 0;
        }
        finally
        {
            foreach (Process proc in processes)
            {
                proc.Dispose();
            }
        }
    }

    public static bool CloseGameSafely(int gracefulTimeoutMs = 4000, int killTimeoutMs = 3000)
    {
        Process[] processes = Process.GetProcessesByName(GameProcessName);
        if (processes.Length == 0)
        {
            return true;
        }

        bool allClosed = true;
        try
        {
            foreach (Process proc in processes)
            {
                try
                {
                    if (proc.HasExited)
                    {
                        continue;
                    }

                    if (proc.CloseMainWindow())
                    {
                        if (proc.WaitForExit(gracefulTimeoutMs))
                        {
                            continue;
                        }
                    }

                    if (!proc.HasExited)
                    {
                        proc.Kill(entireProcessTree: true);
                        if (!proc.WaitForExit(killTimeoutMs))
                        {
                            allClosed = false;
                        }
                    }
                }
                catch
                {
                    allClosed = false;
                }
            }
        }
        finally
        {
            foreach (Process proc in processes)
            {
                proc.Dispose();
            }
        }

        return allClosed;
    }

    public static string? FindTruckersMpLauncherPath(string? customTruckersMpExePath = null)
    {
        if (!string.IsNullOrWhiteSpace(customTruckersMpExePath))
        {
            string trimmed = customTruckersMpExePath.Trim();
            return File.Exists(trimmed) ? trimmed : null;
        }

        string[] candidates =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "TruckersMP", "TruckersMP-Launcher.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "TruckersMP Launcher", "TruckersMP-Launcher.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TruckersMP", "TruckersMP-Launcher.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "TruckersMP", "TruckersMP-Launcher.exe")
        };

        return candidates.FirstOrDefault(File.Exists);
    }

    public static void LaunchGame(
        LaunchPlatform platform,
        string? customGameExePath,
        string? customTruckersMpExePath)
    {
        switch (platform)
        {
            case LaunchPlatform.TruckersMP:
            {
                string? launcherPath = FindTruckersMpLauncherPath(customTruckersMpExePath);
                if (string.IsNullOrWhiteSpace(launcherPath))
                {
                    throw new FileNotFoundException(
                        "TruckersMP-Launcher.exe was not found. Configure its path in Settings or install TruckersMP.");
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = launcherPath,
                    WorkingDirectory = Path.GetDirectoryName(launcherPath) ?? string.Empty,
                    UseShellExecute = true
                });
                break;
            }

            case LaunchPlatform.CustomExe:
            {
                if (string.IsNullOrWhiteSpace(customGameExePath) || !File.Exists(customGameExePath.Trim()))
                {
                    throw new FileNotFoundException(
                        $"Configured eurotrucks2.exe was not found: {customGameExePath}");
                }

                string target = customGameExePath.Trim();
                Process.Start(new ProcessStartInfo
                {
                    FileName = target,
                    WorkingDirectory = Path.GetDirectoryName(target) ?? string.Empty,
                    UseShellExecute = true
                });
                break;
            }

            case LaunchPlatform.Steam:
            default:
                Process.Start(new ProcessStartInfo
                {
                    FileName = SteamLaunchUri,
                    UseShellExecute = true
                });
                break;
        }
    }

    private void OnPollTimerTick(object? sender, EventArgs e)
    {
        bool currentlyRunning = CheckIsGameRunning();
        if (currentlyRunning == _wasRunning)
        {
            return;
        }

        bool transitionedToRunning = !_wasRunning && currentlyRunning;
        bool transitionedToStopped = _wasRunning && !currentlyRunning;
        _wasRunning = currentlyRunning;

        GameRunningStateChanged?.Invoke(this, currentlyRunning);

        if (transitionedToRunning)
        {
            GameStarted?.Invoke(this, EventArgs.Empty);
        }
        else if (transitionedToStopped)
        {
            GameStopped?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pollTimer.Stop();
        _pollTimer.Tick -= OnPollTimerTick;
        _pollTimer.Dispose();
    }
}
