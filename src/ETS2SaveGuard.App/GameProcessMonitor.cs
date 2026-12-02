using System.Diagnostics;

namespace ETS2SaveGuard.App;

/// <summary>
/// Polls eurotrucks2.exe every 2000 ms using a lightweight WinForms timer and triggers pre-launch scans.
/// </summary>
public sealed class GameProcessMonitor : IDisposable
{
    private const string GameProcessName = "eurotrucks2";
    private const string SteamLaunchUri = "steam://rungameid/227300";
    private const int PollIntervalMs = 2000;

    private readonly System.Windows.Forms.Timer _pollTimer;
    private bool _wasRunning;
    private bool _disposed;

    public event EventHandler? GameStarted;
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

    public static void LaunchGame(string? customGameExePath)
    {
        string target = !string.IsNullOrWhiteSpace(customGameExePath)
            ? customGameExePath.Trim()
            : SteamLaunchUri;

        if (!string.IsNullOrWhiteSpace(customGameExePath) && !File.Exists(target))
        {
            throw new FileNotFoundException($"Configured eurotrucks2.exe was not found: {target}", target);
        }

        var psi = new ProcessStartInfo
        {
            FileName = target,
            UseShellExecute = true
        };

        if (!string.IsNullOrWhiteSpace(customGameExePath))
        {
            psi.WorkingDirectory = Path.GetDirectoryName(target) ?? string.Empty;
        }

        Process.Start(psi);
    }

    private void OnPollTimerTick(object? sender, EventArgs e)
    {
        bool currentlyRunning = CheckIsGameRunning();
        if (currentlyRunning == _wasRunning)
        {
            return;
        }

        bool transitionedToRunning = !_wasRunning && currentlyRunning;
        _wasRunning = currentlyRunning;

        GameRunningStateChanged?.Invoke(this, currentlyRunning);

        if (transitionedToRunning)
        {
            GameStarted?.Invoke(this, EventArgs.Empty);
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
